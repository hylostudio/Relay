#include "widget.h"
#include "widget_actions.h"

#include <commctrl.h>
#include <dwmapi.h>
#include <shellapi.h>
#include <uiautomation.h>
#include <algorithm>
#include <cmath>
#include <map>
#include <windowsx.h>

// Why this is an overlay and not a child of the taskbar
// ------------------------------------------------------
// Earlier versions created the strip as a WS_CHILD of Explorer's Shell_TrayWnd. Windows then
// attaches the input queue of our UI thread to Explorer's taskbar thread, so every time our thread
// was busy (HID enumeration, disk flushes, UI Automation calls) the taskbar froze with it. A hung
// taskbar gets Explorer restarted, we re-attached to the new taskbar within a second, and the loop
// repeated: "Explorer keeps crashing and the taskbar is gone".
//
// The strip is now an ordinary top-level, topmost, non-activating layered window owned by this
// process only. Nothing here sends a message to an Explorer window: we only read window rectangles
// (which never blocks), listen to out-of-context WinEvents, and run UI Automation on a separate
// background thread. Whatever Relay does, Explorer cannot be blocked by it.

namespace {

constexpr UINT WM_WIDGET_SYNC = WM_APP + 40;

HWND g_wnd, g_taskbar, g_tip, g_notify, g_rebar;
UINT g_clickMsg;
bool g_light, g_hover;
bool g_background;  // opaque rounded plate behind the text, for transparent / restyled taskbars
bool g_syncPosted;
std::vector<WidgetItem> g_items;
std::vector<std::wstring> g_order;
std::vector<int> g_itemEnds;
int g_drag = -1, g_dragX = 0;
bool g_orderLoaded = false;
void LoadOrder() {
    if (g_orderLoaded) return;
    g_orderLoaded = true;
    DWORD size = 0;
    if (RegGetValueW(HKEY_CURRENT_USER,L"Software\\Relay",L"WidgetOrder",RRF_RT_REG_MULTI_SZ,nullptr,nullptr,&size) != ERROR_SUCCESS || !size) return;
    std::vector<wchar_t> buf(size / sizeof(wchar_t) + 2, 0);
    if (RegGetValueW(HKEY_CURRENT_USER,L"Software\\Relay",L"WidgetOrder",RRF_RT_REG_MULTI_SZ,nullptr,buf.data(),&size) != ERROR_SUCCESS) return;
    for (auto p=buf.data(); *p; p += wcslen(p)+1) g_order.emplace_back(p);
}
void SaveOrder() {
    std::vector<wchar_t> buf;
    for (auto& key:g_order) { buf.insert(buf.end(),key.begin(),key.end()); buf.push_back(0); }
    buf.push_back(0);
    RegSetKeyValueW(HKEY_CURRENT_USER,L"Software\\Relay",L"WidgetOrder",REG_MULTI_SZ,buf.data(),DWORD(buf.size()*sizeof(wchar_t)));
}
int HitItem(int x) { for (size_t i=0;i<g_itemEnds.size();++i) if(x<g_itemEnds[i]) return int(i); return -1; }
std::wstring g_tipText;
RECT g_lastRect{};
int g_lastDpi = 0;
SIZE g_size{};
DWORD g_explorerPid = 0;
HWINEVENTHOOK g_hookForeground = nullptr, g_hookLocation = nullptr, g_hookSwitch = nullptr, g_hookExplorerUi = nullptr;
bool g_switching;  // Alt+Tab is held (EVENT_SYSTEM_SWITCHSTART..SWITCHEND)
constexpr UINT_PTR kResyncTimer = 7;

const wchar_t* kClass = L"RelayWidget";

struct DisplayStyle {
    DWORD mode;
    bool percent, brands, connection, compact, animate, mirror, hideEmpty;
    bool mic, output, mixer;
    int colour, opacity, radius;
} style{};
bool showBatteries = true;
int taskbarOffset = 0;
wchar_t speaker = widget::VolumeGlyph(-2);
HWND hoveredMixer{};
bool StripVisible() { return showBatteries && (!g_items.empty() || !style.hideEmpty || style.mic || style.output); }
bool LightPlate() { return g_light && (!g_background || !style.colour || style.opacity < 50); }
std::map<HWND, std::vector<widget::AudioHit>> audioHits;
widget::Action AudioAction(HWND window, int x) {
    return widget::HitTest(audioHits[window], x);
}

struct Mirror {
    HWND window{};
    SIZE size{};
    int dpi{};
    unsigned generation{};
};
std::map<HWND, Mirror> mirrors;
unsigned paintGeneration;
int renderDpi;

int Dpi() {
    if (renderDpi) return renderDpi;
    UINT d = g_taskbar ? GetDpiForWindow(g_taskbar) : 0;
    return d ? (int)d : 96;
}
int Px(int v) { return MulDiv(v, Dpi(), 96); }

// ---- Widgets-button lookup on a background thread ---------------------------------------------
// Windows 11 puts the Widgets (weather) button right next to the tray when the taskbar is
// left-aligned. It is XAML, so only UI Automation knows where it is. UI Automation calls are
// cross-process and can take a long time while Explorer is busy, so they never run on the thread
// that owns our windows. The rectangle is published through a small shared, reference-counted block.

struct UiaShared {
    HANDLE stop = nullptr;
    HWND taskbar = nullptr;
    SRWLOCK lock = SRWLOCK_INIT;
    RECT rect{};   // Widgets button
    RECT tasks{};  // Start, Search and app buttons together (Windows 11)
    volatile LONG refs = 2;  // the widget and the thread
};
UiaShared* g_uia = nullptr;

void ReleaseUia(UiaShared* s) {
    if (s && InterlockedDecrement(&s->refs) == 0) {
        if (s->stop) CloseHandle(s->stop);
        delete s;
    }
}

DWORD WINAPI UiaThread(LPVOID param) {
    auto* s = static_cast<UiaShared*>(param);
    if (SUCCEEDED(CoInitializeEx(nullptr, COINIT_MULTITHREADED))) {
        IUIAutomation* uia = nullptr;
        if (SUCCEEDED(CoCreateInstance(__uuidof(CUIAutomation), nullptr, CLSCTX_INPROC_SERVER, __uuidof(IUIAutomation),
                                       (void**)&uia)) && uia) {
            IUIAutomationElement* button = nullptr;
            ULONGLONG nextSearch = 0;
            IUIAutomationElement* frame = nullptr;  // holds the task buttons, not the tray
            IUIAutomationCondition* isButton = nullptr;
            ULONGLONG nextFrame = 0;
            VARIANT type;
            VariantInit(&type);
            type.vt = VT_I4;
            type.lVal = UIA_ButtonControlTypeId;
            uia->CreatePropertyCondition(UIA_ControlTypePropertyId, type, &isButton);
            DWORD wait = 1500;  // first look shortly after creation, then every few seconds
            while (WaitForSingleObject(s->stop, wait) == WAIT_TIMEOUT) {
                wait = 1000;  // app buttons come and go often
                RECT r{};
                if (!IsWindow(s->taskbar)) break;
                if (!button && GetTickCount64() >= nextSearch) {
                    IUIAutomationElement* root = nullptr;
                    IUIAutomationCondition* cond = nullptr;
                    VARIANT id;
                    VariantInit(&id);
                    id.vt = VT_BSTR;
                    id.bstrVal = SysAllocString(L"WidgetsButton");
                    if (SUCCEEDED(uia->ElementFromHandle(s->taskbar, &root)) && root &&
                        SUCCEEDED(uia->CreatePropertyCondition(UIA_AutomationIdPropertyId, id, &cond)) && cond)
                        root->FindFirst(TreeScope_Descendants, cond, &button);
                    VariantClear(&id);
                    if (cond) cond->Release();
                    if (root) root->Release();
                    // Windows 10, Widgets turned off or centred taskbar: do not rescan the whole tree constantly.
                    if (!button) nextSearch = GetTickCount64() + 30000;
                }
                if (button && FAILED(button->get_CurrentBoundingRectangle(&r))) {
                    button->Release();  // stale (Widgets turned off, Explorer restarted): look it up again later
                    button = nullptr;
                    r = {};
                }
                if (!frame && GetTickCount64() >= nextFrame) {
                    IUIAutomationElement* root = nullptr;
                    IUIAutomationCondition* cond = nullptr;
                    VARIANT id;
                    VariantInit(&id);
                    id.vt = VT_BSTR;
                    id.bstrVal = SysAllocString(L"TaskbarFrame");
                    if (SUCCEEDED(uia->ElementFromHandle(s->taskbar, &root)) && root &&
                        SUCCEEDED(uia->CreatePropertyCondition(UIA_AutomationIdPropertyId, id, &cond)) && cond)
                        root->FindFirst(TreeScope_Descendants, cond, &frame);
                    VariantClear(&id);
                    if (cond) cond->Release();
                    if (root) root->Release();
                    if (!frame) nextFrame = GetTickCount64() + 30000;
                }
                RECT tasks{};
                if (frame && isButton) {
                    IUIAutomationElementArray* all = nullptr;
                    if (SUCCEEDED(frame->FindAll(TreeScope_Descendants, isButton, &all)) && all) {
                        int count = 0;
                        all->get_Length(&count);
                        for (int i = 0; i < count; i++) {
                            IUIAutomationElement* item = nullptr;
                            if (FAILED(all->GetElement(i, &item)) || !item) continue;
                            RECT b{};
                            if (SUCCEEDED(item->get_CurrentBoundingRectangle(&b)) && !IsRectEmpty(&b) && !EqualRect(&b, &r))
                                UnionRect(&tasks, &tasks, &b);
                            item->Release();
                        }
                        all->Release();
                    } else {
                        frame->Release();  // stale: look it up again
                        frame = nullptr;
                    }
                }
                AcquireSRWLockExclusive(&s->lock);
                s->rect = r;
                s->tasks = tasks;
                ReleaseSRWLockExclusive(&s->lock);
            }
            if (button) button->Release();
            if (frame) frame->Release();
            if (isButton) isButton->Release();
            uia->Release();
        }
        CoUninitialize();
    }
    ReleaseUia(s);
    return 0;
}

void StartUia() {
    auto* s = new UiaShared();
    s->stop = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    s->taskbar = g_taskbar;
    HANDLE t = s->stop ? CreateThread(nullptr, 0, UiaThread, s, 0, nullptr) : nullptr;
    if (!t) {  // no background lookup: simply never step past the Widgets button
        s->refs = 1;
        ReleaseUia(s);
        return;
    }
    CloseHandle(t);
    g_uia = s;
}

void StopUia() {
    if (!g_uia) return;
    SetEvent(g_uia->stop);  // the thread exits on its own; we never wait for it on the UI thread
    ReleaseUia(g_uia);
    g_uia = nullptr;
}

RECT WidgetsButtonRect() {
    RECT r{};
    if (!g_uia) return r;
    AcquireSRWLockShared(&g_uia->lock);
    r = g_uia->rect;
    ReleaseSRWLockShared(&g_uia->lock);
    return r;
}

RECT TaskButtonsRect() {
    RECT r{};
    if (!g_uia) return r;
    AcquireSRWLockShared(&g_uia->lock);
    r = g_uia->tasks;
    ReleaseSRWLockShared(&g_uia->lock);
    return r;
}

// ---- drawing ----------------------------------------------------------------------------------

void ApplyTipTheme() {
    if (!g_tip) return;
    using SetWindowThemeFn = HRESULT(WINAPI*)(HWND, LPCWSTR, LPCWSTR);
    static HMODULE ux = LoadLibraryExW(L"uxtheme.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    static auto setTheme = ux ? (SetWindowThemeFn)GetProcAddress(ux, "SetWindowTheme") : nullptr;
    if (setTheme) {
        setTheme(g_tip, g_light ? L"Explorer" : L"DarkMode_Explorer", nullptr);
        SendMessageW(g_tip, WM_THEMECHANGED, 0, 0);  // our own tooltip window, same thread
    }
}

wchar_t Glyph(DeviceKind k, bool bluetooth) {
    switch (k) {
        case DeviceKind::Headset:  return 0xE7F6;  // Headphone
        case DeviceKind::Mouse:    return 0xE962;  // Mouse
        case DeviceKind::Keyboard: return 0xE765;  // KeyboardClassic
        case DeviceKind::Gamepad:  return 0xE7FC;  // Game
        case DeviceKind::Phone:    return 0xE8EA;  // CellPhone
        default:                   return bluetooth ? 0xE702 : 0xE772;  // Bluetooth / Devices
    }
}
constexpr wchar_t kBolt = 0xE945;            // LightningBolt
constexpr wchar_t kBatteryUnknown = 0xE996;  // shown when there is nothing to display

// Creates a font, falling back when the preferred face is not installed (GDI would silently substitute).
HFONT MakeFont(int px, int weight, const wchar_t* face, const wchar_t* fallback) {
    for (const wchar_t* f : { face, fallback }) {
        HFONT h = CreateFontW(-px, 0, 0, 0, weight, 0, 0, 0, DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS,
                              ANTIALIASED_QUALITY, DEFAULT_PITCH, f);
        HDC dc = CreateCompatibleDC(nullptr);
        HGDIOBJ o = SelectObject(dc, h);
        wchar_t got[LF_FACESIZE] = {};
        GetTextFaceW(dc, LF_FACESIZE, got);
        SelectObject(dc, o);
        DeleteDC(dc);
        if (!_wcsicmp(got, f) || f == fallback) return h;
        DeleteObject(h);
    }
    return nullptr;
}

// Grayscale coverage mask of a string, cropped to its ink bounds.
struct Mask {
    int w = 0, h = 0;
    std::vector<BYTE> a;
};

Mask RenderMask(const std::wstring& s, HFONT font) {
    Mask m;
    HDC dc = CreateCompatibleDC(nullptr);
    HGDIOBJ of = SelectObject(dc, font);
    SIZE sz;
    GetTextExtentPoint32W(dc, s.c_str(), (int)s.size(), &sz);
    int W = sz.cx + 8, H = sz.cy + 8;
    BITMAPINFO bi{};
    bi.bmiHeader = { sizeof(BITMAPINFOHEADER), W, -H, 1, 32, BI_RGB };
    void* bits = nullptr;
    HBITMAP bmp = CreateDIBSection(dc, &bi, DIB_RGB_COLORS, &bits, nullptr, 0);
    HGDIOBJ ob = SelectObject(dc, bmp);
    memset(bits, 0, (size_t)W * H * 4);
    SetBkMode(dc, TRANSPARENT);
    SetTextColor(dc, RGB(255, 255, 255));
    TextOutW(dc, 4, 4, s.c_str(), (int)s.size());
    GdiFlush();
    auto* p = static_cast<DWORD*>(bits);
    int x0 = W, y0 = H, x1 = -1, y1 = -1;
    for (int y = 0; y < H; y++)
        for (int x = 0; x < W; x++)
            if (p[y * W + x] & 0xFF) { x0 = std::min(x0, x); x1 = std::max(x1, x); y0 = std::min(y0, y); y1 = std::max(y1, y); }
    if (x1 >= 0) {
        m.w = x1 - x0 + 1;
        m.h = y1 - y0 + 1;
        m.a.resize((size_t)m.w * m.h);
        for (int y = 0; y < m.h; y++)
            for (int x = 0; x < m.w; x++) m.a[y * m.w + x] = (BYTE)(p[(y0 + y) * W + x0 + x] & 0xFF);
    }
    SelectObject(dc, ob);
    SelectObject(dc, of);
    DeleteObject(bmp);
    DeleteDC(dc);
    return m;
}

struct Rgb { int r, g, b; };

struct Canvas {
    int w, h;
    std::vector<DWORD> px;  // premultiplied BGRA
    Canvas(int w_, int h_) : w(w_), h(h_), px((size_t)w_ * h_, 0) {}
    void Blend(int x, int y, Rgb c, int a) {  // source-over, a = 0..255
        if (x < 0 || y < 0 || x >= w || y >= h || a <= 0) return;
        DWORD d = px[y * w + x];
        int inv = 255 - a;
        int da = d >> 24, dr = (d >> 16) & 255, dg = (d >> 8) & 255, db = d & 255;
        int oa = a + da * inv / 255;
        int orr = c.r * a / 255 + dr * inv / 255;
        int og = c.g * a / 255 + dg * inv / 255;
        int ob = c.b * a / 255 + db * inv / 255;
        px[y * w + x] = ((DWORD)oa << 24) | ((DWORD)orr << 16) | ((DWORD)og << 8) | (DWORD)ob;
    }
    void Draw(const Mask& m, int x, int y, Rgb c, int alpha) {
        for (int j = 0; j < m.h; j++)
            for (int i = 0; i < m.w; i++) Blend(x + i, y + j, c, m.a[j * m.w + i] * alpha / 255);
    }
};

struct Piece { Mask m; Rgb color; int alpha; int gapAfter; };

Rgb Brand(unsigned short vid, Rgb fallback) {
    if (!style.brands) return fallback;
    switch (vid) {
        case 0x1532: return LightPlate() ? Rgb{0,118,20} : Rgb{68,214,44};
        case 0x046D: return LightPlate() ? Rgb{0,98,164} : Rgb{40,193,248};
        case 0x1038: return LightPlate() ? Rgb{166,67,0} : Rgb{255,142,72};
        case 0x1B1C: return LightPlate() ? Rgb{130,99,0} : Rgb{255,211,45};
        case 0x3554: return LightPlate() ? Rgb{0,111,113} : Rgb{99,221,210};
        case 0x054C: return LightPlate() ? Rgb{20,74,176} : Rgb{133,179,255};
        default: return fallback;
    }
}

Mask Gauge(int percent, bool ring) {
    int w = Px(ring ? 26 : 23), h = Px(ring ? 26 : 12);
    Mask m{w, h, std::vector<BYTE>(w * h)};
    int stroke = std::max(1, Px(1));
    for (int y = 0; y < h; ++y) {
        for (int x = 0; x < w; ++x) {
            auto& alpha = m.a[y * w + x];
            if (ring) {
                double dx = x + .5 - w / 2., dy = y + .5 - h / 2.;
                double angle = std::atan2(dx, -dy) / 6.28318530718;
                if (angle < 0) angle += 1;
                double coverage = std::clamp(Px(1) + .5 - std::abs(std::hypot(dx, dy) - (w / 2. - Px(2))), 0., 1.);
                alpha = BYTE(coverage * (angle * 100 < percent ? 255 : 70));
            } else {
                int end = w - Px(3);
                if (x >= end) alpha = x > end && y >= h / 3 && y < h * 2 / 3 ? 180 : 0;
                else if (x < stroke || x >= end - stroke || y < stroke || y >= h - stroke) alpha = 180;
                else if (y >= 2 * stroke && y < h - 2 * stroke && x >= 2 * stroke &&
                         x < 2 * stroke + (end - 4 * stroke) * percent / 100) alpha = 255;
            }
        }
    }
    return m;
}

void CenterMask(Mask& target, const Mask& source, int top) {
    int left = (target.w - source.w) / 2;
    for (int y = 0; y < source.h; ++y)
        for (int x = 0; x < source.w; ++x)
            if (left + x >= 0 && left + x < target.w && top + y >= 0 && top + y < target.h) {
                BYTE& a = target.a[(top + y) * target.w + left + x];
                a = std::max(a, source.a[y * source.w + x]);
            }
}

Mask CompactIcon(const Mask& icon, const Mask& level) {
    int w = std::max(icon.w, level.w);
    int h = icon.h + level.h + Px(3);
    Mask stack{w, h, std::vector<BYTE>(w * h)};
    CenterMask(stack, icon, 0);
    CenterMask(stack, level, h - level.h);
    return stack;
}

std::vector<Piece> Layout(HWND target, int& width, int barWidth) {
    Rgb fg = LightPlate() ? Rgb{ 0, 0, 0 } : Rgb{ 255, 255, 255 };
    Rgb red = LightPlate() ? Rgb{ 196, 30, 40 } : Rgb{ 255, 90, 90 };
    Rgb charge = LightPlate() ? Rgb{ 0, 112, 67 } : Rgb{ 116, 224, 169 };
    HFONT icons = MakeFont(Px(16), FW_NORMAL, L"Segoe Fluent Icons", L"Segoe MDL2 Assets");
    HFONT bolt = MakeFont(Px(11), FW_NORMAL, L"Segoe Fluent Icons", L"Segoe MDL2 Assets");
    HFONT text = MakeFont(Px(12), FW_NORMAL, L"Segoe UI", L"Segoe UI");

    std::vector<Piece> out;
    bool compact = style.compact && int(g_items.size()) * Px(78) > barWidth / 3;
    DWORD mode = compact ? 2 : style.mode;
    g_itemEnds.clear(); int itemX = Px(8);
    if (g_items.empty() && !style.mic && !style.output) out.push_back({ RenderMask(std::wstring(1, kBatteryUnknown), icons), fg, 110, 0 });
    for (size_t i = 0; i < g_items.size(); i++) {
        const auto& it = g_items[i];
        size_t first = out.size();
        int a = it.dim ? 120 : 255;
        Rgb accent = it.charging ? charge : it.low ? red : Brand(it.vid, fg);
        wchar_t glyph = it.offline ? 0xE711 : Glyph(it.kind, it.bluetooth);
        std::wstring t = !it.text.empty() ? it.text : it.percent >= 0 ? std::to_wstring(it.percent) + L"%" : L"?";
        if (!style.percent && !t.empty() && t.back() == L'%') t.pop_back();
        auto icon = RenderMask(std::wstring(1, glyph), (mode == 2 || mode == 6) ? bolt : icons);
        if (mode == 6 && it.percent >= 0) {
            // Reserve a separate cap above the device so the icon stays legible.
            auto cap = Gauge(it.percent, false);
            out.push_back({ CompactIcon(cap, icon), accent, a, Px(3) });
        } else if (mode == 2 && it.percent >= 0) {
            auto ring = Gauge(it.percent, true);
            CenterMask(ring, icon, (ring.h - icon.h) / 2);
            out.push_back({ std::move(ring), accent, a, Px(3) });
        } else if (mode == 4 || mode == 5) {
            Mask level;
            if (mode == 5 && it.percent >= 0 && it.text.empty()) {
                int w = Px(24), h = Px(3);
                level = Mask{ w, h, std::vector<BYTE>(w * h, 65) };
                for (int y = 0; y < h; ++y)
                    for (int x = 0; x < w * it.percent / 100; ++x) level.a[y*w+x] = 255;
            } else level = RenderMask(t, text);
            out.push_back({ CompactIcon(icon, level), accent, a, Px(3) });
        } else {
            out.push_back({ std::move(icon), accent, a, Px(4) });
            if (mode != 1 || it.percent < 0 || !it.text.empty())
                out.push_back({ RenderMask(t, text), accent, a, Px(2) });
            if ((mode == 1 || mode == 3) && it.percent >= 0)
                out.push_back({ Gauge(it.percent, false), accent, a, Px(4) });
        }
        if (style.connection && !compact && !it.offline) {
            wchar_t connection = it.bluetooth ? 0xE702 : it.via.find(L"USB") != std::wstring::npos ? 0xE88E : 0xE701;
            out.push_back({ RenderMask(std::wstring(1, connection), bolt), fg, a, Px(4) });
        }
        if (it.charging) {
            int opacity = style.animate && (GetTickCount64() / 1000) % 2 ? a / 2 : a;
            out.push_back({ RenderMask(std::wstring(1, kBolt), bolt), charge, opacity, 0 });
        }
        out.back().gapAfter = i + 1 < g_items.size() ? Px(14) : 0;
        for (size_t j=first;j<out.size();++j) itemX += out[j].m.w + out[j].gapAfter;
        g_itemEnds.push_back(itemX);
    }
    auto& hits = audioHits[target];
    hits.clear();
    auto addButton = [&](wchar_t glyph, widget::Action command) {
        if (!out.empty()) {
            out.back().gapAfter = Px(14);
            itemX += Px(14);
        }
        auto mask = RenderMask(std::wstring(1, glyph), icons);
        hits.push_back({itemX - Px(7), itemX + mask.w + Px(7), command});
        itemX += mask.w;
        out.push_back({ std::move(mask), fg, 255, 0 });
    };
    if (style.mic) addButton(0xE720, widget::MuteMic);
    if (style.output) addButton(0xE767, widget::MuteOutput);
    DeleteObject(icons);
    DeleteObject(bolt);
    DeleteObject(text);

    width = Px(8) * 2;
    for (auto& p : out) width += p.m.w + p.gapAfter;
    return out;
}

int TaskbarHeight() {
    RECT bar{};
    GetWindowRect(g_taskbar, &bar);  // reading a rectangle never sends a message to Explorer
    return bar.bottom - bar.top;
}

SIZE RenderStrip(HWND target, int H, int barWidth, bool mixer = false) {
    int W = 0;
    std::vector<Piece> pieces;
    if (mixer) {
        HFONT font = MakeFont(Px(16), FW_NORMAL, L"Segoe Fluent Icons", L"Segoe MDL2 Assets");
        auto glyph = RenderMask(std::wstring(1, speaker), font);
        Mask mask{Px(20), glyph.h, std::vector<BYTE>(Px(20) * glyph.h)};
        CenterMask(mask, glyph, 0);
        DeleteObject(font);
        W = mask.w + 2 * Px(8);
        pieces.push_back({std::move(mask), g_light ? Rgb{0,0,0} : Rgb{255,255,255}, 255, 0});
        audioHits[target] = {{0, W, widget::Mixer}};
    } else pieces = Layout(target, W, barWidth);
    if (W <= 0 || H <= 0 || H > barWidth) return {};
    Canvas cv(W, H);

    // Nearly transparent background so the whole strip receives mouse input,
    // plus a rounded hover highlight like the system tray icons have.
    for (auto& p : cv.px) p = 0x01000000;
    auto roundRect = [&](int inset, int r, Rgb c, int a) {
        for (int y = inset; y < H - inset; y++)
            for (int x = 0; x < W; x++) {
                int dx = x < r ? r - x : (x >= W - r ? x - (W - r - 1) : 0);
                int dy = y < inset + r ? inset + r - y : (y >= H - inset - r ? y - (H - inset - r - 1) : 0);
                if (dx * dx + dy * dy <= r * r) cv.Blend(x, y, c, a);
            }
    };
    if (!mixer && g_background) {
        Rgb colours[] = {g_light ? Rgb{243,243,243} : Rgb{32,32,32}, {42,44,48}, {20,35,65}, {22,54,46}, {58,31,60}};
        roundRect(Px(4), std::min(Px(style.radius), std::max(0, (H - Px(8))/2)),
                  colours[style.colour], style.opacity * 255 / 100);
    }
    if (mixer ? target == hoveredMixer : g_hover) roundRect(Px(4), Px(4), g_light ? Rgb{ 0, 0, 0 } : Rgb{ 255, 255, 255 }, g_light ? 20 : 26);

    int x = Px(8);
    for (auto& p : pieces) {
        cv.Draw(p.m, x, (H - p.m.h) / 2, p.color, p.alpha);
        x += p.m.w + p.gapAfter;
    }

    HDC screen = GetDC(nullptr);
    HDC mem = CreateCompatibleDC(screen);
    BITMAPINFO bi{};
    bi.bmiHeader = { sizeof(BITMAPINFOHEADER), W, -H, 1, 32, BI_RGB };
    void* bits = nullptr;
    HBITMAP bmp = CreateDIBSection(mem, &bi, DIB_RGB_COLORS, &bits, nullptr, 0);
    if (bmp && bits) {
        memcpy(bits, cv.px.data(), (size_t)W * H * 4);
        HGDIOBJ ob = SelectObject(mem, bmp);
        SIZE sz{ W, H };
        POINT src{ 0, 0 };
        BLENDFUNCTION bf{ AC_SRC_OVER, 0, 255, AC_SRC_ALPHA };
        UpdateLayeredWindow(target, screen, nullptr, &sz, mem, &src, 0, &bf, ULW_ALPHA);
        SelectObject(mem, ob);
        DeleteObject(bmp);
    }
    DeleteDC(mem);
    ReleaseDC(nullptr, screen);
    return { W, H };
}

// App volumes has its own hit target and background, even with no visible batteries.
struct MixerButton {
    HWND window{};
    SIZE size{};
    int dpi{};
    bool light{};
    wchar_t glyph{};
};
std::map<HWND, MixerButton> mixers;

void RemoveMixer(HWND strip) {
    auto it = mixers.find(strip);
    if (it == mixers.end()) return;
    if (hoveredMixer == it->second.window) hoveredMixer = nullptr;
    audioHits.erase(it->second.window);
    DestroyWindow(it->second.window);
    mixers.erase(it);
}

void HidePair(HWND strip) {
    if (!strip) return;
    ShowWindow(strip, SW_HIDE);
    auto it = mixers.find(strip);
    if (it != mixers.end()) ShowWindow(it->second.window, SW_HIDE);
}

bool TaskbarAbove(HWND window, HWND bar);

// Return the space reserved between the strip and the notification area.
int PlaceMixer(HWND strip, HWND bar, int edge, int y, int height, int dpi, bool rtl) {
    if (!style.mixer) { RemoveMixer(strip); return 0; }
    auto& button = mixers[strip];
    if (!button.window) {
        button.window = CreateWindowExW(WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE,
            kClass, L"App volumes", WS_POPUP, 0, 0, 0, 0, nullptr, nullptr, GetModuleHandleW(nullptr), nullptr);
        if (!button.window) return 0;
    }
    if (button.dpi != dpi || button.size.cy != height || button.light != g_light || button.glyph != speaker) {
        renderDpi = dpi;
        button.size = RenderStrip(button.window, height, height * 2, true);
        renderDpi = 0;
        button.dpi = dpi;
        button.light = g_light;
        button.glyph = speaker;
    }
    RECT current{};
    int x = rtl ? edge : edge - button.size.cx;
    if (!IsWindowVisible(button.window) || !GetWindowRect(button.window, &current) ||
        current.left != x || current.top != y || current.bottom - current.top != height || TaskbarAbove(button.window, bar))
        SetWindowPos(button.window, HWND_TOPMOST, x, y, button.size.cx, height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    return button.size.cx + MulDiv(5, dpi, 96);
}

void Paint() {
    if (!g_wnd || !g_taskbar) return;
    RECT bar{};
    GetWindowRect(g_taskbar, &bar);
    g_size = RenderStrip(g_wnd, bar.bottom - bar.top, bar.right - bar.left);
    ++paintGeneration;
    g_lastRect = {};
}

// ---- placement --------------------------------------------------------------------------------

bool IsShellWindow(HWND w) {
    wchar_t cls[64]{};
    GetClassNameW(w, cls, ARRAYSIZE(cls));
    return !wcscmp(cls, L"Progman") || !wcscmp(cls, L"WorkerW") || !wcscmp(cls, L"Shell_TrayWnd") ||
           !wcscmp(cls, L"Shell_SecondaryTrayWnd") || !wcscmp(cls, L"Windows.UI.Core.CoreWindow") ||
           !wcscmp(cls, L"XamlExplorerHostIslandWindow") || !wcscmp(cls, L"TopLevelWindowForOverflowXamlIsland");
}

// A tray popup can take focus without uncovering the desktop. Walk down to
// the first normal window on this monitor instead of relying on foreground alone.
bool FullscreenOnMonitor(HMONITOR mon) {
    MONITORINFO mi{ sizeof(mi) };
    if (!GetMonitorInfoW(mon, &mi)) return false;
    const RECT& screen = mi.rcMonitor;
    HWND fg = GetForegroundWindow();
    int guard = 0;
    for (HWND w = GetTopWindow(nullptr); w && guard++ < 512; w = GetWindow(w, GW_HWNDNEXT)) {
        if (w == g_wnd || !IsWindowVisible(w) || IsIconic(w) || IsShellWindow(w) ||
            MonitorFromWindow(w, MONITOR_DEFAULTTONULL) != mon) continue;
        RECT r{};
        if (!GetWindowRect(w, &r) || IsRectEmpty(&r)) continue;
        DWORD cloaked = 0;
        if (SUCCEEDED(DwmGetWindowAttribute(w, DWMWA_CLOAKED, &cloaked, sizeof(cloaked))) && cloaked) continue;
        LONG_PTR ex = GetWindowLongPtrW(w, GWL_EXSTYLE);
        if (ex & (WS_EX_NOACTIVATE | WS_EX_TRANSPARENT)) continue;
        if (widget::CoversMonitor(r.left, r.top, r.right, r.bottom, screen.left, screen.top, screen.right, screen.bottom))
            return true;
        if (ex & WS_EX_TOOLWINDOW || (GetWindowLongPtrW(w, GWL_STYLE) & WS_POPUP)) continue;
        if (w == fg) {
            QUERY_USER_NOTIFICATION_STATE state{};
            return SUCCEEDED(SHQueryUserNotificationState(&state)) &&
                (state == QUNS_RUNNING_D3D_FULL_SCREEN || state == QUNS_PRESENTATION_MODE);
        }
        return false;
    }
    return false;
}

// Alt+Tab / Task View: the switcher covers the screen and dims everything behind it. Our topmost
// window would float on top of it, looking detached from the taskbar, so it hides meanwhile.
bool TaskSwitcherActive() {
    if (g_switching) return true;
    HWND fg = GetForegroundWindow();
    if (!fg) return false;
    wchar_t cls[64]{};
    GetClassNameW(fg, cls, ARRAYSIZE(cls));
    if (!wcscmp(cls, L"MultitaskingViewFrame") || !wcscmp(cls, L"TaskSwitcherWnd") || !wcscmp(cls, L"TaskSwitcherOverlayWnd"))
        return true;
    if (wcscmp(cls, L"XamlExplorerHostIslandWindow") != 0) return false;
    wchar_t title[64]{};
    GetWindowTextW(fg, title, ARRAYSIZE(title));
    if (!wcscmp(title, L"Task Switching") || !wcscmp(title, L"Task View")) return true;
    // Other languages: the switcher host is a window as large as its monitor.
    MONITORINFO mi{ sizeof(mi) };
    RECT r{};
    if (!GetWindowRect(fg, &r) || !GetMonitorInfoW(MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST), &mi)) return false;
    long w = mi.rcMonitor.right - mi.rcMonitor.left, h = mi.rcMonitor.bottom - mi.rcMonitor.top;
    return (r.right - r.left) * 10 >= w * 9 && (r.bottom - r.top) * 10 >= h * 9;
}

// True when the taskbar window currently sits above us in the topmost band (e.g. it was clicked).
bool TaskbarAbove(HWND window, HWND bar) {
    int guard = 0;
    for (HWND h = GetWindow(window, GW_HWNDPREV); h && guard < 512; h = GetWindow(h, GW_HWNDPREV), guard++)
        if (h == bar) return true;
    return false;
}

void SyncMirrors() {
    if (!style.mirror && mirrors.empty()) return;
    std::vector<HWND> bars;
    if (style.mirror) {
        HWND bar = nullptr;
        while ((bar = FindWindowExW(nullptr, bar, L"Shell_SecondaryTrayWnd", nullptr)))
            bars.push_back(bar);
    }
    for (auto it = mirrors.begin(); it != mirrors.end();) {
        if (std::find(bars.begin(), bars.end(), it->first) != bars.end()) { ++it; continue; }
        RemoveMixer(it->second.window);
        audioHits.erase(it->second.window);
        DestroyWindow(it->second.window);
        it = mirrors.erase(it);
    }
    for (auto bar : bars) {
        auto& copy = mirrors[bar];
        RECT bounds{}, visible{};
        GetWindowRect(bar, &bounds);
        HMONITOR mon = MonitorFromWindow(bar, MONITOR_DEFAULTTONEAREST);
        MONITORINFO mi{ sizeof(mi) };
        GetMonitorInfoW(mon, &mi);
        IntersectRect(&visible, &bounds, &mi.rcMonitor);
        int height = bounds.bottom - bounds.top, width = bounds.right - bounds.left;
        if (!IsWindowVisible(bar) || height >= width || height <= 0 ||
            (visible.bottom - visible.top) * 2 < height || FullscreenOnMonitor(mon) ||
            TaskSwitcherActive() || (!StripVisible() && !style.mixer)) {
            HidePair(copy.window);
            continue;
        }
        if (!copy.window) {
            copy.window = CreateWindowExW(WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE,
                kClass, L"Relay", WS_POPUP, 0, 0, 0, 0, nullptr, nullptr, GetModuleHandleW(nullptr), nullptr);
            if (!copy.window) continue;
        }
        int dpi = int(GetDpiForWindow(bar));
        if (copy.dpi != dpi || copy.size.cy != height || copy.generation != paintGeneration) {
            // Hit testing for drag-to-reorder belongs to the primary strip.
            auto ends = std::move(g_itemEnds);
            renderDpi = dpi;
            copy.size = RenderStrip(copy.window, height, width);
            renderDpi = 0;
            g_itemEnds = std::move(ends);
            copy.dpi = dpi;
            copy.generation = paintGeneration;
        }
        int inset = MulDiv(100 + taskbarOffset, dpi, 96);
        int gap = PlaceMixer(copy.window, bar, bounds.right - inset, bounds.top, height, dpi, false);
        if (!StripVisible()) { ShowWindow(copy.window, SW_HIDE); continue; }
        int x = bounds.right - inset - copy.size.cx - gap;
        SetWindowPos(copy.window, HWND_TOPMOST, std::max(int(bounds.left), x), bounds.top,
            copy.size.cx, height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }
}

void Sync(bool forceRaise) {
    if (!widget::Alive()) return;
    if (Dpi() != g_lastDpi) { g_lastDpi = Dpi(); Paint(); }
    if (g_size.cy != TaskbarHeight()) Paint();
    SyncMirrors();

    RECT bar{};
    GetWindowRect(g_taskbar, &bar);
    HMONITOR mon = MonitorFromWindow(g_taskbar, MONITOR_DEFAULTTOPRIMARY);
    MONITORINFO mi{ sizeof(mi) };
    GetMonitorInfoW(mon, &mi);
    RECT onScreen{};
    IntersectRect(&onScreen, &bar, &mi.rcMonitor);
    int barH = bar.bottom - bar.top;
    // Auto-hidden taskbar slides off screen; a fullscreen app hides it under itself.
    bool show = (StripVisible() || style.mixer) && IsWindowVisible(g_taskbar) && barH > 0 && (onScreen.bottom - onScreen.top) * 2 >= barH &&
                !FullscreenOnMonitor(mon) && !TaskSwitcherActive();
    if (!show) {
        HidePair(g_wnd);
        g_lastRect = {};
        return;
    }

    HWND tray = FindWindowExW(g_taskbar, nullptr, L"TrayNotifyWnd", nullptr);
    if (!tray) { HidePair(g_wnd); return; }
    RECT tr{};
    GetWindowRect(tray, &tr);
    // Right-to-left Windows (Hebrew, Arabic) mirrors the taskbar: the tray is on the left and we
    // sit to its right.
    bool rtl = (GetWindowLongW(g_taskbar, GWL_EXSTYLE) & WS_EX_LAYOUTRTL) != 0;
    int edge = rtl ? tr.right : tr.left;
    // Windows 10: News and Interests / Weather sits in ShellFeedsTaskbarViewWindow immediately left of the tray.
    HWND feeds = FindWindowExW(g_taskbar, nullptr, L"ShellFeedsTaskbarViewWindow", nullptr);
    if (!rtl && feeds && IsWindowVisible(feeds)) {
        RECT fr{};
        GetWindowRect(feeds, &fr);
        if (fr.left < edge && fr.right > fr.left) edge = fr.left;
    }
    // Step past the Widgets button when it sits where we would go.
    RECT wb = WidgetsButtonRect();
    if (wb.right > wb.left && wb.top < bar.bottom && wb.bottom > bar.top &&
        (rtl ? wb.left < edge + g_size.cx + Px(2) && wb.right > edge : wb.right > edge - g_size.cx - Px(2) && wb.left < edge))
        edge = rtl ? wb.right : wb.left;

    int x = rtl ? edge + Px(2) : edge - g_size.cx - Px(2);
    // Optional user override in DPI-independent pixels (e.g. for custom padding).
    x += rtl ? Px(taskbarOffset) : -Px(taskbarOffset);

    // Windows 11 can't be asked to make room, so never draw over the app buttons:
    // use the other end of the taskbar, or hide until there is space again.
    widget::Slot slot = widget::Slot::Right;
    int leftStart = bar.left + Px(8);
    int mixerWidth = style.mixer ? Px(41) : 0;  // button plus spacing, as PlaceMixer returns
    int stripWidth = StripVisible() ? int(g_size.cx) : 0;
    if (!rtl) {
        if (wb.right > wb.left && wb.right < (bar.left + bar.right) / 2) leftStart = wb.right + Px(4);
        RECT tasks = TaskButtonsRect();
        int need = stripWidth + mixerWidth + Px(2) + Px(taskbarOffset);
        slot = widget::PickSlot(need, leftStart, edge, tasks.left, tasks.right);
    }
    if (slot == widget::Slot::None) {
        HidePair(g_wnd);
        g_lastRect = {};
        return;
    }
    bool onLeft = slot == widget::Slot::Left;
    if (onLeft) x = leftStart;

    int mixerEdge = onLeft ? x + stripWidth + mixerWidth : rtl ? x : x + g_size.cx;
    int gap = PlaceMixer(g_wnd, g_taskbar, mixerEdge, bar.top, barH, Dpi(), rtl);
    if (!StripVisible()) { ShowWindow(g_wnd, SW_HIDE); return; }
    if (!onLeft) x += rtl ? gap : -gap;

    // Windows 10: Explorer re-expands the task buttons on its own layout passes; narrow them again.
    // SWP_ASYNCWINDOWPOS posts the request instead of waiting for Explorer to process it.
    if (!rtl && g_rebar && IsWindow(g_rebar)) {
        RECT rr{};
        GetWindowRect(g_rebar, &rr);
        if (rr.right > x && x > rr.left) {
            POINT tl{ rr.left, rr.top };
            ScreenToClient(g_taskbar, &tl);
            SetWindowPos(g_rebar, nullptr, tl.x, tl.y, x - rr.left, rr.bottom - rr.top,
                         SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
        }
    }

    RECT want{ x, bar.top, x + g_size.cx, bar.top + g_size.cy };
    bool moved = !EqualRect(&want, &g_lastRect);
    bool raise = forceRaise || !IsWindowVisible(g_wnd) || TaskbarAbove(g_wnd, g_taskbar);
    if (!moved && !raise) return;
    g_lastRect = want;
    SetWindowPos(g_wnd, HWND_TOPMOST, want.left, want.top, g_size.cx, g_size.cy,
                 SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_SHOWWINDOW);
}

// Out-of-context WinEvents arrive through our own message loop; coalesce them into one sync.
void CALLBACK OnWinEvent(HWINEVENTHOOK, DWORD event, HWND hwnd, LONG idObject, LONG idChild, DWORD, DWORD) {
    if (!g_wnd) return;
    if (event == EVENT_OBJECT_LOCATIONCHANGE && (hwnd != g_taskbar || idObject != OBJID_WINDOW || idChild != CHILDID_SELF))
        return;
    if (event == EVENT_SYSTEM_SWITCHSTART) {
        g_switching = true;
        HidePair(g_wnd);
        for (auto& pair : mirrors) HidePair(pair.second.window);
    }
    if (event == EVENT_SYSTEM_SWITCHEND) g_switching = false;
    if (!g_syncPosted) {
        g_syncPosted = true;
        PostMessageW(g_wnd, WM_WIDGET_SYNC, 0, 0);
    }
    // Opening a tray menu or flyout raises the taskbar over us a moment after the event that
    // announced it; check again shortly so we are covered for one frame at most, not until the next event.
    if (event != EVENT_OBJECT_LOCATIONCHANGE) SetTimer(g_wnd, kResyncTimer, 120, nullptr);
}

LRESULT CALLBACK WidgetProc(HWND h, UINT msg, WPARAM wp, LPARAM lp) {
    if (h != g_wnd && (msg == WM_MOUSEMOVE || msg == WM_MOUSELEAVE)) {
        const bool entering = msg == WM_MOUSEMOVE;
        if (entering != (hoveredMixer == h)) {
            for (auto& pair : mixers) {
                auto& button = pair.second;
                if (button.window != h) continue;
                if (entering) {
                    TRACKMOUSEEVENT track{sizeof(track), TME_LEAVE, h, 0};
                    TrackMouseEvent(&track);
                }
                hoveredMixer = entering ? h : nullptr;
                renderDpi = button.dpi;
                RenderStrip(h, button.size.cy, button.size.cy * 2, true);
                renderDpi = 0;
                break;
            }
        }
        return 0;
    }
    if (msg == WM_RBUTTONUP && AudioAction(h, GET_X_LPARAM(lp))) {
        PostMessageW(g_notify, g_clickMsg, widget::AudioMenu, 0);
        return 0;
    }
    if (msg == WM_MOUSEWHEEL) {
        POINT p{ GET_X_LPARAM(lp), GET_Y_LPARAM(lp) };
        ScreenToClient(h, &p);
        auto action = AudioAction(h, p.x);
        if (action == widget::MuteOutput || action == widget::Mixer) {
            PostMessageW(g_notify, g_clickMsg, GET_WHEEL_DELTA_WPARAM(wp) > 0 ? widget::Louder : widget::Quieter, 0);
            return 0;
        }
    }
    if (msg == WM_LBUTTONUP && (h != g_wnd || (g_drag < 0 && GetCapture() == h))) {
        if (auto action = AudioAction(h, GET_X_LPARAM(lp))) {
            if (h == g_wnd) {
                ReleaseCapture();
                if (action != AudioAction(h, g_dragX)) return 0;
            }
            PostMessageW(g_notify, g_clickMsg, action, 0);
            return 0;
        }
    }
    if (h != g_wnd) {
        if (msg == WM_MOUSEACTIVATE) return MA_NOACTIVATE;
        if (msg == WM_LBUTTONUP || msg == WM_RBUTTONUP) PostMessageW(g_notify, g_clickMsg, msg == WM_RBUTTONUP ? widget::Menu : widget::BatteryPanel, 0);
        return DefWindowProcW(h, msg, wp, lp);
    }
    switch (msg) {
        case WM_WIDGET_SYNC:
            g_syncPosted = false;
            Sync(false);
            return 0;
        case WM_TIMER:
            if (wp == kResyncTimer) {
                KillTimer(h, kResyncTimer);
                Sync(false);
                return 0;
            }
            break;
        case WM_MOUSEMOVE:
            if (!g_hover) {
                g_hover = true;
                TRACKMOUSEEVENT t{ sizeof(t), TME_LEAVE, h, 0 };
                TrackMouseEvent(&t);
                Paint();
                Sync(false);
            }
            return 0;
        case WM_MOUSELEAVE:
            g_hover = false;
            Paint();
            Sync(false);
            return 0;
        case WM_LBUTTONDOWN:
            g_dragX = GET_X_LPARAM(lp); g_drag = HitItem(g_dragX); SetCapture(h); return 0;
        case WM_CAPTURECHANGED: g_drag = -1; return 0;
        case WM_LBUTTONUP: {
            int from = g_drag; g_drag = -1; ReleaseCapture();
            int x = GET_X_LPARAM(lp); int to = HitItem(x);
            if (to < 0 && !g_items.empty()) to = int(g_items.size())-1;
            if (from >= 0 && from < int(g_items.size()) && to >= 0 && abs(x-g_dragX) > Px(5)) {
                auto item = g_items[from]; g_items.erase(g_items.begin()+from); g_items.insert(g_items.begin()+to,item);
                for (auto& item:g_items) g_order.erase(std::remove(g_order.begin(),g_order.end(),item.key),g_order.end());
                for (auto& item:g_items) g_order.push_back(item.key);
                SaveOrder(); Paint(); return 0;
            }
            PostMessageW(g_notify, g_clickMsg, widget::BatteryPanel, 0); return 0;
        }
        case WM_RBUTTONUP:
            PostMessageW(g_notify, g_clickMsg, widget::Menu, 0);
            return 0;
        case WM_MOUSEACTIVATE:
            return MA_NOACTIVATE;
    }
    return DefWindowProcW(h, msg, wp, lp);
}

}  // namespace

namespace widget {

DWORD Setting(const wchar_t* name, DWORD fallback) {
    DWORD value{}, size = sizeof(value);
    return RegGetValueW(HKEY_CURRENT_USER, L"Software\\Relay", name, RRF_RT_REG_DWORD,
                        nullptr, &value, &size) == ERROR_SUCCESS ? value : fallback;
}

void SetOutput(int level) {
    wchar_t next = VolumeGlyph(level);
    if (speaker == next) return;
    speaker = next;
    for (auto& pair : mixers) {
        auto& button = pair.second;
        if (!IsWindowVisible(button.window)) continue;
        renderDpi = button.dpi;
        RenderStrip(button.window, button.size.cy, button.size.cy * 2, true);
        renderDpi = 0;
        button.glyph = next;
    }
}

void ReloadStyle() {
    taskbarOffset = int(std::min<DWORD>(400, Setting(L"TaskbarOffset", 0)));
    showBatteries = Setting(L"TaskbarWidget", 1) != 0;
    style = { Setting(L"BatteryStyle", 0), Setting(L"ShowPercent", 1) != 0,
        Setting(L"BrandColors", 0) != 0, Setting(L"ConnectionIcons", 0) != 0,
        Setting(L"CompactRings", 1) != 0, Setting(L"AnimateCharge", 0) != 0,
        Setting(L"AllMonitors", 0) != 0, Setting(L"HideEmpty", 1) != 0,
        Setting(L"WidgetMic", 1) != 0, Setting(L"WidgetOutput", 1) != 0, Setting(L"WidgetMixer", 1) == 1,
        int(std::min<DWORD>(4, Setting(L"PlateColour", 0))),
        int(std::clamp<DWORD>(Setting(L"PlateOpacity", 95), 10, 100)),
        int(std::min<DWORD>(16, Setting(L"PlateRadius", 6))) };
}

bool Create(HINSTANCE inst, HWND notifyWnd, UINT clickMsg, bool lightTheme) {
    Destroy();
    g_taskbar = FindWindowW(L"Shell_TrayWnd", nullptr);
    if (!g_taskbar || !IsWindowVisible(g_taskbar) || !FindWindowExW(g_taskbar, nullptr, L"TrayNotifyWnd", nullptr)) {
        g_taskbar = nullptr;
        return false;
    }
    RECT tb{};
    GetWindowRect(g_taskbar, &tb);
    if (tb.bottom - tb.top <= 0 || tb.bottom - tb.top > tb.right - tb.left) { g_taskbar = nullptr; return false; }  // vertical: tray icons
    GetWindowThreadProcessId(g_taskbar, &g_explorerPid);
    // Windows 11's taskbar is a XAML island; on Windows 10 the task buttons live in ReBarWindow32
    // and have to be narrowed so they never slide under the widget.
    g_rebar = FindWindowExW(g_taskbar, nullptr, L"Windows.UI.Composition.DesktopWindowContentBridge", nullptr)
                  ? nullptr
                  : FindWindowExW(g_taskbar, nullptr, L"ReBarWindow32", nullptr);
    g_notify = notifyWnd;
    g_clickMsg = clickMsg;
    g_light = lightTheme;

    static bool registered = false;
    if (!registered) {
        WNDCLASSEXW wc{ sizeof(wc) };
        wc.lpfnWndProc = WidgetProc;
        wc.hInstance = inst;
        wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
        wc.lpszClassName = kClass;
        registered = RegisterClassExW(&wc) != 0;
    }
    // Top-level, no parent and no owner: never shares an input queue with Explorer.
    g_wnd = CreateWindowExW(WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE, kClass,
                            L"Relay taskbar status", WS_POPUP, 0, 0, 1, 1, nullptr, nullptr, inst, nullptr);
    if (!g_wnd) { g_taskbar = nullptr; return false; }

    INITCOMMONCONTROLSEX icc{ sizeof(icc), ICC_WIN95_CLASSES };
    InitCommonControlsEx(&icc);
    g_tip = CreateWindowExW(WS_EX_TOPMOST, TOOLTIPS_CLASSW, nullptr, WS_POPUP | TTS_ALWAYSTIP | TTS_NOPREFIX, 0, 0, 0, 0,
                            notifyWnd, nullptr, inst, nullptr);
    if (g_tip) {
        ApplyTipTheme();
        TTTOOLINFOW ti{ sizeof(ti) };
        ti.uFlags = TTF_IDISHWND | TTF_SUBCLASS;
        ti.hwnd = notifyWnd;
        ti.uId = (UINT_PTR)g_wnd;
        ti.lpszText = const_cast<wchar_t*>(g_tipText.empty() ? L"Relay" : g_tipText.c_str());
        SendMessageW(g_tip, TTM_ADDTOOLW, 0, (LPARAM)&ti);
        SendMessageW(g_tip, TTM_SETMAXTIPWIDTH, 0, 600);
    }

    // Follow the taskbar (auto-hide, size, DPI) and re-raise after it is clicked. Both hooks are
    // out-of-context: Explorer is never asked to load anything of ours.
    g_hookForeground = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, nullptr, OnWinEvent, 0, 0,
                                       WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
    g_hookLocation = SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE, nullptr, OnWinEvent,
                                     g_explorerPid, 0, WINEVENT_OUTOFCONTEXT);
    g_hookSwitch = SetWinEventHook(EVENT_SYSTEM_SWITCHSTART, EVENT_SYSTEM_SWITCHEND, nullptr, OnWinEvent, 0, 0,
                                   WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
    // Tray icon menus (from any app) and Explorer's pop-ups raise the taskbar over us. Menu events are rare,
    // so listening to all processes costs nothing.
    g_hookExplorerUi = SetWinEventHook(EVENT_SYSTEM_MENUSTART, EVENT_SYSTEM_MENUPOPUPEND, nullptr, OnWinEvent,
                                       0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
    StartUia();

    g_lastDpi = Dpi();
    Paint();
    Sync(true);
    return true;
}

void Destroy() {
    while (!mixers.empty()) RemoveMixer(mixers.begin()->first);
    for (const auto& pair : mirrors) DestroyWindow(pair.second.window);
    mirrors.clear();
    audioHits.clear();
    if (g_hookForeground) { UnhookWinEvent(g_hookForeground); g_hookForeground = nullptr; }
    if (g_hookLocation) { UnhookWinEvent(g_hookLocation); g_hookLocation = nullptr; }
    if (g_hookSwitch) { UnhookWinEvent(g_hookSwitch); g_hookSwitch = nullptr; }
    if (g_hookExplorerUi) { UnhookWinEvent(g_hookExplorerUi); g_hookExplorerUi = nullptr; }
    g_switching = false;
    StopUia();
    if (g_rebar && IsWindow(g_rebar) && g_taskbar && IsWindow(g_taskbar)) {
        // Let Explorer lay the task buttons out again over the full width (posted, never waited for).
        RECT r;
        GetClientRect(g_taskbar, &r);
        PostMessageW(g_taskbar, WM_SIZE, SIZE_RESTORED, MAKELPARAM(r.right, r.bottom));
    }
    g_rebar = nullptr;
    if (g_tip) { DestroyWindow(g_tip); g_tip = nullptr; }
    if (g_wnd) { DestroyWindow(g_wnd); g_wnd = nullptr; }
    g_taskbar = nullptr;
    g_hover = false;
    g_syncPosted = false;
    g_lastRect = {};
}

bool Alive() { return g_wnd && IsWindow(g_wnd) && g_taskbar && IsWindow(g_taskbar); }

void SetItems(const std::vector<WidgetItem>& items, const std::wstring& tooltip) {
    LoadOrder(); g_items = items;
    std::stable_sort(g_items.begin(),g_items.end(),[](const WidgetItem& a,const WidgetItem& b){
        return std::find(g_order.begin(),g_order.end(),a.key) < std::find(g_order.begin(),g_order.end(),b.key);
    });
    if (tooltip != g_tipText) {
        g_tipText = tooltip;
        if (g_tip) {
            TTTOOLINFOW ti{ sizeof(ti) };
            ti.hwnd = g_notify;
            ti.uId = (UINT_PTR)g_wnd;
            ti.lpszText = const_cast<wchar_t*>(g_tipText.c_str());
            SendMessageW(g_tip, TTM_UPDATETIPTEXTW, 0, (LPARAM)&ti);
        }
    }
    Paint();
    Sync(false);
}

void SetLightTheme(bool light) {
    g_light = light;
    ApplyTipTheme();
    Paint();
    Sync(false);
}

void SetBackground(bool on) {
    g_background = on;
    Paint();
    Sync(false);
}

bool Reposition() {
    if (!Alive()) return false;
    if (showBatteries && style.animate && std::any_of(g_items.begin(), g_items.end(), [](const auto& item) { return item.charging; }))
        Paint();
    Sync(false);
    return true;
}

}  // namespace widget
