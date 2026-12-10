#pragma once
// Arithmetic of the usage-time battery estimate (src/drivers/estimate.cpp), kept Win32-free for tests.
#include <cstdint>

// Percent left after `usedSeconds` of a battery that lasts `runtimeMinutes`; -1 without a runtime.
// Rounds up, so a fresh charge shows 100% for its first minutes and 0% only when the time is used up.
inline int EstimatePercent(std::uint64_t usedSeconds, std::uint32_t runtimeMinutes) {
    if (runtimeMinutes == 0) return -1;
    std::uint64_t total = (std::uint64_t)runtimeMinutes * 60;
    if (usedSeconds >= total) return 0;
    std::uint64_t left = total - usedSeconds;
    return (int)((left * 100 + total - 1) / total);
}

// Seconds to add for one poll: the time since the previous poll, unless the gap is so long that the PC
// was asleep (or the receiver was away), in which case nothing is counted.
inline std::uint64_t EstimateStep(std::uint64_t previous, std::uint64_t now, std::uint64_t maxGap) {
    if (previous == 0 || now < previous) return 0;
    std::uint64_t d = now - previous;
    return d <= maxGap ? d : 0;
}
