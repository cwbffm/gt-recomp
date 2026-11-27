// Gran Turismo 2 (NTSC-U, Arcade and Simulation discs): the same options the launcher gives GT1.
//   km/h  - metric units (speed, weight, distance, torque) instead of the US imperial ones
//   60fps - races drawn at 60 frames per second (the CPU clock is doubled, as for GT1)
// The changes are the codes published by Silent (see gt2_codes.h), run once per field like a
// cheat device: each one compares the memory before writing, so nothing is written while other
// code or data occupies those addresses.
#include <cstdlib>
#include <cstring>
#include <cstdio>
#include "psx.h"
#include "recomp.h"
#include "gt2_codes.h"

namespace psx {

bool gt2_draw_distance = false;
static uint32_t distance_guard = 0, distance_branch = 0;
bool gt2_kmh = false;    // --kmh on a GT2 disc
bool gt2_sixty = false;  // --gt60-rev1 on a GT2 disc
static bool simulation_disc = false;

static inline uint8_t* ram_at(uint32_t address) { return g_ram + (address & 0x1FFFFF); }
static inline uint16_t rd16(uint32_t a) { return (uint16_t)(ram_at(a)[0] | ram_at(a + 1)[0] << 8); }
static inline uint32_t rd32(uint32_t a) { return (uint32_t)rd16(a) | (uint32_t)rd16(a + 2) << 16; }
static inline void wr16(uint32_t a, uint16_t v) { ram_at(a)[0] = (uint8_t)v; ram_at(a + 1)[0] = (uint8_t)(v >> 8); }

// The subset of DuckStation's code types these lists use.
static void run_codes(const char* const* list) {
    struct Line { uint32_t first, second; };
    Line lines[96];
    int count = 0;
    for (; list[count] && count < 96; ++count) {
        lines[count].first = (uint32_t)strtoul(list[count], nullptr, 16);
        lines[count].second = (uint32_t)strtoul(list[count] + 9, nullptr, 16);
    }
    const auto block_end = [&](int from) {
        while (from < count && !(lines[from].first == 0 && lines[from].second == 0xFFFF)) ++from;
        return from + 1;
    };
    for (int i = 0; i < count;) {
        const uint32_t code = lines[i].first >> 24, address = lines[i].first & 0xFFFFFF, value = lines[i].second;
        switch (code) {
        case 0x00: ++i; break;                                                      // end of a block
        case 0x30: ram_at(address)[0] = (uint8_t)value; ++i; break;                  // 8-bit write
        case 0x80: wr16(address, (uint16_t)value); ++i; break;                       // 16-bit write
        case 0xE0: i += ram_at(address)[0] == (uint8_t)value ? 1 : 2; break;         // if 8-bit equal: next line
        case 0xA0: i += rd32(address) == value ? 1 : 2; break;                       // if 32-bit equal: next line
        case 0xA4: i = rd32(address) == value ? i + 1 : block_end(i + 1); break;     // if 32-bit equal: block
        case 0xA7:                                                                   // 16-bit write if it matches
            if (rd16(address) == (uint16_t)(value >> 16)) wr16(address, (uint16_t)value);
            ++i;
            break;
        default: ++i; break;
        }
    }
}

void gt2_patches_start(const std::string& serial) {
    simulation_disc = serial == "SCUS_944.88";
    // Silent: use the replay draw distance for races (Arcade 1.1, Simulation 1.2, PAL).
    if (serial == "SCES_023.80" || serial == "SCES_123.80") {
        distance_guard = 0x8003EC50;
        distance_branch = 0x8002041C;
    } else if (serial == "SCUS_944.55" || simulation_disc) {
        distance_guard = simulation_disc ? 0x8003EC74 : 0x8003EC6C;
        distance_branch = 0x80020420;
    }
    if (gt2_kmh || gt2_sixty)
        LOGI("GT2 %s: %s%s%s", simulation_disc ? "Simulation" : "Arcade", gt2_kmh ? "km/h" : "",
             gt2_kmh && gt2_sixty ? ", " : "", gt2_sixty ? "60 fps races" : "");
}

// once per field (hw.cpp)
void gt2_patches_vblank() {
    if (!gt2_boot) return;
    if (gt2_draw_distance && distance_branch && rd32(distance_guard) == 0x02602021 &&
        rd32(distance_branch) == 0x14400004u) {
        wr16(distance_branch, pal_disc ? 0x810C : 0x810D);
        wr16(distance_branch + 2, 0x0800);
        LOGI("GT2: replay draw distance applied to race overlay (%s)", pal_disc ? "PAL" : "NTSC-U");
    }
    if (gt2_kmh) run_codes(simulation_disc ? gt2_simulation_kmh : gt2_arcade_kmh);
    if (gt2_sixty && gt60_enabled) run_codes(simulation_disc ? gt2_simulation_fps : gt2_arcade_fps);
}

// back to 30 fps (the speed check in main.cpp): the race's frame setting returns to the game's own
void gt2_sixty_off() {
    if (!gt2_boot || !gt2_sixty) return;
    const uint32_t mode = simulation_disc ? 0x801D5864 : 0x801D5634;
    if (ram_at(mode)[0] == 1) ram_at(mode)[0] = 2;
    gt2_sixty = false;
}

}  // namespace psx
