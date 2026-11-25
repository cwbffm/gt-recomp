// These hooks apply to GTMAIN in the verified US Rev 1 build only.
#include "recomp.h"

int g_hooks_on = 0;

int rt_is_hook(uint32_t address) {
    return address == 0x8006c6a8u || address == 0x8006c9f0u;
}

void rt_hook(CPU* cpu, uint32_t address) {
    if (address == 0x8006c6a8u && cpu->r[31] == 0x8002c49cu && cpu->r[7] == 0x8008c070u) {
        // Convert the integer MPH passed to the HUD formatter. Vehicle speed and physics stay untouched.
        const uint32_t argument = cpu->r[29] + 0x10u;
        const uint32_t mph = MEM_LW(argument);
        if (mph <= 999u) MEM_SW(argument, (mph * 1609344u + 500000u) / 1000000u);
    } else if (address == 0x8006c9f0u && cpu->r[31] == 0x8002c4d4u && cpu->r[7] == 0x8008c07cu) {
        // Select the existing game's own km/h string for this HUD call.
        cpu->r[7] = 0x8008c074u;
    }
}
