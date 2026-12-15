#include "../src/widget_actions.h"
#include <cassert>

int main() {
    using namespace widget;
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
