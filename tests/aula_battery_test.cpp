#include "../src/drivers/aula_battery.h"
#include <array>
#include <cassert>
#include <cstdio>
int main() {
    std::array<std::uint8_t,20> b{};
    auto checksum=[&](){ unsigned sum=0; for(int i=0;i<19;i++) sum+=b[i]; b[19]=sum&255; };
    b[0]=0x13;b[1]=0x4A;b[2]=1;b[4]=2;b[5]=100;b[6]=1;checksum();
    assert(AulaBattery::Valid(b.data(),b.size()));
    b[5]=90;checksum();assert(AulaBattery::Valid(b.data(),b.size()));
    b[5]=0;checksum();assert(AulaBattery::Valid(b.data(),b.size()));
    b[5]=101;checksum();assert(!AulaBattery::Valid(b.data(),b.size()));
    b[5]=100;b[2]=0x81;checksum();assert(!AulaBattery::Valid(b.data(),b.size()));
    b[2]=1;b[4]=1;checksum();assert(!AulaBattery::Valid(b.data(),b.size()));
    b[4]=2;b[6]=0x10;checksum();assert(AulaBattery::Valid(b.data(),b.size()));
    b[19]^=1;assert(!AulaBattery::Valid(b.data(),b.size()));
    assert(!AulaBattery::Valid(b.data(),19));
    puts("AULA battery parser: all synthetic frame checks passed");
}
