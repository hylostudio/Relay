// Runs every driver in order. Vendor drivers go first and claim the devices they handle; the
// generic fallbacks then only look at what is left.
#include "devices.h"

#include <cstdio>
#include <cstdint>
#include <cwchar>
#include <cwctype>
#include <iterator>
#include <map>
#include <mutex>
#include <set>

#include "drivers/drivers.h"
#include "hid.h"

namespace {
std::mutex g_notesLock;
std::vector<DeviceNote> g_notes;
}  // namespace

std::vector<DeviceNote> LastPollNotes() {
    std::lock_guard<std::mutex> lock(g_notesLock);
    return g_notes;
}

std::vector<DeviceStatus> PollAllDevices() {
    PollContext ctx;
    ctx.colls = EnumHid();
    PollGlorious(ctx);
    PollAula(ctx);       // before Kysona, which shares the 3554 vendor id and would probe it first
    PollDareu(ctx);
    PollAtkSerial(ctx);  // before Kysona, which shares the ATK vendor id
    PollPulsar(ctx);     // before Kysona, which also scans the 3710 vendor id
    PollAtkBitmouse(ctx);  // before Kysona, which would probe the NK dongle with the wrong protocol
    PollKysona(ctx);
    PollKeychron(ctx);
    PollLamzu(ctx);
    PollEndgame(ctx);
    PollWlmouse(ctx);
    PollNinjutso(ctx);
    PollRongyuan(ctx);
    PollSonix(ctx);
    PollSonyInzone(ctx);
    PollFractal(ctx);
    PollJabra(ctx);
    PollRog(ctx);
    PollZowie(ctx);
    PollMchose(ctx);
    PollRapoo(ctx);
    PollAreson(ctx);
    PollMchoseG3(ctx);
    PollMiscMice(ctx);
    PollRazerHeadsets(ctx);  // before the generic Razer driver, which shares the vendor id
    PollHyperX(ctx);
    PollLogitech(ctx);
    PollRazer(ctx);
    PollSteelSeries(ctx);
    PollCorsair(ctx);
    PollCoolerMaster(ctx);
    PollPlayStation(ctx);
    PollSteamController(ctx);
    PollGameSir(ctx);
    PollFlydigi(ctx);
    PollGameSirCyclone(ctx);
    PollAirPods(ctx);  // before the Bluetooth fallback, which has no level for AirPods
    PollPhoneLink(ctx);
    PollGalaxyBuds(ctx);  // before the Bluetooth fallback, which skips devices already listed by name
    PollIgh5000(ctx);     // notes only (no battery over USB); before HeadsetControl / Bluetooth / generic HID
    PollHeadsetControl(ctx);
    PollBluetooth(ctx);   // before the generic HID check: Windows' own level wins for the same device
    PollGenericHid(ctx);
    PollXInput(ctx);
    PollEstimates(ctx);   // last: only for devices nothing above reported a real level for
    {
        std::lock_guard<std::mutex> lock(g_notesLock);
        g_notes = ctx.notes;
    }
    return ctx.out;
}

std::wstring DumpHidCollections() {
    std::wstring out = L"VID:PID    IF  UsagePg:Usage  In  Out Feat  Product\n";
    for (const auto& c : EnumHid()) {
        wchar_t line[160];
        swprintf(line, 160, L"%04X:%04X  %2d  %04X:%04X    %3u %3u %3u   ", c.vid, c.pid, c.iface, c.page(), c.usage(), c.inLen(), c.outLen(),
                 c.featLen());
        out += line + HidProduct(c) + L"\n";
    }
    out += DumpXentaFrames();
    return out;
}

std::vector<HidDeviceInfo> EnumerateHidDevices() {
    // Product / manufacturer strings are USB string-descriptor requests that some devices answer
    // slowly (sleeping wireless receivers can take seconds). They never change for a given
    // interface path, so ask once per path. Only the worker thread calls this.
    struct Strings { std::wstring product, manufacturer; };
    static std::map<std::wstring, Strings> cache;
    std::vector<HidDeviceInfo> out;
    std::set<std::wstring> present;
    for (const auto& c : EnumHid()) {
        present.insert(c.path);
        HidDeviceInfo info;
        info.vid = c.vid;
        info.pid = c.pid;
        info.iface = c.iface;
        info.usagePage = c.page();
        info.usage = c.usage();
        info.inputLength = c.inLen();
        info.outputLength = c.outLen();
        info.featureLength = c.featLen();
        auto hit = cache.find(c.path);
        if (hit == cache.end()) hit = cache.emplace(c.path, Strings{ HidProduct(c), HidManufacturer(c) }).first;
        info.productName = hit->second.product;
        info.manufacturerName = hit->second.manufacturer;
        if (info.productName.empty()) {
            wchar_t fallback[48]{};
            swprintf(fallback, ARRAYSIZE(fallback), L"HID device %04X:%04X", c.vid, c.pid);
            info.productName = fallback;
        }
        // Hash the interface path so two physically connected devices with the same
        // product name remain distinguishable without exposing the raw Windows path.
        uint64_t hash = 1469598103934665603ull;
        for (wchar_t ch : c.path) {
            hash ^= (uint16_t)ch;
            hash *= 1099511628211ull;
        }
        wchar_t key[32]{};
        swprintf(key, ARRAYSIZE(key), L"HID-%016llX", (unsigned long long)hash);
        info.key = key;
        std::wstring lower = c.path;
        for (auto& ch : lower) ch = (wchar_t)towlower(ch);
        info.bluetooth = lower.find(L"00001124-0000-1000-8000-00805f9b34fb") != std::wstring::npos ||
                         lower.find(L"bthledevice") != std::wstring::npos || lower.find(L"bthenum") != std::wstring::npos;
        out.push_back(std::move(info));
    }
    for (auto it = cache.begin(); it != cache.end();) it = present.count(it->first) ? std::next(it) : cache.erase(it);
    return out;
}
