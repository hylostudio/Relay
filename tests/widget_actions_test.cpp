#include "../src/widget_actions.h"
#include <cassert>

int main() {
    using namespace widget;
    for (bool batteries : {false, true}) {
        auto independent = LayoutFor(batteries, 1, true);
        assert(independent.batteries == batteries && independent.mixer && !independent.trayMixer);
        auto fallback = LayoutFor(batteries, 1, false);
        assert(!fallback.batteries && !fallback.mixer && fallback.trayMixer);
        auto hidden = LayoutFor(batteries, 0, true);
        assert(!hidden.mixer && !hidden.trayMixer);
        auto tray = LayoutFor(batteries, 2, true);
        assert(!tray.mixer && tray.trayMixer);
    }
    assert(VolumeGlyph(-1) != VolumeGlyph(0));
    assert(VolumeGlyph(0) != VolumeGlyph(1));
    assert(VolumeGlyph(33) != VolumeGlyph(34));
    assert(VolumeGlyph(66) != VolumeGlyph(67));
    assert(VolumeGlyph(67) == VolumeGlyph(100));
    std::vector<AudioHit> primary{{60,90,MuteMic}, {90,120,MuteOutput}, {120,150,Mixer}};
    std::vector<AudioHit> secondary{{90,135,MuteMic}, {135,180,MuteOutput}};
    assert(HitTest({}, 30) == BatteryPanel);
    assert(HitTest(primary, 59) == BatteryPanel);
    assert(HitTest(primary, 60) == MuteMic);
    assert(HitTest(primary, 90) == MuteOutput);
    assert(HitTest(secondary, 90) == MuteMic);
    assert(HitTest(primary, 149) == Mixer);
    assert(HitTest(primary, 150) == BatteryPanel);
    assert(CoversMonitor(-1920, 0, 0, 1080, -1920, 0, 0, 1080));
    assert(!CoversMonitor(0, 0, 1920, 1040, 0, 0, 1920, 1080));
    assert(!CoversMonitor(-1920, 0, 0, 1080, 0, 0, 1920, 1080));
}
