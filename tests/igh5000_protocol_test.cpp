#include "../src/drivers/igh5000_protocol.h"

#include <cassert>
#include <cstdio>
#include <vector>

int main() {
    using namespace Igh5000;

    // Report descriptor of MI_03, captured from the user's IGH-5000 receiver (IGH-5000-diagnostics.json).
    const std::vector<std::uint8_t> mi03 = {
        0x05, 0x0c, 0x09, 0x01, 0xa1, 0x01, 0x09, 0xe9, 0x09, 0xea, 0x09, 0xe2, 0x09, 0xcd, 0x09, 0xb5, 0x09, 0xb6,
        0x09, 0xb3, 0x09, 0xb7, 0x09, 0xca, 0x09, 0xcb, 0x09, 0xcc, 0x09, 0xe0, 0x0a, 0x50, 0x01, 0x0a, 0x51, 0x01,
        0x09, 0xb0, 0x09, 0xb1, 0x15, 0x00, 0x25, 0x01, 0x75, 0x01, 0x95, 0x10, 0x81, 0x42, 0xc0,
    };
    auto d = Parse(mi03.data(), mi03.size());
    assert(d.valid);
    assert(d.topPage == 0x0C && d.topUsage == 0x01);           // Consumer Control
    assert(!d.usesReportIds);
    assert(d.fields.size() == 1 && d.fields[0].kind == Field::Input && d.fields[0].usages.size() == 16);
    assert(d.fields[0].bitSize == 1 && d.fields[0].count == 16 && d.fields[0].logicalMax == 1);
    assert(d.inputBytes == 3 && d.outputBytes == 0 && d.featureBytes == 0);  // 2 data bytes + report-id byte
    assert(d.battery.empty());                                  // nothing to read a battery level from

    // A standard battery descriptor (Generic Device Controls Battery Strength, feature report 0x02).
    const std::vector<std::uint8_t> battery = {
        0x05, 0x0c, 0x09, 0x01, 0xa1, 0x01, 0x85, 0x02, 0x05, 0x06, 0x09, 0x20, 0x15, 0x00, 0x26, 0xff, 0x00,
        0x75, 0x08, 0x95, 0x01, 0xb1, 0x02, 0xc0,
    };
    auto b = Parse(battery.data(), battery.size());
    assert(b.valid && b.usesReportIds && b.battery.size() == 1 && b.battery[0] == BatteryUsage::BatteryStrength);
    assert(b.fields[0].kind == Field::Feature && b.fields[0].reportId == 2 && b.fields[0].logicalMax == 255);
    assert(b.featureBytes == 2);
    assert(ScaleBattery(255, 0, 255) == 100 && ScaleBattery(128, 0, 255) == 50 && ScaleBattery(300, 0, 255) == -1);
    assert(ScaleBattery(42, 0, 0) == 42 && ScaleBattery(-1, 0, 100) == -1);

    // Identification needs the product string too: 4C4A:4155 is a Jieli id other products reuse.
    assert(Matches(0x4C4A, 0x4155, L"IGH-5000"));
    assert(Matches(0x4C4A, 0x4155, L"ISY igh-5000 Headset"));
    assert(!Matches(0x4C4A, 0x4155, L"USB Composite Device"));
    assert(!Matches(0x4C4A, 0x4155, L""));
    assert(!Matches(0x4C4A, 0x4156, L"IGH-5000"));
    assert(!Matches(0x320F, 0x5123, L"IGH-5000"));

    assert(ClassifyUsage(0x85, 0x65) == BatteryUsage::AbsoluteStateOfCharge);
    assert(ClassifyUsage(0x0C, 0xE9) == BatteryUsage::None);

    // 1-byte Logical Maximum 0xFF with a 0 minimum is 255, not -1.
    const std::vector<std::uint8_t> oneByte = { 0x05, 0x06, 0x09, 0x20, 0xa1, 0x01, 0x09, 0x20, 0x15, 0x00, 0x25, 0xff, 0x75, 0x08, 0x95, 0x01, 0x81, 0x02, 0xc0 };
    auto o = Parse(oneByte.data(), oneByte.size());
    assert(o.valid && o.fields[0].logicalMax == 255 && o.battery.size() == 1);

    // Truncated / malformed descriptors are rejected instead of guessed.
    auto bad = Parse(mi03.data(), 10);
    assert(!bad.valid);

    std::puts("igh5000_protocol_test: all passed");
    return 0;
}
