#include "../src/drivers/estimate_math.h"

#include <cassert>
#include <cstdio>

int main() {
    const std::uint32_t igh = 33 * 60;  // IGH-5000: 33 hours per charge in 2.4 GHz mode (manual)
    assert(EstimatePercent(0, igh) == 100);
    assert(EstimatePercent(60, igh) == 100);                   // first minutes still 100%
    assert(EstimatePercent(33 * 3600 / 2, igh) == 50);
    assert(EstimatePercent(33 * 3600 - 1, igh) == 1);          // only 0% when the time is used up
    assert(EstimatePercent(33 * 3600, igh) == 0);
    assert(EstimatePercent(40 * 3600, igh) == 0);
    assert(EstimatePercent(100, 0) == -1);                     // no runtime: no level

    assert(EstimateStep(0, 1000, 600) == 0);                   // first poll of the session counts nothing
    assert(EstimateStep(1000, 1030, 600) == 30);
    assert(EstimateStep(1000, 1600, 600) == 600);
    assert(EstimateStep(1000, 5000, 600) == 0);                // PC slept / receiver away: not counted
    assert(EstimateStep(5000, 1000, 600) == 0);                // clock went back
    std::puts("estimate_test: all passed");
    return 0;
}
