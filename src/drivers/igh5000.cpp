// ISY IGH-5000 wireless headset on its Jieli USB receiver (4C4A:4155). See igh5000_protocol.h and
// docs/igh5000.md for what the hardware exposes.
//
// Read-only: this driver only opens the collections with zero access and inspects their
// capabilities (HidD_GetPreparsedData / HidP_Get*Caps). It never sends an output report, a
// feature write or a vendor command. When a collection declares a standard battery usage, the
// generic HID reader further down the chain reads it (HidD_GetFeature / HidD_GetInputReport,
// both plain GET requests); when none does, the receiver simply does not report the headset's
// battery over USB, and the driver records why so the Manager can say "Not reported" instead of
// guessing a level. Over Bluetooth, Windows' own battery level is used (PollBluetooth).
#include "drivers.h"
#include "igh5000_protocol.h"

#include <cwchar>

namespace {

std::wstring Iface(const HidColl& c) {
    if (c.iface < 0) return L"interface ?";
    wchar_t b[16];
    swprintf(b, 16, L"MI_%02X", c.iface);
    return b;
}

std::wstring Hex(USHORT v) {
    wchar_t b[8];
    swprintf(b, 8, L"%04X", v);
    return b;
}

// Battery usages declared by one collection (value and button caps, input and feature reports).
std::vector<std::wstring> BatteryUsages(const HidColl& c, std::wstring& error) {
    std::vector<std::wstring> found;
    HANDLE h = CreateFileW(c.path.c_str(), 0, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, 0, nullptr);
    if (h == INVALID_HANDLE_VALUE) {
        DWORD e = GetLastError();
        error = e == ERROR_ACCESS_DENIED ? L"access denied (another application may hold it exclusively)"
                                         : L"could not be opened (error " + std::to_wstring(e) + L")";
        return found;
    }
    PHIDP_PREPARSED_DATA pp = nullptr;
    if (!HidD_GetPreparsedData(h, &pp)) {
        error = L"no report descriptor data (HidD_GetPreparsedData failed)";
        CloseHandle(h);
        return found;
    }
    auto check = [&](USHORT page, USHORT usage, const wchar_t* where) {
        auto b = Igh5000::ClassifyUsage(page, usage);
        if (b != Igh5000::BatteryUsage::None) found.push_back(std::wstring(Igh5000::UsageName(b)) + L" in " + where);
    };
    for (HIDP_REPORT_TYPE type : { HidP_Input, HidP_Feature }) {
        const wchar_t* where = type == HidP_Input ? L"input report" : L"feature report";
        USHORT nv = type == HidP_Input ? c.caps.NumberInputValueCaps : c.caps.NumberFeatureValueCaps;
        if (nv) {
            std::vector<HIDP_VALUE_CAPS> vc(nv);
            if (HidP_GetValueCaps(type, vc.data(), &nv, pp) == HIDP_STATUS_SUCCESS)
                for (USHORT i = 0; i < nv; i++)
                    for (USAGE u = vc[i].IsRange ? vc[i].Range.UsageMin : vc[i].NotRange.Usage;
                         u <= (vc[i].IsRange ? vc[i].Range.UsageMax : vc[i].NotRange.Usage); u++)
                        check(vc[i].UsagePage, u, where);
        }
        USHORT nb = type == HidP_Input ? c.caps.NumberInputButtonCaps : c.caps.NumberFeatureButtonCaps;
        if (nb) {
            std::vector<HIDP_BUTTON_CAPS> bc(nb);
            if (HidP_GetButtonCaps(type, bc.data(), &nb, pp) == HIDP_STATUS_SUCCESS)
                for (USHORT i = 0; i < nb; i++)
                    for (USAGE u = bc[i].IsRange ? bc[i].Range.UsageMin : bc[i].NotRange.Usage;
                         u <= (bc[i].IsRange ? bc[i].Range.UsageMax : bc[i].NotRange.Usage) && u != 0xFFFF; u++)
                        check(bc[i].UsagePage, u, where);
        }
    }
    HidD_FreePreparsedData(pp);
    CloseHandle(h);
    return found;
}

}  // namespace

void PollIgh5000(PollContext& ctx) {
    auto colls = ctx.Find(Igh5000::Vid, Igh5000::Pid, [](const HidColl&) { return true; });
    if (colls.empty()) return;

    std::wstring product = HidProduct(*colls[0]);
    std::wstring maker = HidManufacturer(*colls[0]);
    if (!Igh5000::Matches(Igh5000::Vid, Igh5000::Pid, product)) {
        // The Jieli id is shared: anything that does not call itself IGH-5000 is left to the other drivers.
        ctx.Note(Igh5000::Vid, Igh5000::Pid, product.empty() ? L"4C4A:4155" : product,
                 L"4C4A:4155 found, but its product string is \"" + product +
                     L"\", not IGH-5000: not treated as the IGH-5000 (the Jieli id is used by other products too).");
        return;
    }

    std::wstring summary = L"IGH-5000 receiver found (manufacturer \"" + maker + L"\"), " + std::to_wstring(colls.size()) +
                           L" HID collection" + (colls.size() == 1 ? L"" : L"s") + L":";
    bool anyBattery = false;
    for (const HidColl* c : colls) {
        std::wstring error;
        auto battery = BatteryUsages(*c, error);
        summary += L" " + Iface(*c) + L" " + Hex(c->page()) + L":" + Hex(c->usage()) + L" (in " + std::to_wstring(c->inLen()) +
                   L", out " + std::to_wstring(c->outLen()) + L", feature " + std::to_wstring(c->featLen()) + L" bytes";
        if (!error.empty()) summary += L"; " + error;
        else if (battery.empty()) summary += L"; no battery usage";
        else {
            anyBattery = true;
            summary += L"; battery:";
            for (auto& b : battery) summary += L" " + b;
        }
        summary += L").";
    }
    ctx.Note(Igh5000::Vid, Igh5000::Pid, L"IGH-5000", summary);
    if (anyBattery) {
        ctx.Note(Igh5000::Vid, Igh5000::Pid, L"IGH-5000",
                 L"A standard HID battery usage is declared: the generic HID reader reads it with plain GET requests.");
    } else {
        ctx.Note(Igh5000::Vid, Igh5000::Pid, L"IGH-5000",
                 L"Battery: not reported. The receiver only exposes media keys (Consumer Control) and audio; it has no "
                 L"battery report over USB HID, so Relay shows no level rather than a guessed one. When the headset is "
                 L"paired over Bluetooth (press On/Off twice on the headset to switch from the 2.4 GHz adapter mode), Windows' Bluetooth "
                 L"battery level is shown instead (if the headset provides one). The manual documents only the headset's own signals: "
                 L"voice prompt and red LED flash below 3.3 V, switch-off below 3.1 V, red LED while charging, blue LED when full. "
                 L"A usage-time estimate (33 h per charge in 2.4 GHz mode per the manual) can be switched on in Device settings > Battery.");
    }
    // Not claimed: Bluetooth and the generic HID reader may still find a real level for it.
}
