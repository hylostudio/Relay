#pragma once
// ISY IGH-5000 wireless headset (MediaMarkt / Saturn house brand) on its USB receiver.
// Kept independent of Win32 so the identification and the report-descriptor checks can be tested
// on any machine with the descriptor captured from the user's receiver.
//
// What the hardware exposes (captured 2026-11-20 with the read-only diagnostics, docs/igh5000.md):
//   USB\VID_4C4A&PID_4155&MI_03, manufacturer "Jieli Technology", product "IGH-5000"
//   one HID collection: Consumer Control (0C:01), report id 0, 16 one-bit input fields (volume,
//   mute, play/pause, next/previous, ...), 2 bytes. No output or feature reports, and no battery
//   usage (Generic Device Controls 06:20, Battery System 85:xx or Power Device 84:xx).
// So the receiver does not report the headset's battery over USB HID. 4C4A:4155 is Jieli's id and
// other Jieli-based products may reuse it: the product string decides, never the ids alone.
#include <cstddef>
#include <cstdint>
#include <string>
#include <vector>

namespace Igh5000 {

constexpr std::uint16_t Vid = 0x4C4A;
constexpr std::uint16_t Pid = 0x4155;

inline std::wstring Lower(std::wstring s) {
    for (auto& ch : s)
        if (ch >= L'A' && ch <= L'Z') ch = (wchar_t)(ch - L'A' + L'a');
    return s;
}

// True only for the IGH-5000: the ids AND the product string (the manufacturer string is informative).
inline bool Matches(std::uint16_t vid, std::uint16_t pid, const std::wstring& product) {
    if (vid != Vid || pid != Pid) return false;
    std::wstring p = Lower(product);
    return p.find(L"igh-5000") != std::wstring::npos || p.find(L"igh5000") != std::wstring::npos;
}

enum class BatteryUsage {
    None,
    BatteryStrength,          // Generic Device Controls 06:20 (what Windows and Linux read for wireless devices)
    RelativeStateOfCharge,    // Battery System 85:64
    AbsoluteStateOfCharge,    // Battery System 85:65
    RemainingCapacity,        // Battery System 85:66
    Charging,                 // Battery System 85:44
    Discharging,              // Battery System 85:45
    Voltage,                  // Power Device 84:30
};

inline BatteryUsage ClassifyUsage(std::uint16_t page, std::uint16_t usage) {
    if (page == 0x06 && usage == 0x20) return BatteryUsage::BatteryStrength;
    if (page == 0x85) {
        switch (usage) {
        case 0x64: return BatteryUsage::RelativeStateOfCharge;
        case 0x65: return BatteryUsage::AbsoluteStateOfCharge;
        case 0x66: return BatteryUsage::RemainingCapacity;
        case 0x44: return BatteryUsage::Charging;
        case 0x45: return BatteryUsage::Discharging;
        }
    }
    if (page == 0x84 && usage == 0x30) return BatteryUsage::Voltage;
    return BatteryUsage::None;
}

inline const wchar_t* UsageName(BatteryUsage u) {
    switch (u) {
    case BatteryUsage::BatteryStrength: return L"Battery Strength (06:20)";
    case BatteryUsage::RelativeStateOfCharge: return L"Relative State Of Charge (85:64)";
    case BatteryUsage::AbsoluteStateOfCharge: return L"Absolute State Of Charge (85:65)";
    case BatteryUsage::RemainingCapacity: return L"Remaining Capacity (85:66)";
    case BatteryUsage::Charging: return L"Charging (85:44)";
    case BatteryUsage::Discharging: return L"Discharging (85:45)";
    case BatteryUsage::Voltage: return L"Voltage (84:30)";
    default: return L"none";
    }
}

// Percentage of a battery value against its declared logical range; -1 when it cannot be a level.
inline int ScaleBattery(long value, long logicalMin, long logicalMax) {
    if (logicalMax <= logicalMin) return value >= 0 && value <= 100 ? (int)value : -1;
    if (value < logicalMin || value > logicalMax) return -1;
    long pct = (value - logicalMin) * 100 / (logicalMax - logicalMin);
    return pct < 0 ? 0 : pct > 100 ? 100 : (int)pct;
}

// One report field found in a report descriptor.
struct Field {
    enum Kind { Input, Output, Feature } kind = Input;
    std::uint8_t reportId = 0;
    std::uint16_t page = 0;
    std::vector<std::uint16_t> usages;  // usages assigned to this main item (ranges expanded, max 256)
    std::uint32_t bitSize = 0, count = 0;
    long logicalMin = 0, logicalMax = 0;
    bool constant = false;
};

struct Descriptor {
    bool valid = false;
    std::vector<Field> fields;
    std::uint16_t topPage = 0, topUsage = 0;
    // Report sizes in bytes including the report-id byte, per kind (Windows' InputReportByteLength etc.).
    std::size_t inputBytes = 0, outputBytes = 0, featureBytes = 0;
    bool usesReportIds = false;
    std::vector<BatteryUsage> battery;
};

// Parses short items of a HID report descriptor (enough for consumer-control and battery reports).
inline Descriptor Parse(const std::uint8_t* d, std::size_t n) {
    Descriptor out;
    std::uint16_t page = 0;
    long lmin = 0, lmax = 0, lmaxUnsigned = 0;
    std::uint32_t size = 0, count = 0;
    std::uint8_t reportId = 0;
    std::vector<std::uint16_t> usages;
    std::uint32_t usageMin = 0;
    bool haveMin = false;
    int depth = 0;
    // bits per (kind, report id)
    std::vector<std::pair<int, std::uint32_t>> bits;  // key = kind * 256 + id
    auto addBits = [&](int kind, std::uint32_t b) {
        int key = kind * 256 + reportId;
        for (auto& p : bits)
            if (p.first == key) { p.second += b; return; }
        bits.push_back({ key, b });
    };
    for (std::size_t i = 0; i < n;) {
        std::uint8_t prefix = d[i];
        if (prefix == 0xFE) {  // long item: skip
            if (i + 2 >= n) return out;
            i += 3 + d[i + 1];
            continue;
        }
        std::size_t len = prefix & 3;
        if (len == 3) len = 4;
        if (i + 1 + len > n) return out;  // truncated
        std::uint32_t u = 0;
        for (std::size_t k = 0; k < len; k++) u |= (std::uint32_t)d[i + 1 + k] << (8 * k);
        long s = (long)u;
        if (len == 1 && (u & 0x80)) s = (long)(std::int8_t)u;
        if (len == 2 && (u & 0x8000)) s = (long)(std::int16_t)u;
        std::uint8_t tag = prefix & 0xFC;
        switch (tag) {
        case 0x04: page = (std::uint16_t)u; break;          // Usage Page
        case 0x14: lmin = s; break;                         // Logical Minimum
        case 0x24: lmax = s; lmaxUnsigned = (long)u; break;  // Logical Maximum (read unsigned when the minimum is >= 0)
        case 0x74: size = u; break;                         // Report Size
        case 0x94: count = u; break;                        // Report Count
        case 0x84: reportId = (std::uint8_t)u; out.usesReportIds = true; break;
        case 0x08:                                          // Usage (4-byte usages carry their own page)
            usages.push_back((std::uint16_t)(len == 4 ? (u & 0xFFFF) : u));
            if (len == 4) page = (std::uint16_t)(u >> 16);
            if (depth == 0 && out.topUsage == 0) { out.topPage = page; out.topUsage = (std::uint16_t)u; }
            break;
        case 0x18: usageMin = u; haveMin = true; break;     // Usage Minimum
        case 0x28:                                          // Usage Maximum
            if (haveMin)
                for (std::uint32_t v = usageMin; v <= u && usages.size() < 256; v++) usages.push_back((std::uint16_t)v);
            haveMin = false;
            break;
        case 0xA0: depth++; usages.clear(); break;          // Collection
        case 0xC0: depth--; usages.clear(); break;          // End Collection
        case 0x80: case 0x90: case 0xB0: {                  // Input / Output / Feature
            Field f;
            f.kind = tag == 0x80 ? Field::Input : tag == 0x90 ? Field::Output : Field::Feature;
            f.reportId = reportId;
            f.page = page;
            f.usages = usages;
            f.bitSize = size;
            f.count = count;
            f.logicalMin = lmin;
            f.logicalMax = lmin >= 0 && lmax < 0 ? lmaxUnsigned : lmax;
            f.constant = (u & 1) != 0;
            for (auto us : f.usages) {
                auto b = ClassifyUsage(f.page, us);
                if (b != BatteryUsage::None) out.battery.push_back(b);
            }
            addBits((int)f.kind, size * count);
            out.fields.push_back(f);
            usages.clear();
            break;
        }
        default: break;
        }
        i += 1 + len;
    }
    for (auto& p : bits) {
        std::size_t bytes = (p.second + 7) / 8 + 1;  // Windows always counts the report-id byte (0 when unnumbered)
        std::size_t& target = p.first / 256 == Field::Input ? out.inputBytes : p.first / 256 == Field::Output ? out.outputBytes : out.featureBytes;
        if (bytes > target) target = bytes;
    }
    out.valid = depth == 0 && !out.fields.empty();
    return out;
}

}  // namespace Igh5000
