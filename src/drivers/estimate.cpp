// Battery estimate from usage time, for devices whose receiver reports no battery level (e.g. the ISY
// IGH-5000: its 2.4 GHz receiver only exposes media keys and audio).
//
// The user enables it per device in the Manager (Device settings > Battery) and enters the battery life
// per charge (the IGH-5000 manual: 33 hours in 2.4 GHz mode). The Manager writes the configuration to
//   HKCU\Software\Relay\Estimates\<VVVVPPPP>
//     Enabled (DWORD), Name (SZ), Kind (DWORD, DeviceKind), RuntimeMinutes (DWORD),
//     AutoChargeHours (DWORD, 0 = off), ChargedAt (QWORD, unix time of the last "fully charged")
// and this driver keeps the usage there (it is the only writer of these):
//     UsedSeconds (QWORD), Epoch (QWORD, the ChargedAt the usage counts from), LastSeen (QWORD).
//
// Usage time counts only while the receiver is plugged in and enumerated; when it disappears the
// device is reported as gone (the Manager shows the disconnect flyout) and nothing is counted. A gap
// between two polls longer than kMaxGapSec (the PC slept) is not counted either. The level is shown
// as "~NN%" and its source says "estimated", so it is never mistaken for a measured value. When a
// real battery level shows up for the same device (e.g. over Bluetooth), the estimate stays out.
#include "drivers.h"
#include "igh5000_protocol.h"
#include "estimate_math.h"

#include <cwchar>
#include <ctime>
#include <map>
#include <mutex>

namespace {

constexpr const wchar_t* kEstimatesKey = L"Software\\Relay\\Estimates";
constexpr ULONGLONG kMaxGapSec = 600;

std::mutex g_tickLock;
std::map<std::wstring, ULONGLONG> g_lastTick;  // per device, while it is present in this session

DWORD ReadDword(HKEY k, const wchar_t* name, DWORD def) {
    DWORD v = 0, sz = sizeof(v);
    return RegGetValueW(k, nullptr, name, RRF_RT_REG_DWORD, nullptr, &v, &sz) == ERROR_SUCCESS ? v : def;
}

ULONGLONG ReadQword(HKEY k, const wchar_t* name) {
    ULONGLONG v = 0;
    DWORD sz = sizeof(v);
    return RegGetValueW(k, nullptr, name, RRF_RT_REG_QWORD, nullptr, &v, &sz) == ERROR_SUCCESS ? v : 0;
}

std::wstring ReadString(HKEY k, const wchar_t* name) {
    wchar_t buf[256];
    DWORD sz = sizeof(buf);
    return RegGetValueW(k, nullptr, name, RRF_RT_REG_SZ, nullptr, buf, &sz) == ERROR_SUCCESS ? std::wstring(buf) : L"";
}

void WriteQword(HKEY k, const wchar_t* name, ULONGLONG v) {
    RegSetValueExW(k, name, 0, REG_QWORD, reinterpret_cast<const BYTE*>(&v), sizeof(v));
}

std::wstring Hours(double h) {
    wchar_t b[32];
    swprintf(b, 32, h >= 10 ? L"%.0f" : L"%.1f", h);
    return b;
}

}  // namespace

void PollEstimates(PollContext& ctx) {
    HKEY root;
    if (RegOpenKeyExW(HKEY_CURRENT_USER, kEstimatesKey, 0, KEY_READ | KEY_WRITE, &root) != ERROR_SUCCESS) return;
    const ULONGLONG now = (ULONGLONG)std::time(nullptr);
    for (DWORD i = 0;; i++) {
        wchar_t sub[64];
        DWORD len = 64;
        if (RegEnumKeyExW(root, i, sub, &len, nullptr, nullptr, nullptr, nullptr) != ERROR_SUCCESS) break;
        unsigned vid = 0, pid = 0;
        if (swscanf(sub, L"%4x%4x", &vid, &pid) != 2) continue;
        HKEY k;
        if (RegOpenKeyExW(root, sub, 0, KEY_READ | KEY_WRITE, &k) != ERROR_SUCCESS) continue;

        DWORD enabled = ReadDword(k, L"Enabled", 0), runtime = ReadDword(k, L"RuntimeMinutes", 0);
        std::wstring id = sub;
        bool present = !ctx.Find((USHORT)vid, (USHORT)pid, [](const HidColl&) { return true; }).empty();
        bool measured = false;
        for (const auto& s : ctx.out)
            if (s.percent >= 0 && ((s.vid == vid && s.pid == pid) ||
                (vid == Igh5000::Vid && pid == Igh5000::Pid && s.via == L"Bluetooth" && Igh5000::Matches(Igh5000::Vid,Igh5000::Pid,s.name)))) measured = true;

        if (!enabled || runtime == 0 || !present || measured) {
            std::lock_guard<std::mutex> lock(g_tickLock);
            g_lastTick.erase(id);
            if (enabled && measured)
                ctx.Note((USHORT)vid, (USHORT)pid, L"Battery estimate", L"Not used: the device reports a real battery level.");
            RegCloseKey(k);
            continue;
        }

        ULONGLONG used = ReadQword(k, L"UsedSeconds"), epoch = ReadQword(k, L"Epoch"), charged = ReadQword(k, L"ChargedAt");
        ULONGLONG lastSeen = ReadQword(k, L"LastSeen");
        bool paused = ReadDword(k, L"Paused", 0) != 0;
        DWORD autoCharge = ReadDword(k, L"AutoChargeHours", 0);
        std::wstring why;
        if (charged != epoch) {  // the user marked it fully charged (or just enabled the estimate)
            used = 0;
            epoch = charged;
            WriteQword(k, L"Epoch", epoch);
        } else if (!paused && autoCharge && lastSeen && now > lastSeen && now - lastSeen >= (ULONGLONG)autoCharge * 3600) {
            used = 0;  // switched off long enough to have been charged (the user's rule)
            why = L" Assumed fully charged after " + std::to_wstring(autoCharge) + L" h away.";
        }
        {
            std::lock_guard<std::mutex> lock(g_tickLock);
            auto it = g_lastTick.find(id);
            if (!paused && it != g_lastTick.end()) used += EstimateStep(it->second, now, kMaxGapSec);
            if (paused) g_lastTick.erase(id); else g_lastTick[id] = now;
        }
        WriteQword(k, L"UsedSeconds", used);
        WriteQword(k, L"LastSeen", now);

        DeviceStatus s;
        s.key = L"est:" + id;
        s.name = ReadString(k, L"Name");
        if (s.name.empty()) s.name = L"Device " + id;
        DWORD kind = ReadDword(k, L"Kind", (DWORD)DeviceKind::Headset);
        s.kind = kind <= (DWORD)DeviceKind::Phone ? (DeviceKind)kind : DeviceKind::Other;
        s.via = L"2.4 GHz receiver";
        s.percent = EstimatePercent(used, runtime);
        s.levelText = L"~" + std::to_wstring(s.percent) + L"%";
        s.vid = (unsigned short)vid;
        s.pid = (unsigned short)pid;
        s.source = L"Estimated from usage time (" + Hours(runtime / 60.0) + L" h per charge)";
        s.detail = (paused ? std::wstring(L"Estimate paused. ") : std::wstring(L"")) + L"Estimated: " + Hours(used / 3600.0) + L" of " + Hours(runtime / 60.0) + L" h used since the last full charge";
        ctx.out.push_back(s);
        ctx.Note((USHORT)vid, (USHORT)pid, L"Battery estimate",
                 L"Estimated " + std::to_wstring(s.percent) + L"% (" + Hours(used / 3600.0) + L" h of " + Hours(runtime / 60.0) +
                     L" h used; receiver connection is only a proxy, not headset power state)." + (paused ? L" Paused manually." : L" Counting receiver time.") + why);
        RegCloseKey(k);
    }
    RegCloseKey(root);
}
