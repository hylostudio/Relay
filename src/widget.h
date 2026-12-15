#pragma once
// A small transparent strip on the taskbar, just left of the notification area, showing
// "[icon] 30%  [icon] 93%". Implemented as an independent top-level, topmost, non-activating
// layered window that follows the taskbar. It is deliberately NOT a child of Explorer's
// Shell_TrayWnd: a cross-process child shares its input queue with the taskbar, which let a busy
// Relay thread freeze (and eventually crash) Explorer.
#include <windows.h>
#include <string>
#include <vector>
#include "devices.h"

struct WidgetItem {
    std::wstring key;
    DeviceKind kind = DeviceKind::Other;
    int  percent  = -1;     // -1 = unknown
    std::wstring text;      // shown instead of the percentage when set (coarse levels like "Low")
    bool charging = false;
    bool dim      = false;  // asleep / stale value
    bool low      = false;
    bool offline = false;
    unsigned short vid = 0;
    std::wstring via;
    bool bluetooth = false;  // picks the Bluetooth icon when the device type is unknown
};

namespace widget {
DWORD Setting(const wchar_t* name, DWORD fallback);
void ReloadStyle();
void SetOutput(int level);
// Creates the widget on the primary taskbar. Clicks are reported by posting `clickMsg` to `notifyWnd`.
bool Create(HINSTANCE inst, HWND notifyWnd, UINT clickMsg, bool lightTheme);
void Destroy();
bool Alive();
void SetItems(const std::vector<WidgetItem>& items, const std::wstring& tooltip);
void SetLightTheme(bool light);
// Draws a rounded plate in the taskbar's colours behind the text (kept across Create/Destroy).
void SetBackground(bool on);
// Re-checks the taskbar layout and moves the widget if needed; call about once a second.
// Returns false when the taskbar it was attached to is gone.
bool Reposition();
}
