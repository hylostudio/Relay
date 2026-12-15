#pragma once
#include <vector>

namespace widget {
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
