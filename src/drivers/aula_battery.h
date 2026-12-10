#pragma once
#include <cstddef>
#include <cstdint>

namespace AulaBattery {
inline bool Valid(const std::uint8_t* b, std::size_t n) {
    if (!b || n != 20 || b[0] != 0x13 || (b[1] & 0x7F) != 0x4A || (b[2] & 0x80) || b[3] != 0) return false;
    unsigned sum=0; for (std::size_t i=0;i<19;++i) sum+=b[i];
    return b[19] == (sum & 255) && (b[4] & 15) >= 2 && b[5] <= 100 && (b[6] == 1 || b[6] == 0x10);
}
}
