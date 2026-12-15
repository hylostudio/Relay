#pragma once
#include <vector>

namespace widget {
struct TaskbarLayout {
    bool batteries;
    bool mixer;
    bool trayMixer;
};

inline TaskbarLayout LayoutFor(bool batteries, int mixerLocation, bool taskbarAvailable) {
    return {batteries && taskbarAvailable, mixerLocation == 1 && taskbarAvailable,
            mixerLocation == 2 || (mixerLocation == 1 && !taskbarAvailable)};
}

inline wchar_t VolumeGlyph(int level) {
    if (level < 0) return 0xE74F; // muted or unavailable
    if (level == 0) return 0xE992;
    if (level <= 33) return 0xE993;
    if (level <= 66) return 0xE994;
    return 0xE995;
}

enum Action { BatteryPanel, Menu, MuteMic, MuteOutput, Mixer, AudioMenu, Louder, Quieter };

struct AudioHit {
    int left, right;
    Action command;
};

inline Action HitTest(const std::vector<AudioHit>& hits, int x) {
    for (const auto& hit : hits)
        if (x >= hit.left && x < hit.right) return hit.command;
    return BatteryPanel;
}

inline bool CoversMonitor(int left, int top, int right, int bottom,
                          int screenLeft, int screenTop, int screenRight, int screenBottom) {
    return left <= screenLeft && top <= screenTop && right >= screenRight && bottom >= screenBottom;
}
}
