// Relay - a unified Windows peripheral hub with device status and supported controls.
#include <windows.h>
#include <shellapi.h>
#include <shlobj.h>
#include <dbt.h>
#include <initguid.h>
#include <hidclass.h>

#include <algorithm>
#include <atomic>
#include <cstdio>
#include <ctime>
#include <cwctype>
#include <fstream>
#include <sstream>
#include <map>
#include <set>
#include <string>
#include <vector>

#include "devices.h"
#include "widget.h"
#include "widget_actions.h"

namespace {

constexpr UINT WM_TRAY = WM_APP + 1;
constexpr UINT WM_RESULTS = WM_APP + 2;
constexpr UINT WM_WIDGET_CLICK = WM_APP + 3;
constexpr UINT WM_REFRESH_REQUEST = WM_APP + 4;
constexpr UINT WM_SETTINGS_CHANGED = WM_APP + 5;  // posted by the manager after it edits HKCU\Software\Relay
constexpr UINT_PTR TIMER_DEBOUNCE = 1;
constexpr UINT_PTR TIMER_WIDGET = 2;
constexpr DWORD POLL_INTERVAL_MS = 60 * 1000;
constexpr DWORD SLEEP_POLL_INTERVAL_MS = 20 * 1000;  // while a device sleeps: notice its return sooner
constexpr int LOW_BATTERY = 15;
constexpr UINT PLACEHOLDER_ID = 1;
constexpr UINT MIXER_ID = 2;
bool mixerAdded = false;
DWORD mixerLocation = 1;

enum MenuId : UINT {
    ID_OPEN_MANAGER = 99, ID_REFRESH = 100, ID_AUTOSTART, ID_HIDE_LAST_KNOWN, ID_WIDGET_BACKGROUND, ID_EXIT, ID_MODE_WIDGET, ID_MODE_TRAY,
    ID_QUICK_PANEL, ID_CLEAN_TEMP, ID_CLEAN_MEMORY, ID_MIXER,
    ID_DEVICE_FIRST = 1000
};

// Named events the manager (Relay.exe) listens on; the monitor never waits for an answer.
const wchar_t* kManagerShowEvent = L"Local\\RelayManagerShow";
const wchar_t* kManagerFlyoutEvent = L"Local\\RelayManagerFlyout";          // toggles the quick panel
const wchar_t* kManagerFlyoutShowEvent = L"Local\\RelayManagerFlyoutShow";  // opens it (double click)
const wchar_t* kManagerCleanTempEvent = L"Local\\RelayManagerCleanTemp";
const wchar_t* kManagerCleanMemoryEvent = L"Local\\RelayManagerCleanMemory";

const wchar_t* kAppName = L"Relay";
const wchar_t* kRunKey = L"Software\\Microsoft\\Windows\\CurrentVersion\\Run";
const wchar_t* kRunValue = L"Relay";

const wchar_t* kSettingsKey = L"Software\\Relay";

HINSTANCE g_inst;
HWND g_hwnd;
HANDLE g_refreshEvt, g_stopEvt, g_worker;
UINT g_taskbarCreatedMsg;
bool g_lightTaskbar;
bool g_wantWidget = true;      // user's choice: taskbar widget (default) or tray icons
bool g_useWidget = false;      // what is actually shown right now
bool g_hideLastKnown = false;  // hide (last known) / asleep devices from taskbar and tray
bool g_widgetBackground = false;  // draw a plate behind the taskbar text (transparent taskbar themes)
// Explorer restart handling: wait for the new taskbar to settle before drawing on it, and stop
// drawing on the taskbar for this session if Explorer keeps restarting.
ULONGLONG g_widgetNotBefore = 0;
std::vector<ULONGLONG> g_explorerRestarts;
bool g_safeMode = false;

// Polling cadence: the user's interval normally, faster while a device is asleep.
DWORD g_basePollMs = POLL_INTERVAL_MS;
std::atomic<DWORD> g_pollMs{ POLL_INTERVAL_MS };

// Wake detection: while a wireless mouse or keyboard sleeps, listen (raw input, no hook) for the
// first input from that same receiver and re-poll right away instead of waiting for the timer.
bool g_wakeMouse = false, g_wakeKeyboard = false;
ULONGLONG g_wakeCooldownUntil = 0;
std::set<std::pair<USHORT, USHORT>> g_sleepingIds;
std::map<HANDLE, std::pair<USHORT, USHORT>> g_rawIds;
int g_rawOther = 0;
ULONGLONG g_rawOtherWindow = 0;

// One poll result, produced entirely on the worker thread (nothing here blocks the UI thread).
struct PollBatch {
    std::vector<DeviceStatus> devices;
    std::vector<HidDeviceInfo> hid;
};

struct TrayEntry {
    UINT uid = 0;
    DeviceStatus st;
    int lastPct = -1;        // last known percentage, kept while the device sleeps
    ULONGLONG lastSeen = 0;
    long long lastBatteryUnix = 0;
    bool added = false;
    bool remembered = false;
    std::wstring alias;
    std::wstring iconSig;    // what the current icon shows, to avoid needless redraws
    HICON icon = nullptr;
};
std::map<std::wstring, TrayEntry> g_entries;
bool g_placeholder = false;
HICON g_placeholderIcon = nullptr;

// ---- helpers ----------------------------------------------------------------------------------

UINT StableId(const std::wstring& key) {
    UINT h = 2166136261u;
    for (wchar_t c : key) { h ^= c; h *= 16777619u; }
    return (h & 0x7FFFFFFF) | 0x100;
}

bool ReadLightTaskbar() {
    DWORD v = 0, sz = sizeof(v);
    if (RegGetValueW(HKEY_CURRENT_USER, L"Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize",
                     L"SystemUsesLightTheme", RRF_RT_REG_DWORD, nullptr, &v, &sz) == ERROR_SUCCESS)
        return v != 0;
    return false;
}

void ApplyMenuTheme(bool light) {
    using SetPreferredAppModeFn = int(WINAPI*)(int);
    using FlushMenuThemesFn = void(WINAPI*)();
    static HMODULE ux = LoadLibraryExW(L"uxtheme.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    static auto setMode = ux ? (SetPreferredAppModeFn)GetProcAddress(ux, MAKEINTRESOURCEA(135)) : nullptr;
    static auto flush = ux ? (FlushMenuThemesFn)GetProcAddress(ux, MAKEINTRESOURCEA(136)) : nullptr;
    if (setMode) setMode(light ? 3 : 2);
    if (flush) flush();
}

std::wstring ExePath() {
    wchar_t p[MAX_PATH];
    GetModuleFileNameW(nullptr, p, MAX_PATH);
    return p;
}

// Devices the user chose to hide (by key), stored as a REG_MULTI_SZ.
std::set<std::wstring> g_hidden;

std::set<std::wstring> g_forgotten;
bool g_showOffline, g_dimSleeping, g_trayGlyph;

void LoadKeys(const wchar_t* name, std::set<std::wstring>& keys) {
    keys.clear();
    DWORD size = 0;
    if (RegGetValueW(HKEY_CURRENT_USER, kSettingsKey, name, RRF_RT_REG_MULTI_SZ, nullptr, nullptr, &size) != ERROR_SUCCESS || !size)
        return;
    std::vector<wchar_t> buf(size / sizeof(wchar_t) + 1, 0);
    if (RegGetValueW(HKEY_CURRENT_USER, kSettingsKey, name, RRF_RT_REG_MULTI_SZ, nullptr, buf.data(), &size) != ERROR_SUCCESS)
        return;
    for (const wchar_t* p = buf.data(); *p; p += wcslen(p) + 1) keys.insert(p);
}

void LoadDisplayOptions() {
    LoadKeys(L"HiddenDevices", g_hidden);
    LoadKeys(L"Forgotten", g_forgotten);
    g_showOffline = widget::Setting(L"ShowDisconnected", 0) != 0;
    g_dimSleeping = widget::Setting(L"DimSleeping", 1) != 0;
    g_trayGlyph = widget::Setting(L"TrayGlyph", 0) != 0;
    mixerLocation = widget::Setting(L"WidgetMixer", 1);
    widget::ReloadStyle();
}

std::wstring ReadAlias(const std::wstring& key) {
    wchar_t buffer[96]{};
    DWORD size = sizeof(buffer);
    return RegGetValueW(HKEY_CURRENT_USER, L"Software\\Relay\\Names", key.c_str(),
        RRF_RT_REG_SZ, nullptr, buffer, &size) == ERROR_SUCCESS ? buffer : L"";
}

const std::wstring& DisplayName(const TrayEntry& e) {
    return e.alias.empty() ? e.st.name : e.alias;
}

void SaveHidden() {
    std::wstring multi;
    for (const auto& k : g_hidden) { multi += k; multi.push_back(L'\0'); }
    multi.push_back(L'\0');
    RegSetKeyValueW(HKEY_CURRENT_USER, kSettingsKey, L"HiddenDevices", REG_MULTI_SZ, multi.data(), (DWORD)(multi.size() * sizeof(wchar_t)));
}

bool IsHidden(const std::wstring& key) { return g_hidden.count(key) != 0; }

bool IsEntryHidden(const TrayEntry& e) {
    return g_forgotten.count(e.st.key) || IsHidden(e.st.key) || (g_hideLastKnown && (e.st.asleep || (e.st.percent < 0 && e.lastPct >= 0)));
}

// The last battery level seen per device survives a restart: a mouse that is asleep when Relay starts
// (the receiver answers but the mouse does not) is then shown dimmed with its last level, not blank.
const wchar_t* kLastKnownKey = L"Software\\Relay\\LastKnown";

int LoadLastKnown(const std::wstring& key) {
    DWORD v = 0, sz = sizeof(v);
    if (RegGetValueW(HKEY_CURRENT_USER, kLastKnownKey, key.c_str(), RRF_RT_REG_DWORD, nullptr, &v, &sz) != ERROR_SUCCESS) return -1;
    return v <= 100 ? (int)v : -1;
}

void SaveLastKnown(const std::wstring& key, int percent) {
    DWORD v = (DWORD)percent;
    RegSetKeyValueW(HKEY_CURRENT_USER, kLastKnownKey, key.c_str(), REG_DWORD, &v, sizeof(v));
}

bool LoadBoolSetting(const wchar_t* name, bool defaultVal) {
    DWORD v = defaultVal ? 1 : 0, sz = sizeof(v);
    RegGetValueW(HKEY_CURRENT_USER, kSettingsKey, name, RRF_RT_REG_DWORD, nullptr, &v, &sz);
    return v != 0;
}

void SaveBoolSetting(const wchar_t* name, bool on) {
    DWORD v = on ? 1 : 0;
    RegSetKeyValueW(HKEY_CURRENT_USER, kSettingsKey, name, REG_DWORD, &v, sizeof(v));
}

bool LoadWidgetMode() { return LoadBoolSetting(L"TaskbarWidget", true); }
void SaveWidgetMode(bool on) { SaveBoolSetting(L"TaskbarWidget", on); }
bool LoadHideLastKnown() { return LoadBoolSetting(L"HideLastKnownDevices", false); }
void SaveHideLastKnown(bool on) { SaveBoolSetting(L"HideLastKnownDevices", on); }
bool LoadWidgetBackground() { return LoadBoolSetting(L"WidgetBackground", false); }
DWORD LoadPollMs() {
    DWORD v = 60, sz = sizeof(v);
    RegGetValueW(HKEY_CURRENT_USER, kSettingsKey, L"PollSeconds", RRF_RT_REG_DWORD, nullptr, &v, &sz);
    return std::clamp<DWORD>(v, 15, 600) * 1000;
}
void SaveWidgetBackground(bool on) { SaveBoolSetting(L"WidgetBackground", on); }

bool AutostartEnabled() {
    wchar_t buf[MAX_PATH * 2];
    DWORD sz = sizeof(buf);
    if (RegGetValueW(HKEY_CURRENT_USER, kRunKey, kRunValue, RRF_RT_REG_SZ, nullptr, buf, &sz) != ERROR_SUCCESS) return false;
    return _wcsicmp(buf, (L"\"" + ExePath() + L"\"").c_str()) == 0;
}

void SetAutostart(bool on) {
    HKEY k;
    if (RegOpenKeyExW(HKEY_CURRENT_USER, kRunKey, 0, KEY_SET_VALUE, &k) != ERROR_SUCCESS) return;
    if (on) {
        std::wstring v = L"\"" + ExePath() + L"\"";
        RegSetValueExW(k, kRunValue, 0, REG_SZ, (const BYTE*)v.c_str(), (DWORD)((v.size() + 1) * sizeof(wchar_t)));
    } else {
        RegDeleteValueW(k, kRunValue);
    }
    RegCloseKey(k);
}

// ---- icon rendering ---------------------------------------------------------------------------
// Draws the percentage as large digits with a small level bar underneath. GDI text is rendered
// white-on-black into a scratch bitmap and its brightness is used as the alpha channel, which
// gives smooth edges on the transparent icon.

struct Rgb { BYTE r, g, b; };

HICON RenderIcon(const std::wstring& text, int barPct, Rgb textColor, Rgb barColor, bool dim, bool mixer = false) {
    HWND taskbar = FindWindowW(L"Shell_TrayWnd", nullptr);
    UINT dpi = taskbar ? GetDpiForWindow(taskbar) : 0;
    const int S = GetSystemMetricsForDpi(SM_CXSMICON, dpi ? dpi : GetDpiForSystem());
    const int barH = mixer ? 0 : std::max(2, S / 8);
    const int textH = S - barH - 1;

    HDC dc = CreateCompatibleDC(nullptr);
    BITMAPINFO bi{};
    bi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    bi.bmiHeader.biPlanes = 1;
    bi.bmiHeader.biBitCount = 32;
    bi.bmiHeader.biCompression = BI_RGB;

    // scratch bitmap for the glyphs
    const int W = S * 3, H = S * 2;
    bi.bmiHeader.biWidth = W;
    bi.bmiHeader.biHeight = -H;
    void* sbits = nullptr;
    HBITMAP scratch = CreateDIBSection(dc, &bi, DIB_RGB_COLORS, &sbits, nullptr, 0);
    HGDIOBJ oldBmp = SelectObject(dc, scratch);
    SetBkMode(dc, TRANSPARENT);
    SetTextColor(dc, RGB(255, 255, 255));
    auto* sp = static_cast<DWORD*>(sbits);

    int bx0 = 0, by0 = 0, bx1 = -1, by1 = -1;
    for (int fh = textH * 2; fh >= 6; fh--) {
        HFONT f = CreateFontW(-fh, 0, 0, 0, FW_BOLD, 0, 0, 0, DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS,
                              ANTIALIASED_QUALITY, DEFAULT_PITCH, (mixer || g_trayGlyph) ? L"Segoe MDL2 Assets" : L"Segoe UI");
        HGDIOBJ oldF = SelectObject(dc, f);
        SetTextCharacterExtra(dc, text.size() >= 3 ? -1 : 0);
        memset(sbits, 0, (size_t)W * H * 4);
        TextOutW(dc, 2, 0, text.c_str(), (int)text.size());
        GdiFlush();
        SelectObject(dc, oldF);
        DeleteObject(f);
        bx0 = W; by0 = H; bx1 = -1; by1 = -1;
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
                if (sp[y * W + x] & 0xFF) { bx0 = std::min(bx0, x); bx1 = std::max(bx1, x); by0 = std::min(by0, y); by1 = std::max(by1, y); }
        if (bx1 < 0) break;
        if (bx1 - bx0 + 1 <= S && by1 - by0 + 1 <= textH) break;
    }

    // final icon bitmap
    bi.bmiHeader.biWidth = S;
    bi.bmiHeader.biHeight = -S;
    void* ibits = nullptr;
    HBITMAP color = CreateDIBSection(dc, &bi, DIB_RGB_COLORS, &ibits, nullptr, 0);
    auto* ip = static_cast<DWORD*>(ibits);
    memset(ip, 0, (size_t)S * S * 4);
    const int alphaScale = dim ? 140 : 255;
    auto put = [&](int x, int y, Rgb c, int a) {
        if (x < 0 || y < 0 || x >= S || y >= S || a <= 0) return;
        a = a * alphaScale / 255;
        ip[y * S + x] = ((DWORD)a << 24) | ((DWORD)c.r << 16) | ((DWORD)c.g << 8) | c.b;  // straight alpha
    };
    if (bx1 >= 0) {
        int gw = bx1 - bx0 + 1, gh = by1 - by0 + 1;
        int ox = (S - gw) / 2, oy = (textH - gh) / 2;
        for (int y = 0; y < gh; y++)
            for (int x = 0; x < gw; x++)
                put(ox + x, oy + y, textColor, sp[(by0 + y) * W + (bx0 + x)] & 0xFF);
    }
    // level bar: faint track + filled part
    int fill = barPct < 0 ? 0 : std::max(barPct > 0 ? 1 : 0, (barPct * S + 50) / 100);
    for (int y = S - barH; y < S; y++)
        for (int x = 0; x < S; x++) {
            if (x < fill) put(x, y, barColor, 255);
            else put(x, y, g_lightTaskbar ? Rgb{ 0, 0, 0 } : Rgb{ 255, 255, 255 }, 70);
        }

    SelectObject(dc, oldBmp);
    DeleteObject(scratch);
    DeleteDC(dc);

    HBITMAP mask = CreateBitmap(S, S, 1, 1, nullptr);
    {
        HDC mdc = CreateCompatibleDC(nullptr);
        HGDIOBJ o = SelectObject(mdc, mask);
        PatBlt(mdc, 0, 0, S, S, BLACKNESS);
        SelectObject(mdc, o);
        DeleteDC(mdc);
    }
    ICONINFO ii{ TRUE, 0, 0, mask, color };
    HICON icon = CreateIconIndirect(&ii);
    DeleteObject(mask);
    DeleteObject(color);
    return icon;
}

Rgb Foreground() { return g_lightTaskbar ? Rgb{ 0, 0, 0 } : Rgb{ 255, 255, 255 }; }

wchar_t KindGlyph(DeviceKind kind, bool bluetooth);

HICON IconFor(int pct, bool charging, bool dim, const DeviceStatus& status) {
    Rgb fg = Foreground();
    Rgb bar = charging        ? Rgb{ 0, 170, 255 }
            : pct <= LOW_BATTERY ? Rgb{ 232, 32, 48 }
            : pct <= 30       ? Rgb{ 255, 150, 0 }
                              : Rgb{ 30, 190, 90 };
    Rgb text = (!charging && pct >= 0 && pct <= LOW_BATTERY) ? Rgb{ 240, 50, 60 } : fg;
    std::wstring t = pct < 0 ? L"?" : std::to_wstring(pct);
    if (g_trayGlyph) t.assign(1, KindGlyph(status.kind, status.via == L"Bluetooth"));
    return RenderIcon(t, pct, text, bar, dim);
}

// ---- tray management --------------------------------------------------------------------------

void CopyTip(wchar_t* dst, size_t cap, const std::wstring& s) {
    wcsncpy(dst, s.c_str(), cap - 1);
    dst[cap - 1] = 0;
}

std::wstring StatusText(const TrayEntry& e) {
    const auto& s = e.st;
    if (!s.connected) return L"off / not connected";
    std::wstring t;
    if (!s.levelText.empty() && s.percent >= 0) t = s.levelText;
    else if (s.percent >= 0) t = std::to_wstring(s.percent) + L"%";
    else if (e.lastPct >= 0) t = std::to_wstring(e.lastPct) + L"% (last known)";
    else t = L"unknown";
    if (!s.detail.empty() && s.percent >= 0) t += L" (" + s.detail + L")";
    if (s.charging) t += L", charging";
    if (s.asleep) t += L", asleep";
    return t;
}
std::wstring JsonQuote(const std::wstring& value) {
    std::wstring out = L"\"";
    for (wchar_t ch : value) {
        switch (ch) {
            case L'"': out += L"\\\""; break;
            case L'\\': out += L"\\\\"; break;
            case L'\b': out += L"\\b"; break;
            case L'\f': out += L"\\f"; break;
            case L'\n': out += L"\\n"; break;
            case L'\r': out += L"\\r"; break;
            case L'\t': out += L"\\t"; break;
            default:
                if (ch < 0x20) {
                    wchar_t escaped[8]{};
                    swprintf(escaped, ARRAYSIZE(escaped), L"\\u%04X", (unsigned int)ch);
                    out += escaped;
                } else out.push_back(ch);
        }
    }
    out.push_back(L'"');
    return out;
}

std::string Utf8(const std::wstring& value) {
    if (value.empty()) return {};
    int size = WideCharToMultiByte(CP_UTF8, 0, value.data(), (int)value.size(), nullptr, 0, nullptr, nullptr);
    if (size <= 0) return {};
    std::string result((size_t)size, 0);
    WideCharToMultiByte(CP_UTF8, 0, value.data(), (int)value.size(), result.data(), size, nullptr, nullptr);
    return result;
}

const wchar_t* KindName(DeviceKind kind) {
    switch (kind) {
        case DeviceKind::Mouse: return L"Mouse";
        case DeviceKind::Headset: return L"Headset";
        case DeviceKind::Keyboard: return L"Keyboard";
        case DeviceKind::Gamepad: return L"Gamepad";
        case DeviceKind::Phone: return L"Phone";
        default: return L"Other";
    }
}

void WriteSnapshot(const std::vector<HidDeviceInfo>& hidDevices) {
    wchar_t local[MAX_PATH]{};
    if (FAILED(SHGetFolderPathW(nullptr, CSIDL_LOCAL_APPDATA, nullptr, SHGFP_TYPE_CURRENT, local))) return;
    std::wstring folder = std::wstring(local) + L"\\Relay";
    CreateDirectoryW(folder.c_str(), nullptr);

    std::wstring json = L"{\"updated\":";
    SYSTEMTIME now{};
    GetSystemTime(&now);
    wchar_t stamp[64]{};
    swprintf(stamp, ARRAYSIZE(stamp), L"%04u-%02u-%02uT%02u:%02u:%02uZ", now.wYear, now.wMonth, now.wDay, now.wHour, now.wMinute, now.wSecond);
    json += JsonQuote(stamp);
    json += L",\"taskbarMode\":";
    json += JsonQuote(g_safeMode ? L"safe" : g_useWidget ? L"widget" : L"tray");
    json += L",\"devices\":[";
    bool first = true;
    for (const auto& pair : g_entries) {
        const auto& e = pair.second;
        if (!first) json += L",";
        first = false;
        json += L"{\"key\":" + JsonQuote(e.st.key)
            + L",\"remembered\":" + std::wstring(e.remembered ? L"true" : L"false")
            + L",\"name\":" + JsonQuote(e.st.name)
            + L",\"via\":" + JsonQuote(e.st.via)
            + L",\"kind\":" + JsonQuote(KindName(e.st.kind))
            + L",\"percent\":" + std::to_wstring(e.st.percent)
            + L",\"lastKnownPercent\":" + std::to_wstring(e.lastPct)
            + L",\"lastBatteryUnix\":" + std::to_wstring(e.lastBatteryUnix)
            + L",\"detail\":" + JsonQuote(e.st.detail)
            + L",\"levelText\":" + JsonQuote(e.st.levelText)
            + L",\"charging\":" + std::wstring(e.st.charging ? L"true" : L"false")
            + L",\"asleep\":" + std::wstring(e.st.asleep ? L"true" : L"false")
            + L",\"connected\":" + std::wstring(e.st.connected ? L"true" : L"false")
            + L",\"millivolts\":" + std::to_wstring(e.st.millivolts)
            + L",\"vid\":" + std::to_wstring(e.st.vid)
            + L",\"pid\":" + std::to_wstring(e.st.pid)
            + L",\"source\":" + JsonQuote(e.st.source) + L"}";
    }
    json += L"],\"diagnostics\":[";
    first = true;
    for (const auto& n : LastPollNotes()) {
        if (!first) json += L",";
        first = false;
        json += L"{\"vid\":" + std::to_wstring(n.vid) + L",\"pid\":" + std::to_wstring(n.pid)
            + L",\"device\":" + JsonQuote(n.device) + L",\"message\":" + JsonQuote(n.message) + L"}";
    }
    json += L"],\"hidDevices\":[";
    first = true;
    for (const auto& d : hidDevices) {
        if (!first) json += L",";
        first = false;
        json += L"{\"key\":" + JsonQuote(d.key)
            + L",\"name\":" + JsonQuote(d.productName)
            + L",\"manufacturer\":" + JsonQuote(d.manufacturerName)
            + L",\"vid\":" + std::to_wstring(d.vid)
            + L",\"pid\":" + std::to_wstring(d.pid)
            + L",\"interface\":" + std::to_wstring(d.iface)
            + L",\"usagePage\":" + std::to_wstring(d.usagePage)
            + L",\"usage\":" + std::to_wstring(d.usage)
            + L",\"inputLength\":" + std::to_wstring(d.inputLength)
            + L",\"outputLength\":" + std::to_wstring(d.outputLength)
            + L",\"featureLength\":" + std::to_wstring(d.featureLength)
            + L",\"bluetooth\":" + std::wstring(d.bluetooth ? L"true" : L"false") + L"}";
    }
    json += L"]}";
    std::string bytes = Utf8(json);
    std::wstring target = folder + L"\\devices.json";
    std::wstring temp = target + L".tmp";
    HANDLE file = CreateFileW(temp.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return;
    DWORD written = 0;
    bool ok = bytes.size() <= 0xFFFFFFFFu && WriteFile(file, bytes.data(), (DWORD)bytes.size(), &written, nullptr) && written == bytes.size();
    CloseHandle(file);
    // No FlushFileBuffers / write-through: a cache file does not need to wait for the disk.
    if (ok) MoveFileExW(temp.c_str(), target.c_str(), MOVEFILE_REPLACE_EXISTING);
    else DeleteFileW(temp.c_str());
}

bool LaunchManager(const wchar_t* args = nullptr, bool quiet = false) {
    std::wstring exe = ExePath();
    size_t slash = exe.find_last_of(L"\\/");
    std::wstring directory = slash == std::wstring::npos ? L"." : exe.substr(0, slash);
    std::wstring manager = directory + L"\\Relay.exe";
    if (GetFileAttributesW(manager.c_str()) == INVALID_FILE_ATTRIBUTES) {
        if (!quiet)
            MessageBoxW(g_hwnd, L"Relay was not found. Rebuild or reinstall the app so Relay.exe is next to Relay.Tray.exe.",
                        L"Relay", MB_OK | MB_ICONINFORMATION);
        return false;
    }
    AllowSetForegroundWindow(ASFW_ANY);
    HINSTANCE result = ShellExecuteW(nullptr, L"open", manager.c_str(), args, directory.c_str(), SW_SHOWNORMAL);
    return (INT_PTR)result > 32;
}

// Wakes the running manager through one of its named events (no waiting, no window messages).
bool SignalManager(const wchar_t* eventName) {
    HANDLE e = OpenEventW(EVENT_MODIFY_STATE, FALSE, eventName);
    if (!e) return false;
    AllowSetForegroundWindow(ASFW_ANY);  // the user just clicked us: let the manager bring its panel to the front
    BOOL ok = SetEvent(e);
    CloseHandle(e);
    return ok != FALSE;
}

void OpenManager() {
    if (!SignalManager(kManagerShowEvent)) LaunchManager();
}

void ManagerAction(const wchar_t* eventName, const wchar_t* arg) {
    if (!SignalManager(eventName)) LaunchManager(arg);
}

void TrayCall(DWORD msg, UINT uid, HICON icon, const std::wstring& tip) {
    NOTIFYICONDATAW nid{ sizeof(nid) };
    nid.hWnd = g_hwnd;
    nid.uID = uid;
    nid.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP;
    nid.uCallbackMessage = WM_TRAY;
    nid.hIcon = icon;
    CopyTip(nid.szTip, ARRAYSIZE(nid.szTip), tip);
    Shell_NotifyIconW(msg, &nid);
    if (msg == NIM_ADD) {
        nid.uVersion = NOTIFYICON_VERSION_4;
        Shell_NotifyIconW(NIM_SETVERSION, &nid);
    }
}

void TrayDelete(UINT uid) {
    NOTIFYICONDATAW nid{ sizeof(nid) };
    nid.hWnd = g_hwnd;
    nid.uID = uid;
    Shell_NotifyIconW(NIM_DELETE, &nid);
}

void UpdateMixerTray(bool refresh = false) {
    bool want = mixerLocation == 2 || (mixerLocation == 1 && !g_useWidget);
    if (!want && mixerAdded) { TrayDelete(MIXER_ID); mixerAdded = false; }
    if (!want || (mixerAdded && !refresh)) return;
    auto icon = RenderIcon(L"\xE9E9", -1, Foreground(), Foreground(), false, true);
    if (!icon) return;
    TrayCall(mixerAdded ? NIM_MODIFY : NIM_ADD, MIXER_ID, icon, L"Relay · App volumes");
    DestroyIcon(icon);
    mixerAdded = true;
}

void UpdatePlaceholder() {
    // Empty battery state belongs to the taskbar widget, never a notification-area icon.
    if (g_placeholder) { TrayDelete(PLACEHOLDER_ID); g_placeholder = false; }
}

void ApplyEntry(TrayEntry& e) {
    const auto& s = e.st;
    bool visible = (s.connected || g_showOffline) && !g_useWidget && !IsEntryHidden(e);
    if (!visible) {
        if (e.added) { TrayDelete(e.uid); e.added = false; }
        return;
    }
    int shown = s.percent >= 0 ? s.percent : e.lastPct;
    bool dim = !s.connected || (g_dimSleeping && (s.asleep || s.percent < 0));
    std::wstring sig = std::to_wstring(shown) + (s.charging ? L"c" : L"") + (dim ? L"d" : L"") + (g_lightTaskbar ? L"l" : L"k");
    if (sig != e.iconSig || !e.icon) {
        if (e.icon) DestroyIcon(e.icon);
        e.icon = IconFor(shown, s.charging, dim, s);
        e.iconSig = sig;
    }
    std::wstring tip = DisplayName(e) + L"\n" + StatusText(e);

    // The manager owns alert thresholds and discharge state in both display modes.
    TrayCall(e.added ? NIM_MODIFY : NIM_ADD, e.uid, e.icon, tip);
    e.added = true;
}

int KindOrder(DeviceKind k) {  // headset first, then mouse, ... (matches the left-to-right layout)
    switch (k) {
        case DeviceKind::Headset:  return 0;
        case DeviceKind::Mouse:    return 1;
        case DeviceKind::Keyboard: return 2;
        case DeviceKind::Gamepad:  return 3;
        case DeviceKind::Phone:    return 4;
        default:                   return 5;
    }
}

void UpdateWidget() {
    if (!g_useWidget) return;
    std::vector<const TrayEntry*> list;
    for (auto& [k, e] : g_entries)
        if ((e.st.connected || g_showOffline) && !IsEntryHidden(e)) list.push_back(&e);
    std::sort(list.begin(), list.end(), [](const TrayEntry* a, const TrayEntry* b) {
        int ka = KindOrder(a->st.kind), kb = KindOrder(b->st.kind);
        return ka != kb ? ka < kb : a->st.name < b->st.name;
    });
    std::vector<WidgetItem> items;
    std::wstring tip;
    for (auto* e : list) {
        WidgetItem it;
        it.key = e->st.key;
        it.kind = e->st.kind;
        it.percent = e->st.percent >= 0 ? e->st.percent : e->lastPct;
        if (e->st.percent >= 0) it.text = e->st.levelText;
        else if (e->lastPct >= 0 && e->st.source.find(L"Estimated") == 0) it.text = L"~" + std::to_wstring(e->lastPct) + L"%";
        it.charging = e->st.charging;
        it.dim = !e->st.connected || (g_dimSleeping && (e->st.asleep || e->st.percent < 0));
        it.vid = e->st.vid;
        it.via = e->st.via;
        it.offline = !e->st.connected;
        it.low = !it.charging && it.percent >= 0 && it.percent <= LOW_BATTERY;
        it.bluetooth = e->st.via == L"Bluetooth";
        items.push_back(it);
        if (!tip.empty()) tip += L"\n";
        tip += DisplayName(*e) + L": " + StatusText(*e);
    }
    if (tip.empty()) tip = L"Relay: no devices with battery info found";
    widget::SetItems(items, tip);
}

std::vector<HidDeviceInfo> g_lastHid;
void UpdateSleepWatch();

void OnResults(std::vector<DeviceStatus>& results) {
    std::map<std::wstring, bool> seen;
    for (auto& s : results) {
        auto& e = g_entries[s.key];
        if (!e.uid) {
            e.uid = StableId(s.key);
            e.alias = ReadAlias(s.key);
            e.lastPct = LoadLastKnown(s.key);
        }
        e.st = s;
        e.remembered = false;
        if (!s.connected || s.asleep || s.percent > 100) {
            e.st.percent = -1;
            e.st.levelText.clear();
            e.st.charging = false;
        }
        if (e.st.percent >= 0 && !g_forgotten.count(s.key)) {
            e.lastBatteryUnix = (long long)std::time(nullptr);
            if (s.percent != e.lastPct) SaveLastKnown(s.key, s.percent);
            e.lastPct = s.percent;
        }
        e.lastSeen = GetTickCount64();
        seen[s.key] = true;
        ApplyEntry(e);
    }
    for (auto it = g_entries.begin(); it != g_entries.end();) {
        auto& e = it->second;
        // Some receivers drop sleeping devices from the link; keep showing the last value for a while.
        bool inGrace = !seen.count(it->first) && e.st.graceSec > 0 && e.st.connected &&
                       GetTickCount64() - e.lastSeen < (ULONGLONG)e.st.graceSec * 1000;
        if (inGrace) {
            e.st.percent = -1;
            e.st.asleep = true;
            e.st.levelText.clear();
            e.st.charging = false;
            e.st.millivolts = 0;
            ApplyEntry(e);
        }
        if (!seen.count(it->first) && !inGrace && !g_forgotten.count(it->first) &&
            GetTickCount64() - e.lastSeen < 24ULL * 3600000) {
            if (!e.remembered) {
                e.remembered = true;
                e.st.connected = e.st.asleep = e.st.charging = false;
                e.st.percent = -1;
                e.st.levelText.clear();
                e.st.detail.clear();
                e.st.millivolts = 0;
                ApplyEntry(e);
            }
            ++it;
        } else if (!seen.count(it->first) && !inGrace) {
            if (it->second.added) TrayDelete(it->second.uid);
            if (it->second.icon) DestroyIcon(it->second.icon);
            it = g_entries.erase(it);
        } else {
            ++it;
        }
    }
    UpdatePlaceholder();
    UpdateWidget();
    UpdateSleepWatch();
    WriteSnapshot(g_lastHid);
}

// Makes the actual display match the chosen mode; falls back to tray icons if the taskbar
// widget cannot be created (e.g. Explorer not ready yet). Called once a second.
void Reconcile() {
    bool want = g_wantWidget && !g_safeMode;
    ULONGLONG now = GetTickCount64();
    bool alive = want && widget::Alive();
    if (want && !alive && now >= g_widgetNotBefore) alive = widget::Create(g_inst, g_hwnd, WM_WIDGET_CLICK, g_lightTaskbar);
    if (!want) widget::Destroy();
    // Right after Explorer restarts we wait a few seconds before drawing on the new taskbar; keep
    // the widget mode meanwhile instead of flashing tray icons in and out.
    bool pending = want && !alive && now < g_widgetNotBefore;
    bool use = alive || pending;
    bool changed = use != g_useWidget;
    g_useWidget = use;
    UpdateMixerTray();
    if (changed) {
        for (auto& [k, e] : g_entries) ApplyEntry(e);
        UpdatePlaceholder();
        UpdateWidget();
    } else if (g_useWidget) {
        widget::Reposition();
    }
}

void SetMode(bool useWidget) {
    g_wantWidget = useWidget;
    if (useWidget) { g_safeMode = false; g_widgetNotBefore = 0; }
    SaveWidgetMode(useWidget);
    Reconcile();
}

void SetWidgetBackground(bool on) {
    g_widgetBackground = on;
    SaveWidgetBackground(on);
    widget::SetBackground(on);
}

void SetHideLastKnown(bool on) {
    g_hideLastKnown = on;
    SaveHideLastKnown(on);
    for (auto& [k, e] : g_entries) ApplyEntry(e);
    UpdatePlaceholder();
    UpdateWidget();
}

void ReAddAll() {
    g_placeholder = false;
    for (auto& [k, e] : g_entries) { e.added = false; ApplyEntry(e); }
    UpdatePlaceholder();
}

void RedrawAll() {
    if (g_placeholderIcon) {
        DestroyIcon(g_placeholderIcon);
        g_placeholderIcon = nullptr;
        if (g_placeholder) { TrayDelete(PLACEHOLDER_ID); g_placeholder = false; }
    }
    for (auto& [k, e] : g_entries) { e.iconSig.clear(); ApplyEntry(e); }
    UpdatePlaceholder();
}

// ---- menu -------------------------------------------------------------------------------------
// A Windows 11-style context menu: dark/light like the system, Segoe Fluent icons next to the
// items, submenus for display options. Icons are 32-bit premultiplied bitmaps drawn from the icon font.

std::vector<HBITMAP> g_menuBitmaps;
void ShowMenu();
void RefreshSoon(UINT ms);

HBITMAP MenuGlyph(wchar_t glyph) {
    UINT dpi = GetDpiForSystem();
    const int S = MulDiv(16, (int)dpi, 96);
    HDC dc = CreateCompatibleDC(nullptr);
    BITMAPINFO bi{};
    bi.bmiHeader = { sizeof(BITMAPINFOHEADER), S, -S, 1, 32, BI_RGB };
    void* bits = nullptr;
    HBITMAP bmp = CreateDIBSection(dc, &bi, DIB_RGB_COLORS, &bits, nullptr, 0);
    if (!bmp || !bits) { DeleteDC(dc); return nullptr; }
    HGDIOBJ ob = SelectObject(dc, bmp);
    memset(bits, 0, (size_t)S * S * 4);
    HFONT f = CreateFontW(-MulDiv(14, (int)dpi, 96), 0, 0, 0, FW_NORMAL, 0, 0, 0, DEFAULT_CHARSET, OUT_DEFAULT_PRECIS,
                          CLIP_DEFAULT_PRECIS, ANTIALIASED_QUALITY, DEFAULT_PITCH, L"Segoe Fluent Icons");
    wchar_t face[LF_FACESIZE]{};
    HGDIOBJ of = SelectObject(dc, f);
    GetTextFaceW(dc, LF_FACESIZE, face);
    if (_wcsicmp(face, L"Segoe Fluent Icons") != 0) {
        SelectObject(dc, of);
        DeleteObject(f);
        f = CreateFontW(-MulDiv(14, (int)dpi, 96), 0, 0, 0, FW_NORMAL, 0, 0, 0, DEFAULT_CHARSET, OUT_DEFAULT_PRECIS,
                        CLIP_DEFAULT_PRECIS, ANTIALIASED_QUALITY, DEFAULT_PITCH, L"Segoe MDL2 Assets");
        of = SelectObject(dc, f);
    }
    SetBkMode(dc, TRANSPARENT);
    SetTextColor(dc, RGB(255, 255, 255));
    RECT r{ 0, 0, S, S };
    DrawTextW(dc, &glyph, 1, &r, DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX);
    GdiFlush();
    // Coverage -> premultiplied colour in the menu's text colour.
    BYTE c = g_lightTaskbar ? 0x1A : 0xF2;
    auto* p = static_cast<DWORD*>(bits);
    for (int i = 0; i < S * S; i++) {
        BYTE a = (BYTE)(p[i] & 0xFF);
        BYTE v = (BYTE)(c * a / 255);
        p[i] = ((DWORD)a << 24) | ((DWORD)v << 16) | ((DWORD)v << 8) | v;
    }
    SelectObject(dc, of);
    DeleteObject(f);
    SelectObject(dc, ob);
    DeleteDC(dc);
    g_menuBitmaps.push_back(bmp);
    return bmp;
}

void MenuStyle(HMENU m) {
    MENUINFO mi{ sizeof(mi) };
    mi.fMask = MIM_STYLE;
    mi.dwStyle = MNS_CHECKORBMP;
    SetMenuInfo(m, &mi);
}

void AddItem(HMENU m, UINT flags, UINT_PTR id, const std::wstring& text, wchar_t glyph = 0) {
    AppendMenuW(m, flags, id, text.c_str());
    if (!glyph) return;
    MENUITEMINFOW mii{ sizeof(mii) };
    mii.fMask = MIIM_BITMAP;
    mii.hbmpItem = MenuGlyph(glyph);
    SetMenuItemInfoW(m, GetMenuItemCount(m) - 1, TRUE, &mii);
}

wchar_t KindGlyph(DeviceKind k, bool bluetooth) {
    switch (k) {
        case DeviceKind::Headset:  return 0xE7F6;
        case DeviceKind::Mouse:    return 0xE962;
        case DeviceKind::Keyboard: return 0xE765;
        case DeviceKind::Gamepad:  return 0xE7FC;
        case DeviceKind::Phone:    return 0xE8EA;
        default:                   return bluetooth ? 0xE702 : 0xE772;
    }
}

static ULONGLONG g_ignoreTraySelectUntil = 0;

void OpenQuickPanel(bool show = false) {
    if (SignalManager(show ? kManagerFlyoutShowEvent : kManagerFlyoutEvent)) return;
    if (!LaunchManager(L"--flyout", true)) ShowMenu();
}

void ShowMenu() {
    ApplyMenuTheme(g_lightTaskbar);
    HMENU m = CreatePopupMenu();
    HMENU display = CreatePopupMenu();
    MenuStyle(m);
    MenuStyle(display);

    AddItem(m, MF_STRING, ID_OPEN_MANAGER, L"Open Relay", 0xE80F);
    AddItem(m, MF_STRING, ID_QUICK_PANEL, L"Quick panel", 0xE8A9);
    AddItem(m, MF_STRING, ID_MIXER, L"Volume mixer", 0xE767);
    AppendMenuW(m, MF_SEPARATOR, 0, nullptr);

    std::vector<std::wstring> keys;  // menu id ID_DEVICE_FIRST + i -> device key
    if (g_entries.empty()) AddItem(m, MF_STRING | MF_GRAYED, 0, L"No wireless devices found", 0xE772);
    for (auto& [k, e] : g_entries) {
        if (g_forgotten.count(k) || (e.remembered && !g_showOffline)) continue;
        std::wstring line = DisplayName(e) + L"\t" + StatusText(e);
        if (IsHidden(k)) line = DisplayName(e) + L" (hidden)\t" + StatusText(e);
        AddItem(m, MF_STRING, ID_DEVICE_FIRST + (UINT)keys.size(), line, KindGlyph(e.st.kind, e.st.via == L"Bluetooth"));
        keys.push_back(k);
    }
    AppendMenuW(m, MF_SEPARATOR, 0, nullptr);

    AddItem(display, MF_STRING, ID_MODE_WIDGET,
            g_safeMode ? L"Battery on the taskbar (paused after Explorer restarts)" : L"Battery on the taskbar");
    AddItem(display, MF_STRING, ID_MODE_TRAY, L"Tray icons");
    CheckMenuRadioItem(display, ID_MODE_WIDGET, ID_MODE_TRAY, g_wantWidget ? ID_MODE_WIDGET : ID_MODE_TRAY, MF_BYCOMMAND);
    AppendMenuW(display, MF_SEPARATOR, 0, nullptr);
    AddItem(display, MF_STRING | (g_widgetBackground ? MF_CHECKED : 0) | (g_wantWidget ? 0 : MF_GRAYED), ID_WIDGET_BACKGROUND,
            L"Background behind the text");
    AddItem(display, MF_STRING | (g_hideLastKnown ? MF_CHECKED : 0), ID_HIDE_LAST_KNOWN, L"Hide sleeping devices");
    AddItem(m, MF_POPUP, (UINT_PTR)display, L"Taskbar display", 0xE7F4);
    AppendMenuW(m, MF_SEPARATOR, 0, nullptr);

    AddItem(m, MF_STRING, ID_CLEAN_TEMP, L"Clean temporary files", 0xE74D);
    AddItem(m, MF_STRING, ID_CLEAN_MEMORY, L"Free up memory", 0xE9D9);
    AddItem(m, MF_STRING, ID_REFRESH, L"Refresh devices", 0xE72C);
    AppendMenuW(m, MF_SEPARATOR, 0, nullptr);
    AddItem(m, MF_STRING | (AutostartEnabled() ? MF_CHECKED : 0), ID_AUTOSTART, L"Start with Windows");
    AddItem(m, MF_STRING, ID_EXIT, L"Exit battery monitor", 0xE7E8);

    POINT pt;
    GetCursorPos(&pt);
    SetForegroundWindow(g_hwnd);
    UINT cmd = TrackPopupMenu(m, TPM_RETURNCMD | TPM_NONOTIFY | TPM_RIGHTBUTTON | TPM_BOTTOMALIGN, pt.x, pt.y, 0, g_hwnd, nullptr);
    PostMessageW(g_hwnd, WM_NULL, 0, 0);
    DestroyMenu(m);  // also destroys the submenu
    for (HBITMAP b : g_menuBitmaps) DeleteObject(b);
    g_menuBitmaps.clear();
    switch (cmd) {
        case ID_OPEN_MANAGER: OpenManager(); break;
        case ID_QUICK_PANEL: OpenQuickPanel(); break;
        case ID_MIXER: ManagerAction(L"Local\\RelayManagerMixer", L"--mixer"); break;
        case ID_CLEAN_TEMP: ManagerAction(kManagerCleanTempEvent, L"--clean-temp"); break;
        case ID_CLEAN_MEMORY: ManagerAction(kManagerCleanMemoryEvent, L"--clean-memory"); break;
        case ID_REFRESH: SetEvent(g_refreshEvt); break;
        case ID_AUTOSTART: SetAutostart(!AutostartEnabled()); break;
        case ID_HIDE_LAST_KNOWN: SetHideLastKnown(!g_hideLastKnown); break;
        case ID_WIDGET_BACKGROUND: SetWidgetBackground(!g_widgetBackground); break;
        case ID_MODE_WIDGET: SetMode(true); break;
        case ID_MODE_TRAY: SetMode(false); break;
        case ID_EXIT: DestroyWindow(g_hwnd); break;
        default:
            if (cmd >= ID_DEVICE_FIRST && cmd < ID_DEVICE_FIRST + keys.size()) {
                const std::wstring& key = keys[cmd - ID_DEVICE_FIRST];
                if (!g_hidden.erase(key)) g_hidden.insert(key);
                SaveHidden();
                auto it = g_entries.find(key);
                if (it != g_entries.end()) ApplyEntry(it->second);
                UpdatePlaceholder();
                UpdateWidget();
            }
    }
}

// ---- sleeping devices: faster polling + wake detection -----------------------------------------

bool EntrySleeping(const TrayEntry& e) {
    return e.st.connected && (e.st.asleep || e.st.percent < 0) && e.lastPct >= 0;
}

std::pair<USHORT, USHORT> RawDeviceIds(HANDLE device) {
    auto it = g_rawIds.find(device);
    if (it != g_rawIds.end()) return it->second;
    std::pair<USHORT, USHORT> ids{ 0, 0 };
    wchar_t name[512]{};
    UINT len = ARRAYSIZE(name);
    if (GetRawInputDeviceInfoW(device, RIDI_DEVICENAME, name, &len) > 0) {
        std::wstring n = name;
        for (auto& ch : n) ch = towupper(ch);
        size_t v = n.find(L"VID_"), p = n.find(L"PID_");
        if (v != std::wstring::npos && p != std::wstring::npos) {
            ids.first = (USHORT)wcstoul(n.c_str() + v + 4, nullptr, 16);
            ids.second = (USHORT)wcstoul(n.c_str() + p + 4, nullptr, 16);
        }
    }
    if (g_rawIds.size() > 64) g_rawIds.clear();
    g_rawIds[device] = ids;
    return ids;
}

void SetRawUsage(USHORT usage, bool on, bool& state) {
    if (on == state) return;
    RAWINPUTDEVICE r{};
    r.usUsagePage = 0x01;
    r.usUsage = usage;
    r.dwFlags = on ? RIDEV_INPUTSINK : RIDEV_REMOVE;
    r.hwndTarget = on ? g_hwnd : nullptr;
    if (RegisterRawInputDevices(&r, 1, sizeof(r))) state = on;
    else if (!on) state = false;
}

void DisarmWake(DWORD cooldownMs) {
    SetRawUsage(0x02, false, g_wakeMouse);
    SetRawUsage(0x06, false, g_wakeKeyboard);
    g_wakeCooldownUntil = GetTickCount64() + cooldownMs;
}

void UpdateSleepWatch() {
    bool sleeping = false, mouse = false, keyboard = false;
    g_sleepingIds.clear();
    for (auto& [k, e] : g_entries) {
        if (!EntrySleeping(e)) continue;
        sleeping = true;
        if (!e.st.vid) continue;
        if (e.st.kind == DeviceKind::Mouse) mouse = true;
        else if (e.st.kind == DeviceKind::Keyboard) keyboard = true;
        else continue;
        g_sleepingIds.insert({ e.st.vid, e.st.pid });
    }
    g_pollMs = sleeping ? std::min(SLEEP_POLL_INTERVAL_MS, g_basePollMs) : g_basePollMs;
    bool allowed = GetTickCount64() >= g_wakeCooldownUntil;
    SetRawUsage(0x02, mouse && allowed, g_wakeMouse);
    SetRawUsage(0x06, keyboard && allowed, g_wakeKeyboard);
}

void OnRawInput(LPARAM lp) {
    if (!g_wakeMouse && !g_wakeKeyboard) return;
    RAWINPUTHEADER hdr{};
    UINT size = sizeof(hdr);
    if (GetRawInputData((HRAWINPUT)lp, RID_HEADER, &hdr, &size, sizeof(RAWINPUTHEADER)) != sizeof(hdr) || !hdr.hDevice) return;
    if (g_sleepingIds.count(RawDeviceIds(hdr.hDevice))) {
        // The sleeping device is in use again: give its receiver a moment to re-link, then poll.
        DisarmWake(15000);
        RefreshSoon(1200);
        return;
    }
    // Lots of input from some other device (another mouse in use): stop listening for a minute.
    ULONGLONG now = GetTickCount64();
    if (now - g_rawOtherWindow > 2000) { g_rawOtherWindow = now; g_rawOther = 0; }
    if (++g_rawOther > 300) DisarmWake(60000);
}

void ReloadSettings() {
    g_basePollMs = LoadPollMs();
    g_wantWidget = LoadWidgetMode();
    g_hideLastKnown = LoadHideLastKnown();
    g_widgetBackground = LoadWidgetBackground();
    g_safeMode = false;  // an explicit choice in the manager overrides the session fallback
    LoadDisplayOptions();
    for (auto& [key, entry] : g_entries) {
        entry.alias = ReadAlias(key);
        entry.iconSig.clear();
        if (g_forgotten.count(key)) {
            entry.lastPct = -1;
            entry.lastBatteryUnix = 0;
        }
    }
    widget::SetBackground(g_widgetBackground);
    Reconcile();
    for (auto& [k, e] : g_entries) ApplyEntry(e);
    UpdatePlaceholder();
    UpdateWidget();
    UpdateSleepWatch();
}

void OnExplorerRestarted() {
    mixerAdded = false;
    widget::Destroy();
    ULONGLONG now = GetTickCount64();
    g_widgetNotBefore = now + 4000;
    g_explorerRestarts.push_back(now);
    g_explorerRestarts.erase(std::remove_if(g_explorerRestarts.begin(), g_explorerRestarts.end(),
                                            [now](ULONGLONG t) { return now - t > 5 * 60 * 1000; }),
                             g_explorerRestarts.end());
    // Three restarts in five minutes: something on this PC keeps taking Explorer down. Stay off the
    // taskbar for the rest of this session so Relay can never be part of a crash loop.
    if (g_wantWidget && g_explorerRestarts.size() >= 3) g_safeMode = true;
    g_useWidget = false;
    ReAddAll();
    Reconcile();
}

// ---- worker thread ----------------------------------------------------------------------------

DWORD WINAPI Worker(LPVOID) {
    for (;;) {
        auto* v = new PollBatch();
        v->devices = PollAllDevices();
        v->hid = EnumerateHidDevices();  // product strings are cached per interface path
        if (!PostMessageW(g_hwnd, WM_RESULTS, 0, (LPARAM)v)) delete v;
        // Wait for the next poll in short slices so a changed interval (a device fell asleep, or the
        // user picked another interval) takes effect without waiting out the old one.
        HANDLE hs[2] = { g_stopEvt, g_refreshEvt };
        ULONGLONG started = GetTickCount64();
        for (;;) {
            ULONGLONG elapsed = GetTickCount64() - started;
            DWORD interval = g_pollMs.load();
            if (elapsed >= interval) break;
            DWORD slice = (DWORD)std::min<ULONGLONG>(interval - elapsed, 5000);
            DWORD r = WaitForMultipleObjects(2, hs, FALSE, slice);
            if (r == WAIT_OBJECT_0) return 0;
            if (r == WAIT_OBJECT_0 + 1) break;
        }
    }
}

void RefreshSoon(UINT ms) { SetTimer(g_hwnd, TIMER_DEBOUNCE, ms, nullptr); }

LRESULT CALLBACK WndProc(HWND h, UINT msg, WPARAM wp, LPARAM lp) {
    if (msg == g_taskbarCreatedMsg && msg != 0) {  // Explorer restarted
        OnExplorerRestarted();
        return 0;
    }
    switch (msg) {
        case WM_RESULTS: {
            auto* v = reinterpret_cast<PollBatch*>(lp);
            g_lastHid = std::move(v->hid);
            OnResults(v->devices);
            delete v;
            return 0;
        }
        case WM_SETTINGS_CHANGED:
            ReloadSettings();
            return 0;
        case WM_TRAY:
            if (HIWORD(lp) == MIXER_ID) {
                if (LOWORD(lp) == WM_CONTEXTMENU) ManagerAction(L"Local\\RelayManagerAudioMenu", L"--audio-menu");
                else if (LOWORD(lp) == NIN_SELECT || LOWORD(lp) == NIN_KEYSELECT)
                    ManagerAction(L"Local\\RelayManagerMixer", L"--mixer");
                return 0;
            }
            switch (LOWORD(lp)) {
                case WM_CONTEXTMENU: ShowMenu(); break;
                case NIN_SELECT:
                case NIN_KEYSELECT:
                    // The second click of a double click also arrives as a select: skip it.
                    if (GetTickCount64() >= g_ignoreTraySelectUntil) OpenQuickPanel();
                    break;
                case WM_LBUTTONDBLCLK:  // a double click opens Relay itself
                    g_ignoreTraySelectUntil = GetTickCount64() + 600;
                    OpenManager();
                    break;
            }
            return 0;
        case WM_WIDGET_CLICK:
            if (wp == widget::Menu) ShowMenu();
            else if (wp == widget::MuteMic) ManagerAction(L"Local\\RelayManagerMuteMic", L"--mute-mic");
            else if (wp == widget::MuteOutput) ManagerAction(L"Local\\RelayManagerMuteOutput", L"--mute-output");
            else if (wp == widget::Mixer) ManagerAction(L"Local\\RelayManagerMixer", L"--mixer");
            else if (wp == widget::AudioMenu) ManagerAction(L"Local\\RelayManagerAudioMenu", L"--audio-menu");
            else if (wp == widget::Louder) ManagerAction(L"Local\\RelayManagerLouder", L"--louder");
            else if (wp == widget::Quieter) ManagerAction(L"Local\\RelayManagerQuieter", L"--quieter");
            else if (!SignalManager(L"Local\\RelayManagerBattery")) LaunchManager(L"--battery", true);
            return 0;
        case WM_INPUT:
            OnRawInput(lp);
            return DefWindowProcW(h, msg, wp, lp);  // required for raw input clean-up
        case WM_REFRESH_REQUEST:
            if (g_refreshEvt) SetEvent(g_refreshEvt);
            return 0;
        case WM_ENDSESSION:  // sign-out / shutdown / installer restart manager
            if (wp) DestroyWindow(h);
            return 0;
        case WM_DEVICECHANGE:
            if (wp == DBT_DEVICEARRIVAL || wp == DBT_DEVICEREMOVECOMPLETE) {
                g_rawIds.clear();  // raw input handles are reused for new devices
                RefreshSoon(2500);
            }
            return TRUE;
        case WM_POWERBROADCAST:
            if (wp == PBT_APMRESUMEAUTOMATIC) RefreshSoon(5000);
            return TRUE;
        case WM_TIMER:
            if (wp == TIMER_DEBOUNCE) { KillTimer(h, TIMER_DEBOUNCE); SetEvent(g_refreshEvt); }
            if (wp == TIMER_WIDGET) Reconcile();
            return 0;
        case WM_SETTINGCHANGE:
            if (lp && !lstrcmpW((LPCWSTR)lp, L"ImmersiveColorSet")) {
                bool light = ReadLightTaskbar();
                if (light != g_lightTaskbar) { g_lightTaskbar = light; ApplyMenuTheme(light); RedrawAll(); UpdateMixerTray(true); widget::SetLightTheme(light); }
            }
            return 0;
        case WM_DESTROY:
            KillTimer(h, TIMER_WIDGET);
            DisarmWake(0);
            widget::Destroy();
            SetEvent(g_stopEvt);
            if (g_worker) WaitForSingleObject(g_worker, 5000);
            for (auto& [k, e] : g_entries) {
                if (e.added) TrayDelete(e.uid);
                if (e.icon) DestroyIcon(e.icon);
            }
            if (mixerAdded) TrayDelete(MIXER_ID);
            if (g_placeholder) TrayDelete(PLACEHOLDER_ID);
            PostQuitMessage(0);
            return 0;
    }
    return DefWindowProcW(h, msg, wp, lp);
}

// `Relay.Tray.exe --list` prints what it finds, `--dump` every HID collection.
int ListToConsole(bool dump) {
    HANDLE out = GetStdHandle(STD_OUTPUT_HANDLE);
    if (!out || out == INVALID_HANDLE_VALUE) {
        if (AttachConsole(ATTACH_PARENT_PROCESS)) out = CreateFileW(L"CONOUT$", GENERIC_WRITE, FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, 0, nullptr);
    }
    auto write = [&](const std::wstring& s) {
        int n = WideCharToMultiByte(CP_UTF8, 0, s.c_str(), (int)s.size(), nullptr, 0, nullptr, nullptr);
        std::string u(n, 0);
        WideCharToMultiByte(CP_UTF8, 0, s.c_str(), (int)s.size(), u.data(), n, nullptr, nullptr);
        DWORD w;
        WriteFile(out, u.data(), (DWORD)u.size(), &w, nullptr);
    };
    if (dump) {
        write(DumpHidCollections());
        return 0;
    }
    auto list = PollAllDevices();
    if (list.empty()) write(L"No devices with battery info found.\n");
    for (auto& s : list) {
        std::wstring line = s.name + L"  [" + s.via + L"]  ";
        if (!s.connected) line += L"off / not connected";
        else if (s.asleep) line += L"asleep";
        else if (!s.levelText.empty()) line += s.levelText;
        else if (s.percent >= 0) line += std::to_wstring(s.percent) + L"%";
        else line += L"unknown";
        if (!s.detail.empty()) line += L" (" + s.detail + L")";
        if (s.charging) line += L", charging";
        if (s.millivolts) line += L", " + std::to_wstring(s.millivolts) + L" mV";
        write(line + L"   (" + s.key + L")\n");
    }
    return 0;
}

}  // namespace

int WINAPI wWinMain(HINSTANCE inst, HINSTANCE, PWSTR cmdLine, int) {
    if (cmdLine && wcsstr(cmdLine, L"--list")) return ListToConsole(false);
    if (cmdLine && wcsstr(cmdLine, L"--dump")) return ListToConsole(true);
    if (cmdLine && wcsstr(cmdLine, L"--quit")) {  // used by the installer before upgrading/uninstalling
        if (HWND w = FindWindowW(L"RelayWnd", nullptr)) {
            PostMessageW(w, WM_CLOSE, 0, 0);
            for (int i = 0; i < 50 && FindWindowW(L"RelayWnd", nullptr); i++) Sleep(100);
        }
        return 0;
    }
    g_inst = inst;

    HANDLE mutex = CreateMutexW(nullptr, TRUE, L"Local\\RelayTray");
    if (GetLastError() == ERROR_ALREADY_EXISTS) return 0;

    g_lightTaskbar = ReadLightTaskbar();
    ApplyMenuTheme(g_lightTaskbar);
    g_taskbarCreatedMsg = RegisterWindowMessageW(L"TaskbarCreated");

    WNDCLASSEXW wc{ sizeof(wc) };
    wc.lpfnWndProc = WndProc;
    wc.hInstance = inst;
    wc.lpszClassName = L"RelayWnd";
    RegisterClassExW(&wc);
    // A hidden top-level window (not message-only) so it receives the TaskbarCreated broadcast.
    g_hwnd = CreateWindowExW(WS_EX_TOOLWINDOW, wc.lpszClassName, kAppName, WS_POPUP, 0, 0, 0, 0, nullptr, nullptr, inst, nullptr);
    if (!g_hwnd) return 1;

    DEV_BROADCAST_DEVICEINTERFACE_W filter{ sizeof(filter) };
    filter.dbcc_devicetype = DBT_DEVTYP_DEVICEINTERFACE;
    filter.dbcc_classguid = GUID_DEVINTERFACE_HID;
    HDEVNOTIFY notify = RegisterDeviceNotificationW(g_hwnd, &filter, DEVICE_NOTIFY_WINDOW_HANDLE);

    g_refreshEvt = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    g_stopEvt = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    g_wantWidget = LoadWidgetMode();
    g_hideLastKnown = LoadHideLastKnown();
    g_widgetBackground = LoadWidgetBackground();
    g_basePollMs = LoadPollMs();
    g_pollMs = g_basePollMs;
    widget::SetBackground(g_widgetBackground);  // remembered by the widget across re-creation
    LoadDisplayOptions();
    Reconcile();
    UpdatePlaceholder();
    SetTimer(g_hwnd, TIMER_WIDGET, 1000, nullptr);
    g_worker = CreateThread(nullptr, 0, Worker, nullptr, 0, nullptr);

    MSG m;
    while (GetMessageW(&m, nullptr, 0, 0) > 0) {
        TranslateMessage(&m);
        DispatchMessageW(&m);
    }
    // drain results posted after shutdown started
    while (PeekMessageW(&m, nullptr, WM_RESULTS, WM_RESULTS, PM_REMOVE)) delete reinterpret_cast<PollBatch*>(m.lParam);
    if (notify) UnregisterDeviceNotification(notify);
    if (g_worker) CloseHandle(g_worker);
    ReleaseMutex(mutex);
    return 0;
}
