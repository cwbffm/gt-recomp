// PS1 GPU: command processing and a software rasterizer.
//
// VRAM is stored at an internal resolution scale S (1, 2, 4 or 8): every native VRAM pixel
// is an SxS block. CPU uploads write whole blocks; CPU downloads, texture and CLUT fetches
// read the top-left sample of a block, so the emulated machine sees exactly the native
// 1024x512 VRAM. Polygons, rectangles and lines are rasterized at the full internal
// resolution, with sub-pixel vertex positions from the GTE when PGXP is enabled.
// At S=1 without PGXP the output is identical to a native-resolution renderer.

#include <cstdlib>
#include <algorithm>
#include <atomic>
#include <chrono>
#include <cmath>
#include <condition_variable>
#include <cstring>
#include <cstdio>
#include <unordered_set>
#include <map>
#include <memory>
#include <mutex>
#include <thread>
#include <vector>

#include <SDL.h>
#include <filesystem>
#include <fstream>
#include <sstream>
#include "pgxp.h"
#include "psx.h"
#include "state.h"
#include "gpu_hw.h"

namespace psx {

// spin-wait hint for the render queue
static inline void cpu_relax() {
#if defined(__x86_64__) || defined(__i386__)
    __builtin_ia32_pause();
#elif defined(__aarch64__) || defined(__arm__)
    __asm__ volatile("yield");
#endif
}

static int sh = 0;                    // log2(scale)
static int VW = 1024, VH = 512;       // internal VRAM size
static std::vector<uint16_t> vram(1024 * 512);
static int dither_mode = 1;           // 0 off, 1 native pattern (scaled up)

// True color: a parallel RGB888 plane (r | g << 8 | b << 16) keeps the exact color of every
// pixel the rasterizer writes. The 15-bit VRAM the game sees is that color truncated, with
// dithering off. The display and blending use the exact color while it still matches the
// 15-bit pixel; anything else that changes VRAM (uploads, DMA) simply falls back to 15 bits.
static bool true_color = false;
static std::vector<uint32_t> hi;
static inline uint16_t pack15(uint32_t c) {
    return (uint16_t)(((c >> 3) & 31) | (((c >> 11) & 31) << 5) | (((c >> 19) & 31) << 10));
}
static inline int ex5(int c) { return (c << 3) | (c >> 2); }
static inline uint32_t expand15(uint16_t p) {
    return (uint32_t)ex5(p & 31) | (uint32_t)ex5((p >> 5) & 31) << 8 | (uint32_t)ex5((p >> 10) & 31) << 16;
}
static inline uint32_t precise_color(size_t i, uint16_t v) {
    const uint32_t h = hi[i];
    return pack15(h) == (v & 0x7FFF) ? h : expand15(v);
}

// texture filtering for the linear options: 1 bilinear, 2 JINC2 (sharper, keeps edges)
static int texture_filter = 1;
// smooth 2D graphics (letters, HUD, menus) above 1x, and box-filtered texture levels for distant 3D
static bool smooth_sprites = false;
static float smooth_min_contrast = 14.f;  // edges with less contrast keep their pixels (shading inside letters)
static float smooth_aa = .6f;            // width of the anti-aliased edge, in screen pixels (sharp)
static bool smooth_shallow = true;       // also the 2:1 and 1:2 edges
static bool texture_lod = false;
// color grading applied when the picture is converted for display: 0 off, 1 vivid, 2 cinema
static int color_grade = 0;
static uint8_t grade_curve[256];
static int grade_saturation = 256, grade_vibrance = 0;  // 8.8 fixed point

// ---- state -----------------------------------------------------------------------
static uint32_t stat_texpage = 0;   // GP0 E1 bits 0..10 (+ texture disable bit 11)
static bool tex_disable = false;
static bool allow_tex_disable = false;  // GP1(09h): texture disable only works when allowed
static bool dither = false;
static bool draw_to_display = false;
static bool mask_set = false, mask_check = false;
static uint32_t tw_mask_x, tw_mask_y, tw_off_x, tw_off_y;
static int da_x1, da_y1, da_x2, da_y2;  // drawing area (inclusive)
static int off_x, off_y;
static bool display_disabled = true;
static int dma_dir = 0;
static int disp_x = 0, disp_y = 0;
static int h_start = 0x200, h_end = 0xC00, v_start = 0x10, v_end = 0x100;
static uint32_t disp_mode = 0;
static bool irq_flag = false;
static bool vblank_now = false;

// command FIFO
static uint32_t cmd[64];
static int cmd_len = 0, cmd_need = 0;
static bool polyline = false;
static struct {
    uint32_t op, prev_v, prev_c, cur_c;
    bool gour, have_prev, want_color;
} pl;

// VRAM transfers
static struct {
    bool active = false;
    int x, y, w, h, cx, cy;
} upload, download;

// ---- VRAM access -------------------------------------------------------------------
// internal-resolution pixel
static inline uint16_t& hpx(int x, int y) {
    return vram[((size_t)((unsigned)y & (unsigned)(VH - 1)) << (10 + sh)) | ((unsigned)x & (unsigned)(VW - 1))];
}
// native pixel (top-left sample of its block)
static inline uint16_t& px(int x, int y) { return hpx((int)((unsigned)x << sh), (int)((unsigned)y << sh)); }
// write a whole native pixel block
static inline void px_fill(int x, int y, uint16_t v) {
    int s = 1 << sh;
    for (int j = 0; j < s; j++) {
        uint16_t* row = &hpx((int)((unsigned)x << sh), (int)((unsigned)y << sh) + j);
        for (int i = 0; i < s; i++) row[i] = v;
    }
}

constexpr int SUB = 8;  // sub-pixel bits of vertex positions (internal-resolution pixels)

struct Vertex {
    int32_t x, y;  // internal-resolution position, SUB fractional bits
    int nx, ny;    // native integer position (for the GPU's size limits)
    int r, g, b;
    int u, v;
    float inverse_depth;
};

static uint32_t hd_epoch = 1;  // bumped by VRAM uploads, copies and fills that touch a watched area
// Areas whose content the HD font cache depends on (font pages and CLUTs in use), native pixels.
struct HdWatch { int x0, y0, x1, y1; };
static std::vector<HdWatch> hd_watch;
static void hd_watch_area(int x0, int y0, int x1, int y1) {
    for (const HdWatch& w : hd_watch)
        if (w.x0 <= x0 && w.y0 <= y0 && w.x1 >= x1 && w.y1 >= y1) return;
    if (hd_watch.size() >= 256) hd_watch.clear(), hd_epoch++;  // start over: everything is re-checked
    hd_watch.push_back(HdWatch{x0, y0, x1, y1});
}
static void hd_vram_written(int x, int y, int w, int h) {
    for (const HdWatch& a : hd_watch)
        if (x < a.x1 && x + w > a.x0 && y < a.y1 && y + h > a.y0) { hd_epoch++; return; }
}
static bool hd_menu_images = false;

static bool hd_fonts = false;  // HD redraw of the font sheet (launcher: Letras e HUD = HD)
void gpu_enable_hd_menu_images() { hd_menu_images = hd_fonts = true; }

// Drawing on the graphics card (gpu_hw.cpp): the commands are decoded here as always, and each
// primitive goes to the graphics card instead of the rasterizer below. The native VRAM the
// emulated machine reads back (downloads, 24-bit video, save states) is kept in hw_shadow.
static bool hw_on = false;
static std::vector<uint16_t> hw_shadow;  // native 1024x512
static std::vector<uint16_t> hw_words;   // the upload in progress
static hw::Options hw_options;           // kept to start again after a device reset
// On the graphics card the scale is any whole number (3x, 5x, 6x...); the processor renderer
// works in powers of two (sh). cur_scale() is the one in use.
static int hw_scale = 1;
static inline int cur_scale() { return hw_on ? hw_scale : 1 << sh; }
// native VRAM pixel for the HD font: on the graphics card the font sheets and CLUTs come from
// uploads and copies, which the shadow copy follows
static inline uint16_t npx(int x, int y) { return hw_on ? hw_shadow[((y & 511) << 10) | (x & 1023)] : px(x, y); }

// Everything a primitive needs, captured when it is queued (workers render it later).
struct DrawCtx {
    bool textured, raw, semi, gouraud;
    int semi_mode;
    int tp_x, tp_y, tp_depth;  // texpage base (pixels) and depth 0=4bit 1=8bit 2=15bit
    int clut_x, clut_y;
    bool do_dither;
    bool mask_set, mask_check;
    uint8_t tw_mask_x, tw_mask_y, tw_off_x, tw_off_y;
    int16_t da_x1, da_y1, da_x2, da_y2;
    uint8_t umin, umax, vmin, vmax;  // texture rectangle of the primitive (filter taps stay inside)
    const struct FontGlyph* font;    // HD redraw of a font glyph (see attach_font)
    const struct SpriteHD* sprite;   // HD redraw of a small 4-bit sprite (see attach_sprite)
    uint16_t font_colors[4];         // fill, shadow, outline, background colors from the CLUT
    bool menu_image;
    uint8_t lod;                     // texture level: 0 full detail, 1 2x2 average, 2 4x4 average
};

// Rows of the internal-resolution VRAM are split into bands of 8 lines, dealt round-robin
// to the render workers; a worker only touches its own rows, so every pixel still sees
// its primitives in submission order.
struct Band {
    int id, n;
    bool mine(int y) const { return n == 1 || ((unsigned)(y >> 3) % (unsigned)n) == (unsigned)id; }
};

static const int dither_tab[4][4] = {{-4, 0, -3, 1}, {2, -2, 3, -1}, {-3, 1, -4, 0}, {3, -1, 2, -2}};

bool perspective_textures = false, perspective_colors = false;
bool linear_polygon_textures = false;
bool linear_sprite_textures = false;

static inline uint16_t sample_tex(const DrawCtx& d, int u, int v) {
    u &= 0xFF;
    v &= 0xFF;
    u = (u & ~(d.tw_mask_x * 8)) | ((d.tw_off_x & d.tw_mask_x) * 8);
    v = (v & ~(d.tw_mask_y * 8)) | ((d.tw_off_y & d.tw_mask_y) * 8);
    switch (d.tp_depth) {
    case 0: {
        uint16_t w = px(d.tp_x + (u >> 2), d.tp_y + v);
        int idx = (w >> ((u & 3) * 4)) & 0xF;
        return px(d.clut_x + idx, d.clut_y);
    }
    case 1: {
        uint16_t w = px(d.tp_x + (u >> 1), d.tp_y + v);
        int idx = (w >> ((u & 1) * 8)) & 0xFF;
        return px(d.clut_x + idx, d.clut_y);
    }
    default:
        return px(d.tp_x + u, d.tp_y + v);
    }
}

// ---- HD font ------------------------------------------------------------------------------
// GT1 keeps its menu fonts in one 4-bit texture page, two fonts at once: one in the low two bits
// of each texel, one in the high two. Each two-bit value has a role: 0 fill, 1 shadow, 2 outline,
// 3 background, and the CLUT of each draw picks the font and the colors (white, the grey of a
// selected item, a transparent shadow...). Each glyph is redrawn at the internal resolution:
// every role becomes a smooth shape (the texels enlarged with a cubic curve, softened by a small
// blur and cut at half coverage), one inside the other, so curves and diagonals come out clean
// in the original style. Only the glyph's own rectangle is used, so neighbours never bleed in.
struct FontGlyph {
    uint64_t hash;
    int page_x, page_y, plane, u, v, w, h, z;
    uint32_t epoch;                 // hd_epoch when the hash was last confirmed
    std::vector<uint8_t> coverage;  // (w*z) x (h*z) texels: fill, shadow, outline coverage
    mutable int atlas_x = -1, atlas_y = 0;  // place in the graphics card's glyph atlas
    mutable uint32_t atlas_gen = 0;
};
static std::vector<std::unique_ptr<FontGlyph>> font_glyphs;
struct FontProbe {
    int clut_x, clut_y, page_x, page_y;
    uint32_t epoch;
    int plane;  // -1: not a font CLUT
    uint16_t colors[4];
};
static std::vector<FontProbe> font_probes;

static inline int font_label(int page_x, int page_y, int plane, int u, int v) {
    const uint16_t word = npx(page_x + (u >> 2), page_y + v);
    const int index = (word >> ((u & 3) * 4)) & 15;
    return plane ? index >> 2 : index & 3;
}

static uint64_t font_glyph_hash(int page_x, int page_y, int plane, int u, int v, int w, int h) {
    uint64_t hash = 14695981039346656037ull;
    for (int y = v; y < v + h; ++y)
        for (int x = u; x < u + w; ++x) hash = (hash ^ (uint64_t)font_label(page_x, page_y, plane, x & 255, y & 255)) * 1099511628211ull;
    return hash;
}

static inline float cubic_weight(float t, int i) {  // Catmull-Rom, taps -1..2
    const float t2 = t * t, t3 = t2 * t;
    switch (i) {
    case 0: return (-t3 + 2 * t2 - t) * 0.5f;
    case 1: return (3 * t3 - 5 * t2 + 2) * 0.5f;
    case 2: return (-3 * t3 + 4 * t2 + t) * 0.5f;
    default: return (t3 - t2) * 0.5f;
    }
}

static void build_font_glyph(FontGlyph& g) {
    const int z = g.z, W = g.w * z, H = g.h * z;
    std::vector<uint8_t> labels((size_t)g.w * g.h);
    for (int y = 0; y < g.h; ++y)
        for (int x = 0; x < g.w; ++x)
            labels[(size_t)y * g.w + x] = (uint8_t)font_label(g.page_x, g.page_y, g.plane, (g.u + x) & 255, (g.v + y) & 255);
    const float sigma = 0.32f * z;
    const int radius = std::max(1, (int)std::ceil(3 * sigma));
    std::vector<float> kernel(2 * radius + 1);
    float total = 0;
    for (int i = -radius; i <= radius; ++i) total += kernel[i + radius] = std::exp(-0.5f * i * i / (sigma * sigma));
    for (float& k : kernel) k /= total;
    const float gain = 1.7f * z;  // a narrow anti-aliased edge: smooth but crisp
    std::vector<float> a((size_t)W * H), b((size_t)W * H);
    std::vector<uint8_t> layer[3];
    for (int m = 0; m < 3; ++m) {  // 0: fill, 1: fill and shadow, 2: the whole glyph with its outline
        const auto inside = [&](int x, int y) {
            if (x < 0 || y < 0 || x >= g.w || y >= g.h) return 0.0f;  // outside the glyph: background
            return labels[(size_t)y * g.w + x] <= m ? 1.0f : 0.0f;
        };
        for (int y = 0; y < H; ++y) {
            const float fy = (y + 0.5f) / z - 0.5f;
            const int y0 = (int)std::floor(fy);
            const float ty = fy - y0;
            for (int x = 0; x < W; ++x) {
                const float fx = (x + 0.5f) / z - 0.5f;
                const int x0 = (int)std::floor(fx);
                const float tx = fx - x0;
                float s = 0;
                for (int j = 0; j < 4; ++j) {
                    float row = 0;
                    for (int i = 0; i < 4; ++i) row += inside(x0 - 1 + i, y0 - 1 + j) * cubic_weight(tx, i);
                    s += row * cubic_weight(ty, j);
                }
                a[(size_t)y * W + x] = s;
            }
        }
        for (int y = 0; y < H; ++y)
            for (int x = 0; x < W; ++x) {
                float s = 0;
                for (int i = -radius; i <= radius; ++i) {
                    const int xi = x + i;
                    if (xi >= 0 && xi < W) s += a[(size_t)y * W + xi] * kernel[i + radius];
                }
                b[(size_t)y * W + x] = s;
            }
        layer[m].resize((size_t)W * H);
        for (int y = 0; y < H; ++y)
            for (int x = 0; x < W; ++x) {
                float s = 0;
                for (int i = -radius; i <= radius; ++i) {
                    const int yi = y + i;
                    if (yi >= 0 && yi < H) s += b[(size_t)yi * W + x] * kernel[i + radius];
                }
                layer[m][(size_t)y * W + x] = (uint8_t)std::lround(std::clamp((s - 0.5f) * gain + 0.5f, 0.0f, 1.0f) * 255);
            }
    }
    g.coverage.assign((size_t)W * H * 3, 0);
    for (size_t i = 0; i < (size_t)W * H; ++i) {
        const int fill = layer[0][i], with_shadow = std::max(fill, (int)layer[1][i]);
        g.coverage[i * 3] = (uint8_t)fill;
        g.coverage[i * 3 + 1] = (uint8_t)(with_shadow - fill);
        g.coverage[i * 3 + 2] = (uint8_t)std::max(0, (int)layer[2][i] - with_shadow);
    }
}

// Sprites from a font sheet get the HD redraw. The CLUT tells the fonts apart from other 4-bit
// art: a font CLUT repeats four colors either every four entries (low bits) or in runs of four
// (high bits), with a transparent background.
static void attach_font(DrawCtx& d, int u, int v, int w, int h) {
    const int z = cur_scale();
    // below 4x a texel becomes only 2x2 pixels: too few to redraw a curve, the original reads better
    if (z < 4 || w < 2 || h < 2 || w > 64 || h > 64) return;
    FontProbe* probe = nullptr;
    for (FontProbe& p : font_probes)
        if (p.clut_x == d.clut_x && p.clut_y == d.clut_y && p.page_x == d.tp_x && p.page_y == d.tp_y) { probe = &p; break; }
    if (!probe || probe->epoch != hd_epoch) {
        if (!probe) {
            if (font_probes.size() >= 64) font_probes.clear();
            font_probes.push_back(FontProbe{d.clut_x, d.clut_y, d.tp_x, d.tp_y, 0, -1, {}});
            probe = &font_probes.back();
        }
        hd_watch_area(d.clut_x, d.clut_y, d.clut_x + 16, d.clut_y + 1);
        hd_watch_area(d.tp_x, d.tp_y, d.tp_x + 64, d.tp_y + 256);
        gpu_sync();
        probe->epoch = hd_epoch;
        probe->plane = -1;
        uint16_t clut[16];
        for (int i = 0; i < 16; ++i) clut[i] = npx(d.clut_x + i, d.clut_y);
        bool low = true, high = true;
        for (int i = 0; i < 16; ++i) {
            if (clut[i] != clut[i & 3]) low = false;
            if (clut[i] != clut[i & ~3]) high = false;
        }
        if (low != high) {
            const int plane = high ? 1 : 0;
            for (int k = 0; k < 4; ++k) probe->colors[k] = clut[plane ? k * 4 : k];
            if (probe->colors[3] == 0 && probe->colors[0] != 0) probe->plane = plane;  // transparent background
            if (getenv("GT_FONT_LOG"))
                LOGI("font probe clut=%d,%d tp=%d,%d plane=%d colors=%04x %04x %04x %04x size=%dx%d", d.clut_x, d.clut_y, d.tp_x, d.tp_y,
                     probe->plane, probe->colors[0], probe->colors[1], probe->colors[2], probe->colors[3], w, h);
        }
    }
    if (probe->plane < 0) return;
    // Letters with a black outline (the race HUD: "Lap", the timers, the position) come out
    // better from the sprite redraw, which keeps the outline as its own region; the font redraw
    // is for the plain letters of the menus.
    if (probe->colors[2] != 0 && probe->colors[2] != probe->colors[0] && probe->colors[2] != probe->colors[1]) return;
    FontGlyph* glyph = nullptr;
    for (const auto& g : font_glyphs)
        if (g->u == u && g->v == v && g->w == w && g->h == h && g->z == z && g->plane == probe->plane &&
            g->page_x == d.tp_x && g->page_y == d.tp_y) { glyph = g.get(); break; }
    if (glyph && glyph->epoch != hd_epoch) {
        gpu_sync();
        if (font_glyph_hash(d.tp_x, d.tp_y, probe->plane, u, v, w, h) == glyph->hash) glyph->epoch = hd_epoch;
        else glyph = nullptr;  // the sheet changed under it: a new glyph is made below
    }
    if (!glyph) {
        gpu_sync();  // the render threads are idle: old glyphs may be dropped safely
        if (font_glyphs.size() >= 1024) font_glyphs.clear();
        auto g = std::make_unique<FontGlyph>();
        *g = FontGlyph{font_glyph_hash(d.tp_x, d.tp_y, probe->plane, u, v, w, h), d.tp_x, d.tp_y, probe->plane, u, v, w, h, z, hd_epoch, {}};
        build_font_glyph(*g);
        glyph = g.get();
        font_glyphs.push_back(std::move(g));
        static bool logged = false;
        if (!logged) {
            std::fprintf(stderr, "[I] HD font: glyphs redrawn at %dx\n", z);
            logged = true;
        }
    }
    d.font = glyph;
    std::memcpy(d.font_colors, probe->colors, sizeof d.font_colors);
}

// ---- HD redraw of small sprites (the race HUD: letters, numbers, track map, icons) -----------
// The HUD of a race is made of small 4-bit sprites of a few flat colors (orange fill, black
// outline...). Each one is redrawn at the internal resolution: every color becomes a region
// whose edge is enlarged with the same cubic curve, softening and cut as the HD font, and each
// pixel takes the color of the strongest region, blended over one pixel with the next one. The
// sprite keeps its colors and style, with clean curves and diagonals. Sprites of many colors
// (pictures) are left to xBR. The texels and colors are hashed, so a new picture in the same
// place (the digits of the timer) is redrawn once and then reused.
struct SpriteHD {
    uint64_t hash;
    int w, h, z;
    std::vector<uint8_t> rgba;  // (w*z) x (h*z): straight color and coverage
    mutable int atlas_x = -1, atlas_y = 0;
    mutable uint32_t atlas_gen = 0;
};
static std::vector<std::unique_ptr<SpriteHD>> sprite_cache;
struct SpriteProbe { uint64_t key; uint32_t epoch; const SpriteHD* sprite; };
static std::vector<SpriteProbe> sprite_probes;

static void build_sprite_hd(SpriteHD& g, const uint8_t* labels, const uint16_t* colors) {
    const int z = g.z, w = g.w, h = g.h, W = w * z, H = h * z;
    // Close colors (the shades of an orange fill, the dark pixels the artist used to soften its
    // corners) are one region: the shape comes from the regions, and inside a region the colors
    // of its own texels are blended smoothly, so the shading stays without turning into dots.
    // The transparent color is always a region of its own.
    const auto distance = [](uint16_t a, uint16_t b) {
        int sum = 0;
        for (int k = 0; k < 3; ++k) sum += std::abs(ex5((a >> (5 * k)) & 31) - ex5((b >> (5 * k)) & 31));
        return sum;
    };
    int region_of[16];
    uint16_t region_color[16];
    int regions = 0;
    for (int k = 0; k < 16; ++k) {
        region_of[k] = -1;
        for (int r = 0; r < regions; ++r) {
            const uint16_t c = region_color[r];
            if (c == colors[k] || (c && colors[k] && distance(c, colors[k]) < 100)) { region_of[k] = r; break; }
        }
        if (region_of[k] < 0) {
            region_color[regions] = colors[k];
            region_of[k] = regions++;
        }
    }
    // A color used by few texels (the in-between shades the artist put where the fill meets the
    // outline) has no shape of its own: it joins the closest main color, and still shows through
    // the blending of colors inside that region.
    int count[16] = {};
    for (int i = 0; i < w * h; ++i) count[region_of[labels[i]]]++;
    int opaque = 0;
    for (int r = 0; r < regions; ++r)
        if (region_color[r]) opaque += count[r];
    int merged[16];
    for (int r = 0; r < regions; ++r) merged[r] = r;
    for (int r = 0; r < regions; ++r) {
        if (!region_color[r] || !count[r] || count[r] * 100 >= opaque * 12) continue;
        int best = -1, best_distance = 1 << 30;
        for (int m = 0; m < regions; ++m) {
            if (m == r || !region_color[m] || count[m] * 100 < opaque * 12) continue;
            const int dist = distance(region_color[r], region_color[m]);
            if (dist < best_distance) { best_distance = dist; best = m; }
        }
        if (best >= 0) merged[r] = best;
    }
    // the in-between shades take the shape and also the color of the main color they join: blended
    // in, they showed as dark smudges inside the big digits
    bool minor[16];
    for (int k = 0; k < 16; ++k) {
        minor[k] = merged[region_of[k]] != region_of[k];
        region_of[k] = merged[region_of[k]];
    }
    std::vector<uint8_t> lab((size_t)w * h);
    bool used[16] = {};
    for (int i = 0; i < w * h; ++i) used[lab[i] = (uint8_t)region_of[labels[i]]] = true;
    // The shapes are traced on the regions enlarged first with Scale2x (twice from 6x up): it
    // joins texels that touch only by a corner, so a thin diagonal (the slash of "1/2", the
    // corners of an outline) stays one stroke instead of breaking into dots.
    int s = 1, fw = w, fh = h;
    std::vector<uint8_t> fine = lab;
    for (int pass = 0; pass < (z >= 6 ? 2 : 1); ++pass) {
        std::vector<uint8_t> next((size_t)fw * 2 * fh * 2);
        const auto at = [&](int x, int y) { return fine[(size_t)std::clamp(y, 0, fh - 1) * fw + std::clamp(x, 0, fw - 1)]; };
        for (int y = 0; y < fh; ++y)
            for (int x = 0; x < fw; ++x) {
                const uint8_t E = at(x, y), B = at(x, y - 1), D = at(x - 1, y), F = at(x + 1, y), H = at(x, y + 1);
                uint8_t e0 = E, e1 = E, e2 = E, e3 = E;
                if (B != H && D != F) {
                    if (D == B) e0 = D;
                    if (B == F) e1 = F;
                    if (D == H) e2 = D;
                    if (H == F) e3 = F;
                }
                const size_t row = (size_t)fw * 2;
                next[(size_t)(2 * y) * row + 2 * x] = e0;
                next[(size_t)(2 * y) * row + 2 * x + 1] = e1;
                next[(size_t)(2 * y + 1) * row + 2 * x] = e2;
                next[(size_t)(2 * y + 1) * row + 2 * x + 1] = e3;
            }
        fine.swap(next);
        fw *= 2, fh *= 2, s *= 2;
    }
    const float sigma = 0.32f * z;
    const int radius = std::max(1, (int)std::ceil(3 * sigma));
    std::vector<float> kernel(2 * radius + 1);
    float total = 0;
    for (int i = -radius; i <= radius; ++i) total += kernel[i + radius] = std::exp(-0.5f * i * i / (sigma * sigma));
    for (float& k : kernel) k /= total;
    const float gain = 1.7f * z;
    std::vector<float> field[16], a((size_t)W * H), b((size_t)W * H);
    for (int r = 0; r < regions; ++r) {
        if (!used[r]) continue;
        // outside the sprite its border texels continue (a full box keeps a crisp edge)
        const auto inside = [&](int x, int y) {
            x = std::clamp(x, 0, fw - 1);
            y = std::clamp(y, 0, fh - 1);
            return fine[(size_t)y * fw + x] == r ? 1.0f : 0.0f;
        };
        for (int y = 0; y < H; ++y) {
            const float fy = (y + 0.5f) * s / z - 0.5f;
            const int y0 = (int)std::floor(fy);
            const float ty = fy - y0;
            for (int x = 0; x < W; ++x) {
                const float fx = (x + 0.5f) * s / z - 0.5f;
                const int x0 = (int)std::floor(fx);
                const float tx = fx - x0;
                float sum = 0;
                for (int j = 0; j < 4; ++j) {
                    float row = 0;
                    for (int i = 0; i < 4; ++i) row += inside(x0 - 1 + i, y0 - 1 + j) * cubic_weight(tx, i);
                    sum += row * cubic_weight(ty, j);
                }
                a[(size_t)y * W + x] = sum;
            }
        }
        for (int y = 0; y < H; ++y)
            for (int x = 0; x < W; ++x) {
                float s = 0;
                for (int i = -radius; i <= radius; ++i) s += a[(size_t)y * W + std::clamp(x + i, 0, W - 1)] * kernel[i + radius];
                b[(size_t)y * W + x] = s;
            }
        field[r].resize((size_t)W * H);
        for (int y = 0; y < H; ++y)
            for (int x = 0; x < W; ++x) {
                float s = 0;
                for (int i = -radius; i <= radius; ++i) s += b[(size_t)std::clamp(y + i, 0, H - 1) * W + x] * kernel[i + radius];
                field[r][(size_t)y * W + x] = s;
            }
    }
    g.rgba.assign((size_t)W * H * 4, 0);
    for (size_t i = 0; i < (size_t)W * H; ++i) {
        int first = -1, second = -1;
        for (int r = 0; r < regions; ++r) {
            if (!used[r]) continue;
            if (first < 0 || field[r][i] > field[first][i]) { second = first; first = r; }
            else if (second < 0 || field[r][i] > field[second][i]) second = r;
        }
        if (first < 0) continue;
        // color of a region here: its own texels around, blended by distance (bilinear, then wider)
        const int px_x = (int)(i % (size_t)W), px_y = (int)(i / (size_t)W);
        const float fx = (px_x + 0.5f) / z - 0.5f, fy = (px_y + 0.5f) / z - 0.5f;
        const auto region_rgb = [&](int r, float out[3]) {
            for (int reach = 1; reach <= 2; ++reach) {
                float sum[3] = {0, 0, 0}, weight = 0;
                const int x0 = (int)std::floor(fx), y0 = (int)std::floor(fy);
                for (int y = y0 - reach + 1; y <= y0 + reach; ++y)
                    for (int x = x0 - reach + 1; x <= x0 + reach; ++x) {
                        const int cx = std::clamp(x, 0, w - 1), cy = std::clamp(y, 0, h - 1);
                        const uint8_t k = labels[(size_t)cy * w + cx];
                        if (region_of[k] != r || minor[k]) continue;
                        const float wgt = std::max(0.0f, 1 - std::fabs(fx - x) / reach) * std::max(0.0f, 1 - std::fabs(fy - y) / reach);
                        if (wgt <= 0) continue;
                        for (int c = 0; c < 3; ++c) sum[c] += wgt * ex5((colors[k] >> (5 * c)) & 31);
                        weight += wgt;
                    }
                if (weight > 0) {
                    for (int c = 0; c < 3; ++c) out[c] = sum[c] / weight;
                    return;
                }
            }
            for (int c = 0; c < 3; ++c) out[c] = (float)ex5((region_color[r] >> (5 * c)) & 31);
        };
        // share of the strongest region: a narrow anti-aliased edge between the two strongest
        const float t = second < 0 ? 1.0f : std::clamp(0.5f + (field[first][i] - field[second][i]) * gain * 0.5f, 0.0f, 1.0f);
        const uint16_t c1 = region_color[first], c2 = second < 0 ? c1 : region_color[second];
        uint8_t* o = &g.rgba[i * 4];
        float alpha;
        float rgb[3], rgb1[3], rgb2[3];
        if (c1) region_rgb(first, rgb1);
        if (c2 && second >= 0) region_rgb(second, rgb2);
        else for (int k = 0; k < 3; ++k) rgb2[k] = c1 ? rgb1[k] : 0;
        if (c1 && c2) {
            alpha = 1;
            for (int k = 0; k < 3; ++k) rgb[k] = rgb1[k] * t + rgb2[k] * (1 - t);
        } else if (c1) {
            alpha = t;
            for (int k = 0; k < 3; ++k) rgb[k] = rgb1[k];
        } else if (c2) {
            alpha = 1 - t;
            for (int k = 0; k < 3; ++k) rgb[k] = rgb2[k];
        } else {
            continue;
        }
        for (int k = 0; k < 3; ++k) o[k] = (uint8_t)std::lround(rgb[k]);
        o[3] = (uint8_t)std::lround(alpha * 255);
    }
}

// Sprites redrawn: 4-bit, opaque (no semi-transparency), up to 128 texels, at 3x or more,
// with at most 8 colors (letters, numbers, the track map; not pictures)
static void attach_sprite(DrawCtx& d, int u, int v, int w, int h, int z) {
    if (z < 3 || w < 2 || h < 2 || w > 128 || h > 128 || u + w > 256 || v + h > 256) return;
    const uint64_t key = (uint64_t)u | (uint64_t)v << 8 | (uint64_t)(w - 1) << 16 | (uint64_t)(h - 1) << 23 |
                         (uint64_t)(d.tp_x >> 6) << 30 | (uint64_t)(d.tp_y >> 8) << 34 | (uint64_t)(d.clut_x >> 4) << 35 |
                         (uint64_t)d.clut_y << 41 | (uint64_t)z << 50;
    for (const SpriteProbe& p : sprite_probes)
        if (p.key == key && p.epoch == hd_epoch) { d.sprite = p.sprite; return; }
    hd_watch_area(d.clut_x, d.clut_y, d.clut_x + 16, d.clut_y + 1);
    hd_watch_area(d.tp_x + u / 4, d.tp_y + v, d.tp_x + (u + w + 3) / 4, d.tp_y + v + h);
    gpu_sync();
    uint16_t colors[16];
    int distinct = 0;
    for (int k = 0; k < 16; ++k) colors[k] = npx(d.clut_x + k, d.clut_y);
    std::vector<uint8_t> labels((size_t)w * h);
    bool seen[16] = {};
    uint64_t hash = 14695981039346656037ull;
    for (int y = 0; y < h; ++y)
        for (int x = 0; x < w; ++x) {
            const int tu = u + x;
            const uint16_t word = npx(d.tp_x + (tu >> 2), d.tp_y + v + y);
            const uint8_t k = (uint8_t)((word >> ((tu & 3) * 4)) & 15);
            labels[(size_t)y * w + x] = k;
            if (!seen[k]) { seen[k] = true; distinct++; }
            hash = (hash ^ k) * 1099511628211ull;
        }
    // the colors of the texels used decide too; the same picture in other colors is another sprite
    int colored = 0;
    uint16_t found[16];
    for (int k = 0; k < 16; ++k) {
        if (!seen[k]) continue;
        hash = (hash ^ colors[k]) * 1099511628211ull;
        bool known = false;
        for (int i = 0; i < colored; ++i) known |= found[i] == colors[k];
        if (!known) found[colored++] = colors[k];
    }
    hash = (hash ^ ((uint64_t)w << 32 | (uint64_t)h << 16 | (uint64_t)z)) * 1099511628211ull;
    const SpriteHD* sprite = nullptr;
    if (colored <= 8 && colored >= 2) {
        for (const auto& s : sprite_cache)
            if (s->hash == hash) { sprite = s.get(); break; }
        if (!sprite) {
            if (sprite_cache.size() >= 512) sprite_cache.clear(), sprite_probes.clear();
            auto s = std::make_unique<SpriteHD>();
            s->hash = hash;
            s->w = w;
            s->h = h;
            s->z = z;
            build_sprite_hd(*s, labels.data(), colors);
            sprite = s.get();
            sprite_cache.push_back(std::move(s));
            static bool logged = false;
            if (!logged) {
                LOGI("HD HUD: sprites redrawn at %dx", z);
                logged = true;
            }
        }
    }
    if (sprite_probes.size() >= 1024) sprite_probes.clear();
    sprite_probes.push_back(SpriteProbe{key, hd_epoch, sprite});
    d.sprite = sprite;
}

struct Texel { int r, g, b; uint16_t raw; };  // 8-bit color; raw = center 15-bit texel (flags)

// JINC2 weights for 16x16 sub-texel positions and the 4x4 taps around them (sum 4096)
static int16_t jinc_w[16][16][16];
static struct JincInit {
    JincInit() {
        const double pi = 3.14159265358979, wa = 0.44 * pi, wb = 0.82 * pi;
        for (int fv = 0; fv < 16; fv++)
            for (int fu = 0; fu < 16; fu++) {
                double w[16], sum = 0;
                for (int j = 0; j < 4; j++)
                    for (int i = 0; i < 4; i++) {
                        const double dx = (i - 1) - fu / 16.0, dy = (j - 1) - fv / 16.0;
                        const double d = std::sqrt(dx * dx + dy * dy);
                        w[j * 4 + i] = d < 1e-5 ? wa * wb : std::sin(d * wa) * std::sin(d * wb) / (d * d);
                        sum += w[j * 4 + i];
                    }
                for (int k = 0; k < 16; k++) jinc_w[fv][fu][k] = (int16_t)std::lround(w[k] / sum * 4096);
            }
    }
} jinc_init;

static inline bool usable_texel(uint16_t pixel, uint16_t center) { return pixel && !((pixel ^ center) & 0x8000); }
static inline Texel texel_of(uint16_t p) { return Texel{ex5(p & 31), ex5((p >> 5) & 31), ex5((p >> 10) & 31), p}; }

// At internal resolutions above 1x neighbouring pixels share a texel, so each render thread
// keeps the 4x4 taps of the last texel it filtered. The cache is reset for every primitive,
// because a primitive may have drawn into the texture the next one reads.
static thread_local uint32_t jinc_primitive = 0;
static thread_local struct JincCache {
    uint32_t primitive = ~0u;
    uint64_t key_a = 0, key_b = 0;
    bool usable = false;
    int channel[3][16];
    int lo[3], hi[3];
} jinc_cache;

static bool filter_jinc2(const DrawCtx& d, int u, int v, int fu, int fv, Texel& t) {
    JincCache& c = jinc_cache;
    const uint64_t key_a = (uint64_t)u | (uint64_t)v << 8 | (uint64_t)d.tp_x << 16 | (uint64_t)d.tp_y << 26 |
                           (uint64_t)d.tp_depth << 36 | (uint64_t)d.clut_x << 38 | (uint64_t)d.clut_y << 48;
    const uint64_t key_b = (uint64_t)d.umin | (uint64_t)d.umax << 8 | (uint64_t)d.vmin << 16 | (uint64_t)d.vmax << 24 |
                           (uint64_t)d.tw_mask_x << 32 | (uint64_t)d.tw_mask_y << 40 | (uint64_t)d.tw_off_x << 48 |
                           (uint64_t)d.tw_off_y << 56;
    if (c.primitive != jinc_primitive || c.key_a != key_a || c.key_b != key_b) {
        c.primitive = jinc_primitive;
        c.key_a = key_a;
        c.key_b = key_b;
        c.usable = true;
        uint16_t taps[16];
        for (int j = 0; j < 4 && c.usable; j++)
            for (int i = 0; i < 4; i++) {
                const int tu = std::clamp(u + i - 1, (int)d.umin, (int)d.umax);
                const int tv = std::clamp(v + j - 1, (int)d.vmin, (int)d.vmax);
                const uint16_t pixel = sample_tex(d, tu, tv);
                // index-zero cutouts and the semi-transparency boundary keep their hard edge
                if (!usable_texel(pixel, t.raw)) { c.usable = false; break; }
                taps[j * 4 + i] = pixel;
            }
        if (c.usable)
            for (int ch = 0; ch < 3; ch++) {
                const int shift = ch * 5;
                for (int k = 0; k < 16; k++) c.channel[ch][k] = ex5((taps[k] >> shift) & 31);
                // anti-ringing: the result stays within the 4 nearest texels
                c.lo[ch] = std::min({c.channel[ch][5], c.channel[ch][6], c.channel[ch][9], c.channel[ch][10]});
                c.hi[ch] = std::max({c.channel[ch][5], c.channel[ch][6], c.channel[ch][9], c.channel[ch][10]});
            }
    }
    if (!c.usable) return false;
    const int16_t* w = jinc_w[fv][fu];
    int out[3];
    for (int ch = 0; ch < 3; ch++) {
        const int* value = c.channel[ch];
        int sum = 0;
        for (int k = 0; k < 16; k++) sum += w[k] * value[k];
        out[ch] = std::clamp((sum + 2048) >> 12, c.lo[ch], c.hi[ch]);
    }
    t.r = out[0]; t.g = out[1]; t.b = out[2];
    return true;
}

// Texture levels: the PlayStation has no mipmaps, so a distant road, fence or grandstand shows
// one texel out of several per screen pixel and the picked texel changes every frame (shimmer).
// For 3D primitives whose texels are smaller than a pixel, the texel is replaced by the average
// of its aligned 2x2 or 4x4 block. Cutouts and the semi-transparency bit keep the centre texel.
static thread_local struct MipCache {
    uint32_t primitive = ~0u;
    int u = -1, v = -1, lod = -1;
    uint16_t bit = 0;
    int r = 0, g = 0, b = 0;
} mip_cache;

static Texel fetch_mip(const DrawCtx& d, int u, int v) {
    const uint16_t center = sample_tex(d, u, v);
    Texel t = texel_of(center);
    if (!center) return t;
    const int n = 1 << d.lod;
    const int bu = u & ~(n - 1), bv = v & ~(n - 1);
    const uint16_t bit = center & 0x8000;
    MipCache& c = mip_cache;
    if (c.primitive != jinc_primitive || c.u != bu || c.v != bv || c.lod != d.lod || c.bit != bit) {
        c.primitive = jinc_primitive; c.u = bu; c.v = bv; c.lod = d.lod; c.bit = bit;
        int r = 0, g = 0, b = 0, count = 0;
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++) {
                const uint16_t p = sample_tex(d, std::clamp(bu + i, (int)d.umin, (int)d.umax),
                                              std::clamp(bv + j, (int)d.vmin, (int)d.vmax));
                if (!usable_texel(p, center)) continue;
                r += ex5(p & 31); g += ex5((p >> 5) & 31); b += ex5((p >> 10) & 31);
                count++;
            }
        if (count) { c.r = (r + count / 2) / count; c.g = (g + count / 2) / count; c.b = (b + count / 2) / count; }
        else { c.r = t.r; c.g = t.g; c.b = t.b; }
    }
    t.r = c.r; t.g = c.g; t.b = c.b;
    return t;
}

static Texel fetch_tex(const DrawCtx& d, int u, int v, int fu, int fv) {
    if (d.lod) return fetch_mip(d, u, v);
    const uint16_t center = sample_tex(d, u, v);
    Texel t{ex5(center & 31), ex5((center >> 5) & 31), ex5((center >> 10) & 31), center};
    if (!center || (!fu && !fv)) return t;
    // JINC2 costs about four times bilinear per pixel; at 8x the picture is supersampled anyway,
    // so the extra sharpness disappears in the reduction and bilinear keeps the game at full speed.
    if (!d.menu_image && texture_filter == 2 && sh < 3 && filter_jinc2(d, u, v, fu, fv, t)) return t;
    const uint16_t right = fu ? sample_tex(d, std::min(u + 1, (int)d.umax), v) : center;
    const uint16_t below = fv ? sample_tex(d, u, std::min(v + 1, (int)d.vmax)) : center;
    const uint16_t diagonal = fu && fv ? sample_tex(d, std::min(u + 1, (int)d.umax), std::min(v + 1, (int)d.vmax))
                              : fu ? right : below;
    if (!usable_texel(right, center) || !usable_texel(below, center) || !usable_texel(diagonal, center)) return t;
    const auto channel = [&](int shift) {
        const int top = ex5((center >> shift) & 31) * (16 - fu) + ex5((right >> shift) & 31) * fu;
        const int bottom = ex5((below >> shift) & 31) * (16 - fu) + ex5((diagonal >> shift) & 31) * fu;
        return (top * (16 - fv) + bottom * fv + 128) >> 8;
    };
    t.r = channel(0); t.g = channel(5); t.b = channel(10);
    return t;
}

// x, y: internal-resolution destination; tex: the texel to draw (textured primitives)
static inline void plot_texel(const DrawCtx& d, int x, int y, int r, int g, int b, const Texel& tex) {
    uint16_t& dst = hpx(x, y);
    if (d.mask_check && (dst & 0x8000)) return;
    if (true_color) {
        int R = r, G = g, B = b;
        uint16_t flag = 0;
        bool semi_px = d.semi;
        if (d.textured) {
            const Texel& t = tex;
            if (t.raw == 0) return;
            semi_px = d.semi && (t.raw & 0x8000);
            flag = t.raw & 0x8000;
            R = t.r; G = t.g; B = t.b;
            if (!d.raw) {
                R = std::min(255, R * r >> 7);
                G = std::min(255, G * g >> 7);
                B = std::min(255, B * b >> 7);
            }
        }
        const size_t index = (size_t)(&dst - vram.data());
        if (semi_px) {
            const uint32_t back = precise_color(index, dst);
            const int br = back & 255, bg = (back >> 8) & 255, bb = (back >> 16) & 255;
            switch (d.semi_mode) {
            case 0: R = (br + R) >> 1; G = (bg + G) >> 1; B = (bb + B) >> 1; break;
            case 1: R = std::min(255, br + R); G = std::min(255, bg + G); B = std::min(255, bb + B); break;
            case 2: R = std::max(0, br - R); G = std::max(0, bg - G); B = std::max(0, bb - B); break;
            default: R = std::min(255, br + (R >> 2)); G = std::min(255, bg + (G >> 2)); B = std::min(255, bb + (B >> 2)); break;
            }
        }
        const uint32_t color = (uint32_t)R | (uint32_t)G << 8 | (uint32_t)B << 16;
        hi[index] = color;
        dst = (uint16_t)(pack15(color) | flag | (d.mask_set ? 0x8000 : 0));
        return;
    }
    uint16_t out;
    bool semi_px = d.semi;
    if (d.textured) {
        const Texel& texel = tex;
        const uint16_t t = texel.raw;
        if (t == 0) return;
        semi_px = d.semi && (t & 0x8000);
        int tr = texel.r >> 3, tg = texel.g >> 3, tb = texel.b >> 3;
        if (!d.raw) {
            if (d.do_dither) {
                int dt = dither_tab[(y >> sh) & 3][(x >> sh) & 3];
                int rr = std::clamp(((tr << 3) * r >> 7) + dt, 0, 255);
                int gg = std::clamp(((tg << 3) * g >> 7) + dt, 0, 255);
                int bb = std::clamp(((tb << 3) * b >> 7) + dt, 0, 255);
                tr = rr >> 3; tg = gg >> 3; tb = bb >> 3;
            } else {
                tr = std::min(31, tr * r >> 7);
                tg = std::min(31, tg * g >> 7);
                tb = std::min(31, tb * b >> 7);
            }
        }
        out = (uint16_t)(tr | (tg << 5) | (tb << 10) | (t & 0x8000));
    } else {
        if (d.do_dither) {
            int dt = dither_tab[(y >> sh) & 3][(x >> sh) & 3];
            r = std::clamp(r + dt, 0, 255);
            g = std::clamp(g + dt, 0, 255);
            b = std::clamp(b + dt, 0, 255);
        }
        out = (uint16_t)((r >> 3) | ((g >> 3) << 5) | ((b >> 3) << 10));
    }
    if (semi_px) {
        int br = dst & 31, bg = (dst >> 5) & 31, bb = (dst >> 10) & 31;
        int fr = out & 31, fg = (out >> 5) & 31, fb = (out >> 10) & 31;
        switch (d.semi_mode) {
        case 0: fr = (br + fr) >> 1; fg = (bg + fg) >> 1; fb = (bb + fb) >> 1; break;
        case 1: fr = std::min(31, br + fr); fg = std::min(31, bg + fg); fb = std::min(31, bb + fb); break;
        case 2: fr = std::max(0, br - fr); fg = std::max(0, bg - fg); fb = std::max(0, bb - fb); break;
        default: fr = std::min(31, br + (fr >> 2)); fg = std::min(31, bg + (fg >> 2)); fb = std::min(31, bb + (fb >> 2)); break;
        }
        out = (uint16_t)(fr | (fg << 5) | (fb << 10) | (out & 0x8000));
    }
    if (d.mask_set) out |= 0x8000;
    dst = out;
}

static inline void plot(const DrawCtx& d, int x, int y, int r, int g, int b, int u, int v, int fu = 0, int fv = 0) {
    if (d.mask_check && (hpx(x, y) & 0x8000)) return;
    plot_texel(d, x, y, r, g, b, d.textured ? fetch_tex(d, u, v, fu, fv) : Texel{0, 0, 0, 0});
}

// ---- smooth 2D graphics (letters, HUD, menus) ---------------------------------------------
// Sprites and screen-aligned 2D polygons are drawn 1:1 from their texture, so above 1x their
// staircases are only magnified. This is xBR level 2 (Hyllian's rules, MIT) evaluated at the
// exact position of every internal pixel: each corner of the texel checks its 5x5 neighbourhood
// for an edge at 45 degrees, 2:1 or 1:2, and the part of the texel beyond that edge takes the
// neighbour's color. The edge is anti-aliased over one screen pixel when 24-bit color is on.
// Transparent texels count as a color of their own, so the outline of letters is smoothed too.
struct SmoothCache {
    uint32_t primitive = ~0u;
    int u = -1, v = -1;
    uint16_t center;
    uint8_t rules[4];   // per corner: 1 edge at 45 degrees, 2 edge at 2:1, 4 edge at 1:2
    uint16_t pick[4];   // per corner: the neighbour that takes over beyond the edge
};
// one entry per texture column: the rows of internal pixels that share a texel row hit it again
static thread_local SmoothCache smooth_cache[256];

// xBR's decisions depend only on the texel's neighbourhood, so they are made once per texel
// (d.umax/vmax: last texel a neighbour may come from; taps never read past the graphic)
static const SmoothCache& smooth_rules(const DrawCtx& d, int u, int v) {
    SmoothCache& c = smooth_cache[u & 255];
    if (c.primitive == jinc_primitive && c.u == u && c.v == v) return c;
    c.primitive = jinc_primitive; c.u = u; c.v = v;
    const int umax = std::max((int)d.umin, (int)d.umax), vmax = std::max((int)d.vmin, (int)d.vmax);
    uint16_t n[25];
    const auto tap = [&](int i, int j) {
        return i == 0 && j == 0 ? sample_tex(d, u, v)
            : sample_tex(d, std::clamp(u + i, (int)d.umin, umax), std::clamp(v + j, (int)d.vmin, vmax));
    };
    n[12] = tap(0, 0); n[7] = tap(0, -1); n[11] = tap(-1, 0); n[13] = tap(1, 0); n[17] = tap(0, 1);
    c.center = n[12];
    c.rules[0] = c.rules[1] = c.rules[2] = c.rules[3] = 0;
    // flat area: no corner can have an edge (the usual case, decided from 5 taps)
    if (n[7] == n[12] && n[11] == n[12] && n[13] == n[12] && n[17] == n[12]) return c;
    for (int j = 0; j < 5; j++)
        for (int i = 0; i < 5; i++) {
            const int k = j * 5 + i;
            if (k != 7 && k != 11 && k != 12 && k != 13 && k != 17) n[k] = tap(i - 2, j - 2);
        }
    float y[25], cu[25], cv[25];
    for (int k = 0; k < 25; k++) {
        const uint16_t p = n[k];
        const float r = (p & 31) / 31.f, g = ((p >> 5) & 31) / 31.f, b = ((p >> 10) & 31) / 31.f;
        y[k] = 48.f * (0.299f * r + 0.587f * g + 0.114f * b);
        cu[k] = 7.f * (-0.169f * r - 0.331f * g + 0.499f * b);
        cv[k] = 6.f * (0.499f * r - 0.418f * g - 0.0813f * b);
    }
    // transparent texels count as a color of their own, far from every other
    const auto df = [&](int a, int b) {
        if ((n[a] == 0) != (n[b] == 0)) return 100.f;
        return std::fabs(y[a] - y[b]) + std::fabs(cu[a] - cu[b]) + std::fabs(cv[a] - cv[b]);
    };
    const auto eq = [&](int a, int b) { return df(a, b) < 15.f; };
    for (int corner = 0; corner < 4; corner++) {
        // each corner is handled as the bottom-right corner of a mirrored neighbourhood
        const int sx = corner & 1 ? -1 : 1, sy = corner & 2 ? -1 : 1;
        const auto at = [&](int i, int j) { return (j * sy + 2) * 5 + (i * sx + 2); };
        const int E = 12, F = at(1, 0), H = at(0, 1), I = at(1, 1), B = at(0, -1), D = at(-1, 0);
        const int C = at(1, -1), G = at(-1, 1), F4 = at(2, 0), H5 = at(0, 2), I4 = at(2, 1), I5 = at(1, 2);
        if (eq(E, F) || eq(E, H)) continue;
        if (!((!eq(F, B) && !eq(H, D)) || (eq(E, I) && !eq(F, I4) && !eq(H, I5)) || eq(E, G) || eq(E, C))) continue;
        const float e_side = df(E, C) + df(E, G) + df(I, H5) + df(I, F4) + 4.f * df(H, F);
        const float i_side = df(H, D) + df(H, I5) + df(F, I4) + df(F, B) + 4.f * df(E, I);
        if (!(e_side < i_side)) continue;
        const int P = df(E, F) <= df(E, H) ? F : H;
        if (df(E, P) < smooth_min_contrast) continue;
        uint8_t rules = 1;
        if (smooth_shallow && 2.f * df(F, G) <= df(H, C) && !eq(E, G) && !eq(D, G)) rules |= 2;
        if (smooth_shallow && df(F, G) >= 2.f * df(H, C) && !eq(E, C) && !eq(B, C)) rules |= 4;
        c.rules[corner] = rules;
        c.pick[corner] = n[P];
    }
    return c;
}

// uc, vc: texture position of the pixel. Returns the coverage (0..256) of `second` over `first`.
static int smooth_sample(const DrawCtx& d, float uc, float vc, uint16_t& first, uint16_t& second) {
    const int u = (int)std::floor(uc), v = (int)std::floor(vc);
    const SmoothCache& c = smooth_rules(d, u, v);
    first = second = c.center;
    if (!(c.rules[0] | c.rules[1] | c.rules[2] | c.rules[3])) return 0;
    const float fpx = uc - (float)u, fpy = vc - (float)v;
    const float pixel = smooth_aa / (float)(1 << sh);  // anti-aliased width in texels
    // distance past each edge line of xBR (x+y=1.5, x/2+y=1, 2x+y=2), as a 0..1 ramp one pixel wide
    const auto ramp = [&](float value, float limit, float gradient) {
        return std::clamp((value - limit) / (gradient * pixel) + 0.5f, 0.f, 1.f);
    };
    float best = 0.f;
    for (int corner = 0; corner < 4; corner++) {
        const uint8_t rules = c.rules[corner];
        if (!rules) continue;
        const float x = corner & 1 ? 1.f - fpx : fpx, y = corner & 2 ? 1.f - fpy : fpy;
        float blend = ramp(x + y, 1.5f, 1.41421356f);
        if (rules & 2) blend = std::max(blend, ramp(0.5f * x + y, 1.f, 1.118034f));
        if (rules & 4) blend = std::max(blend, ramp(2.f * x + y, 2.f, 2.236068f));
        if (blend > best) {
            best = blend;
            second = c.pick[corner];
        }
    }
    return (int)std::lround(best * 256.f);
}

static void plot_smooth(const DrawCtx& d, int x, int y, int r, int g, int b, uint16_t first, uint16_t second, int cover) {
    const uint16_t pick = cover >= 128 ? second : first;
    if (!true_color || cover <= 0 || cover >= 256 || d.semi) {
        plot_texel(d, x, y, r, g, b, texel_of(pick));
        return;
    }
    uint16_t& dst = hpx(x, y);
    if (d.mask_check && (dst & 0x8000)) return;
    const size_t index = (size_t)(&dst - vram.data());
    const uint32_t back = precise_color(index, dst);
    const auto shade = [&](uint16_t p, int c[3]) {
        if (!p) {  // transparent texel: the picture behind it
            c[0] = back & 255; c[1] = (back >> 8) & 255; c[2] = (back >> 16) & 255;
            return;
        }
        c[0] = ex5(p & 31); c[1] = ex5((p >> 5) & 31); c[2] = ex5((p >> 10) & 31);
        if (!d.raw) {
            c[0] = std::min(255, c[0] * r >> 7);
            c[1] = std::min(255, c[1] * g >> 7);
            c[2] = std::min(255, c[2] * b >> 7);
        }
    };
    int a[3], o[3];
    shade(first, a);
    shade(second, o);
    const int R = (a[0] * (256 - cover) + o[0] * cover + 128) >> 8;
    const int G = (a[1] * (256 - cover) + o[1] * cover + 128) >> 8;
    const int B = (a[2] * (256 - cover) + o[2] * cover + 128) >> 8;
    const uint16_t flag = (pick ? pick : (first | second)) & 0x8000;
    const uint32_t color = (uint32_t)R | (uint32_t)G << 8 | (uint32_t)B << 16;
    hi[index] = color;
    dst = (uint16_t)(pack15(color) | flag | (d.mask_set ? 0x8000 : 0));
}

static DrawCtx make_ctx(uint32_t op, uint32_t texpage_word, uint32_t clut_word, bool textured) {
    DrawCtx d{};
    d.textured = textured && !tex_disable;
    d.raw = d.textured && (op & 1);
    d.semi = op & 2;
    uint32_t tp = textured ? texpage_word : stat_texpage;
    d.semi_mode = (tp >> 5) & 3;
    d.tp_x = (tp & 0xF) * 64;
    d.tp_y = ((tp >> 4) & 1) * 256;
    d.tp_depth = std::min<int>((tp >> 7) & 3, 2);
    d.clut_x = (clut_word & 0x3F) * 16;
    d.clut_y = (clut_word >> 6) & 0x1FF;
    d.mask_set = mask_set;
    d.mask_check = mask_check;
    d.tw_mask_x = (uint8_t)tw_mask_x; d.tw_mask_y = (uint8_t)tw_mask_y;
    d.tw_off_x = (uint8_t)tw_off_x; d.tw_off_y = (uint8_t)tw_off_y;
    d.da_x1 = (int16_t)da_x1; d.da_y1 = (int16_t)da_y1; d.da_x2 = (int16_t)da_x2; d.da_y2 = (int16_t)da_y2;
    d.umin = d.vmin = 0;
    d.umax = d.vmax = 255;
    return d;
}

// ---- triangles ------------------------------------------------------------------------
static inline int64_t edge(const Vertex& a, const Vertex& b, int64_t x, int64_t y) {
    return (int64_t)(b.x - a.x) * (y - a.y) - (int64_t)(b.y - a.y) * (x - a.x);
}

static inline int ceil_sub(int32_t v) { return (int)((v + (1 << SUB) - 1) >> SUB); }

static void draw_triangle(const DrawCtx& d, Vertex v0, Vertex v1, Vertex v2, Band band) {
    jinc_primitive++;
    int64_t area = edge(v0, v1, v2.x, v2.y);
    if (area == 0) return;
    if (area < 0) { std::swap(v1, v2); area = -area; }
    // sample points are integer internal-resolution coordinates
    int minx = ceil_sub(std::min({v0.x, v1.x, v2.x})), maxx = ceil_sub(std::max({v0.x, v1.x, v2.x}));
    int miny = ceil_sub(std::min({v0.y, v1.y, v2.y})), maxy = ceil_sub(std::max({v0.y, v1.y, v2.y}));
    minx = std::max(minx, d.da_x1 << sh); maxx = std::min(maxx, (d.da_x2 + 1) << sh);
    miny = std::max(miny, d.da_y1 << sh); maxy = std::min(maxy, (d.da_y2 + 1) << sh);
    if (minx >= maxx || miny >= maxy) return;

    // attribute gradients per internal pixel (fixed 16.16)
    const int64_t lim = (int64_t)1 << 40;
    auto grad = [&](int a0, int a1, int a2, int64_t& ddx, int64_t& ddy) {
        int64_t dx1 = v1.x - v0.x, dy1 = v1.y - v0.y, dx2 = v2.x - v0.x, dy2 = v2.y - v0.y;
        int64_t da1 = a1 - a0, da2 = a2 - a0;
        int64_t den = dx1 * dy2 - dx2 * dy1;
        ddx = std::clamp(((da1 * dy2 - da2 * dy1) << (16 + SUB)) / den, -lim, lim);
        ddy = std::clamp(((da2 * dx1 - da1 * dx2) << (16 + SUB)) / den, -lim, lim);
    };
    int64_t rdx = 0, rdy = 0, gdx = 0, gdy = 0, bdx = 0, bdy = 0, udx = 0, udy = 0, vdx = 0, vdy = 0;
    if (d.gouraud) {
        grad(v0.r, v1.r, v2.r, rdx, rdy);
        grad(v0.g, v1.g, v2.g, gdx, gdy);
        grad(v0.b, v1.b, v2.b, bdx, bdy);
    }
    if (d.textured) {
        grad(v0.u, v1.u, v2.u, udx, udy);
        grad(v0.v, v1.v, v2.v, vdx, vdy);
    }
    const bool depth_valid = v0.inverse_depth > 0 && v1.inverse_depth > 0 && v2.inverse_depth > 0;
    const bool correct_uv = depth_valid && d.textured && perspective_textures;
    const bool correct_color = depth_valid && d.gouraud && !d.raw && perspective_colors;
    const int max_u = std::max({v0.u, v1.u, v2.u});
    const int max_v = std::max({v0.v, v1.v, v2.v});
    DrawCtx bounded = d;
    bounded.umin = (uint8_t)std::min({v0.u, v1.u, v2.u});
    bounded.vmin = (uint8_t)std::min({v0.v, v1.v, v2.v});
    bounded.umax = (uint8_t)max_u;
    bounded.vmax = (uint8_t)max_v;
    if (texture_lod && depth_valid && d.textured) {
        // texels per screen pixel, from the triangle's texture area over its screen area
        const double uv_area = std::fabs((double)(v1.u - v0.u) * (v2.v - v0.v) - (double)(v2.u - v0.u) * (v1.v - v0.v));
        const double rho2 = uv_area * (double)(1 << (2 * SUB)) / (double)area;
        bounded.lod = rho2 >= 10.24 ? 2 : rho2 >= 2.56 ? 1 : 0;
    }
    // screen-aligned 2D polygon drawn 1:1 (text and HUD made of polygons)
    const int64_t unit = (int64_t)65536 >> sh;
    const auto near_unit = [&](int64_t a) { return std::llabs(std::llabs(a) - unit) <= unit / 64; };
    const auto near_zero = [&](int64_t a) { return std::llabs(a) <= unit / 64; };
    const bool smooth2d = smooth_sprites && sh > 0 && d.textured && !depth_valid && near_unit(udx) &&
                          near_zero(udy) && near_zero(vdx) && near_unit(vdy);
    DrawCtx edge_ctx = bounded;
    if (smooth2d) {
        // the far UV is usually one past the last texel drawn
        edge_ctx.umax = (uint8_t)std::max<int>(edge_ctx.umin, max_u - 1);
        edge_ctx.vmax = (uint8_t)std::max<int>(edge_ctx.vmin, max_v - 1);
    }
    // top-left rule: an edge is "top" or "left" if ... (with CCW positive area in y-down space)
    auto is_tl = [](const Vertex& a, const Vertex& b) {
        int dy = b.y - a.y, dx = b.x - a.x;
        return dy < 0 || (dy == 0 && dx > 0);
    };
    int bias0 = is_tl(v1, v2) ? 0 : -1;
    int bias1 = is_tl(v2, v0) ? 0 : -1;
    int bias2 = is_tl(v0, v1) ? 0 : -1;
    const int64_t one = 1 << SUB;
    int64_t s0 = -(int64_t)(v2.y - v1.y) * one, s1 = -(int64_t)(v0.y - v2.y) * one, s2 = -(int64_t)(v1.y - v0.y) * one;

    // attribute value at (x, y) = a0 + (ddx * (x - x0) + ddy * (y - y0)), positions in SUB units
    auto start = [&](int a0, int64_t ddx, int64_t ddy, int64_t fx, int64_t fy) {
        return ((int64_t)a0 << 16) + ((ddx * fx + ddy * fy) >> SUB) + 0x8000;
    };
    for (int y = miny; y < maxy; y++) {
        if (!band.mine(y)) continue;
        int64_t sx = (int64_t)minx << SUB, sy = (int64_t)y << SUB;
        int64_t w0 = edge(v1, v2, sx, sy), w1 = edge(v2, v0, sx, sy), w2 = edge(v0, v1, sx, sy);
        // skip the empty span left of the triangle on this row
        int x = minx;
        auto first_inside = [&](int64_t w, int64_t s, int bias) -> int64_t {
            if (w + bias >= 0) return 0;
            if (s <= 0) return INT64_MAX;
            return (-(w + bias) + s - 1) / s;
        };
        int64_t skip = std::max({first_inside(w0, s0, bias0), first_inside(w1, s1, bias1), first_inside(w2, s2, bias2)});
        if (skip >= maxx - minx) continue;
        x += (int)skip;
        w0 += s0 * skip; w1 += s1 * skip; w2 += s2 * skip;
        int64_t fx = ((int64_t)x << SUB) - v0.x, fy = sy - v0.y;
        int64_t ra = 0, ga = 0, ba = 0, ua = 0, va = 0;
        if (d.gouraud) {
            ra = start(v0.r, rdx, rdy, fx, fy);
            ga = start(v0.g, gdx, gdy, fx, fy);
            ba = start(v0.b, bdx, bdy, fx, fy);
        }
        if (d.textured) {
            ua = start(v0.u, udx, udy, fx, fy);
            va = start(v0.v, vdx, vdy, fx, fy);
        }
        for (; x < maxx; x++, w0 += s0, w1 += s1, w2 += s2, ra += rdx, ga += gdx, ba += bdx, ua += udx, va += vdx) {
            if (w0 + bias0 < 0 || w1 + bias1 < 0 || w2 + bias2 < 0) {
                // convex: once inside, leaving means the span is done
                if (x > minx + skip) break;
                continue;
            }
            int r = v0.r, g = v0.g, b = v0.b, u = 0, v = 0;
            if (d.gouraud) {
                r = std::clamp((int)(ra >> 16), 0, 255);
                g = std::clamp((int)(ga >> 16), 0, 255);
                b = std::clamp((int)(ba >> 16), 0, 255);
            }
            if (smooth2d) {
                uint16_t first, second;
                const int cover = smooth_sample(edge_ctx, (float)ua / 65536.f, (float)va / 65536.f, first, second);
                plot_smooth(edge_ctx, x, y, r, g, b, first, second, cover);
                continue;
            }
            if (d.textured) {
                u = std::clamp((int)(ua >> 16), 0, 255);
                v = std::clamp((int)(va >> 16), 0, 255);
            }
            if (correct_uv || correct_color) {
                const float q0 = float(w0) * v0.inverse_depth;
                const float q1 = float(w1) * v1.inverse_depth;
                const float q2 = float(w2) * v2.inverse_depth;
                const float inv = 1.0f / (q0 + q1 + q2);
                const auto attribute = [&](int a, int b, int c) {
                    return std::clamp(int((a * q0 + b * q1 + c * q2) * inv + .5f), 0, 255);
                };
                if (correct_uv) {
                    if (linear_polygon_textures) {
                        // filtered: keep the sub-texel position (16 steps)
                        const float fu = std::clamp((v0.u * q0 + v1.u * q1 + v2.u * q2) * inv, 0.f, 255.f);
                        const float fv = std::clamp((v0.v * q0 + v1.v * q1 + v2.v * q2) * inv, 0.f, 255.f);
                        u = (int)fu;
                        v = (int)fv;
                        const int su = u < max_u ? (int)((fu - u) * 16) : 0;
                        const int sv = v < max_v ? (int)((fv - v) * 16) : 0;
                        if (correct_color) {
                            r = attribute(v0.r, v1.r, v2.r);
                            g = attribute(v0.g, v1.g, v2.g);
                            b = attribute(v0.b, v1.b, v2.b);
                        }
                        plot(bounded, x, y, r, g, b, u, v, su, sv);
                        continue;
                    }
                    u = attribute(v0.u, v1.u, v2.u);
                    v = attribute(v0.v, v1.v, v2.v);
                }
                if (correct_color) {
                    r = attribute(v0.r, v1.r, v2.r);
                    g = attribute(v0.g, v1.g, v2.g);
                    b = attribute(v0.b, v1.b, v2.b);
                }
            }
            if (!correct_uv && linear_polygon_textures && d.textured) {
                // Keep neighbor sampling within the polygon's UV rectangle.
                const auto uf = std::clamp<int64_t>(ua - 0x8000, 0, 255 << 16);
                const auto vf = std::clamp<int64_t>(va - 0x8000, 0, 255 << 16);
                u = (int)(uf >> 16);
                v = (int)(vf >> 16);
                plot(bounded, x, y, r, g, b, u, v, u < max_u ? (uf >> 12) & 15 : 0,
                     v < max_v ? (vf >> 12) & 15 : 0);
            } else {
                plot(bounded, x, y, r, g, b, u, v);
            }
        }
    }
}

// ---- rectangles / lines / fills ---------------------------------------------------------
static void plot_font(const DrawCtx& d, int x, int y, int hx, int hy, int tint_r, int tint_g, int tint_b) {
    uint16_t& dst = hpx(x, y);
    if (d.mask_check && (dst & 0x8000)) return;
    const FontGlyph& f = *d.font;
    const int W = f.w * f.z;
    if (hx < 0 || hy < 0 || hx >= W || hy >= f.h * f.z) return;
    const uint8_t* c = &f.coverage[((size_t)hy * W + hx) * 3];
    int coverage = 0, red = 0, green = 0, blue = 0;
    for (int k = 0; k < 3; ++k) {
        const uint16_t color = d.font_colors[k];
        if (!c[k] || !color) continue;  // 0x0000 is transparent on the PlayStation
        coverage += c[k];
        red += ex5(color & 31) * c[k];
        green += ex5((color >> 5) & 31) * c[k];
        blue += ex5((color >> 10) & 31) * c[k];
    }
    if (!coverage) return;
    coverage = std::min(coverage, 255);
    const size_t index = (size_t)(&dst - vram.data());
    const uint32_t back = true_color ? precise_color(index, dst) : expand15(dst);
    const auto blend = [&](int sum, int tint, unsigned shift) {
        int color = d.raw ? sum : (int)std::min<int64_t>(255 * 255, ((int64_t)sum * tint) >> 7);
        return (color + (int)((back >> shift) & 255) * (255 - coverage) + 127) / 255;
    };
    const uint32_t color = (uint32_t)blend(red, tint_r, 0) | (uint32_t)blend(green, tint_g, 8) << 8 |
                           (uint32_t)blend(blue, tint_b, 16) << 16;
    if (true_color) hi[index] = color;
    dst = (uint16_t)(pack15(color) | (d.mask_set ? 0x8000 : 0));
}

static void plot_sprite(const DrawCtx& d, int x, int y, int hx, int hy, int tint_r, int tint_g, int tint_b) {
    uint16_t& dst = hpx(x, y);
    if (d.mask_check && (dst & 0x8000)) return;
    const SpriteHD& s = *d.sprite;
    const int W = s.w * s.z;
    if (hx < 0 || hy < 0 || hx >= W || hy >= s.h * s.z) return;
    const uint8_t* c = &s.rgba[((size_t)hy * W + hx) * 4];
    const int alpha = c[3];
    if (!alpha) return;
    const size_t index = (size_t)(&dst - vram.data());
    const uint32_t back = true_color ? precise_color(index, dst) : expand15(dst);
    const auto mix = [&](int value, int tint, unsigned shift) {
        const int color = d.raw ? value : std::min(255, value * tint >> 7);
        return (color * alpha + (int)((back >> shift) & 255) * (255 - alpha) + 127) / 255;
    };
    const uint32_t color = (uint32_t)mix(c[0], tint_r, 0) | (uint32_t)mix(c[1], tint_g, 8) << 8 | (uint32_t)mix(c[2], tint_b, 16) << 16;
    if (true_color) hi[index] = color;
    dst = (uint16_t)(pack15(color) | (d.mask_set ? 0x8000 : 0));
}

static void draw_rect(const DrawCtx& d, int x, int y, int w, int h, int r, int g, int b, int u0, int v0, Band band) {
    jinc_primitive++;
    int s = 1 << sh;
    int x0 = std::max(x, (int)d.da_x1) * s, y0 = std::max(y, (int)d.da_y1) * s;
    int x1 = std::min(x + w, d.da_x2 + 1) * s, y1 = std::min(y + h, d.da_y2 + 1) * s;
    DrawCtx dd = d;
    dd.menu_image = hd_menu_images && d.textured && !d.semi &&
                    w >= 64 && h == 240 && u0 + w <= 256 && v0 + h <= 256;
    dd.do_dither = false;  // rectangles are never dithered
    dd.umin = (uint8_t)u0;
    dd.vmin = (uint8_t)v0;
    dd.umax = (uint8_t)std::min(255, u0 + w - 1);
    dd.vmax = (uint8_t)std::min(255, v0 + h - 1);
    if (dd.sprite && (1 << sh) == dd.sprite->z) {
        for (int yy = y0; yy < y1; ++yy) {
            if (!band.mine(yy)) continue;
            for (int xx = x0; xx < x1; ++xx) plot_sprite(dd, xx, yy, xx - x * s, yy - y * s, r, g, b);
        }
        return;
    }
    if (dd.font && (1 << sh) == dd.font->z) {
        for (int yy = y0; yy < y1; ++yy) {
            if (!band.mine(yy)) continue;
            for (int xx = x0; xx < x1; ++xx)
                plot_font(dd, xx, yy, xx - x * s, yy - y * s, r, g, b);
        }
        return;
    }
    if (smooth_sprites && sh > 0 && dd.textured && !dd.menu_image) {
        const float inv = 1.0f / (float)s;
        for (int yy = y0; yy < y1; yy++) {
            if (!band.mine(yy)) continue;
            const float vc = (float)v0 + ((float)(yy - y * s) + 0.5f) * inv;
            for (int xx = x0; xx < x1; xx++) {
                const float uc = (float)u0 + ((float)(xx - x * s) + 0.5f) * inv;
                uint16_t first, second;
                const int cover = smooth_sample(dd, uc, vc, first, second);
                plot_smooth(dd, xx, yy, r, g, b, first, second, cover);
            }
        }
        return;
    }
    for (int yy = y0; yy < y1; yy++) {
        if (!band.mine(yy)) continue;
        const int ty = yy - y * s;
        const int fv = (linear_sprite_textures || dd.menu_image) && dd.textured && (ty >> sh) + 1 < h ? (ty & (s - 1)) * 16 / s : 0;
        for (int xx = x0; xx < x1; xx++) {
            const int tx = xx - x * s;
            const int fu = (linear_sprite_textures || dd.menu_image) && dd.textured && (tx >> sh) + 1 < w ? (tx & (s - 1)) * 16 / s : 0;
            plot(dd, xx, yy, r, g, b, u0 + (tx >> sh), v0 + (ty >> sh), fu, fv);
        }
    }
}

static void draw_line(const DrawCtx& d, Vertex a, Vertex b, Band band) {
    int dx = b.nx - a.nx, dy = b.ny - a.ny;
    if (std::abs(dx) >= 1024 || std::abs(dy) >= 512) return;
    int n = std::max(std::abs(dx), std::abs(dy));
    int s = 1 << sh;
    for (int i = 0; i <= n; i++) {
        int x = n ? a.nx + dx * i / n : a.nx;
        int y = n ? a.ny + dy * i / n : a.ny;
        if (x < d.da_x1 || x > d.da_x2 || y < d.da_y1 || y > d.da_y2) continue;
        int r = a.r, g = a.g, bb = a.b;
        if (d.gouraud && n) {
            r = a.r + (b.r - a.r) * i / n;
            g = a.g + (b.g - a.g) * i / n;
            bb = a.b + (b.b - a.b) * i / n;
        }
        for (int j = 0; j < s; j++) {
            if (!band.mine(y * s + j)) continue;
            for (int k = 0; k < s; k++) plot(d, x * s + k, y * s + j, r, g, bb, 0, 0);
        }
    }
}

static void do_fill(int x, int y, int w, int h, uint16_t col, uint32_t color24, Band band) {
    int s = 1 << sh;
    for (int yy = 0; yy < h * s; yy++) {
        int hy = (y * s + yy) & (VH - 1);
        if (!band.mine(hy)) continue;
        for (int xx = 0; xx < w * s; xx++) {
            uint16_t& pixel = hpx(x * s + xx, hy);
            pixel = col;
            if (true_color) hi[(size_t)(&pixel - vram.data())] = color24;
        }
    }
}

// ---- render queue -------------------------------------------------------------------------
// At internal scales above 1x primitives are queued and rasterized by worker threads while
// the emulated CPU keeps running. The queue is drained (gpu_sync) before anything reads
// VRAM on the emulation thread, and before queuing a primitive whose texture/CLUT area may
// have been written by primitives still in the queue (render-to-texture).
enum JobKind : uint8_t { JOB_TRI, JOB_RECT, JOB_LINE, JOB_FILL, JOB_CONVERT, JOB_COPY };
struct Job {
    JobKind kind;
    DrawCtx d;
    Vertex v[3];  // triangle / line vertices; rect: v[0].nx/ny pos, v[1].nx/ny size, v[0].u/v
    uint32_t* dst;  // JOB_CONVERT: ARGB output (v[0] = internal-res origin, v[1] = size)
    int pitch;      // JOB_COPY: v[0] = src, v[1] = dst, v[2] = size (native, nx/ny)
};

static void do_copy(const Job& j, Band band) {
    int sx = j.v[0].nx, sy = j.v[0].ny, dx = j.v[1].nx, dy = j.v[1].ny, w = j.v[2].nx, h = j.v[2].ny;
    int s = 1 << sh;
    for (int yy = 0; yy < h * s; yy++) {
        if (!band.mine((dy * s + yy) & (VH - 1))) continue;
        for (int xx = 0; xx < w * s; xx++) {
            uint16_t& srcpx = hpx(sx * s + xx, sy * s + yy);
            const uint16_t src = srcpx;
            uint16_t& d = hpx(dx * s + xx, dy * s + yy);
            if (j.d.mask_check && (d & 0x8000)) continue;
            d = src | (j.d.mask_set ? 0x8000 : 0);
            if (true_color) hi[(size_t)(&d - vram.data())] = hi[(size_t)(&srcpx - vram.data())];
        }
    }
}

// 15-bit VRAM pixel -> ARGB8888
static uint32_t rgb_lut[32768];
static struct LutInit {
    LutInit() {
        for (uint32_t p = 0; p < 32768; p++) {
            uint32_t r = (p & 31) << 3, g = ((p >> 5) & 31) << 3, b = ((p >> 10) & 31) << 3;
            r |= r >> 5; g |= g >> 5; b |= b >> 5;
            rgb_lut[p] = 0xFF000000u | (r << 16) | (g << 8) | b;
        }
    }
} lut_init;

static inline uint32_t grade(uint32_t argb) {
    int r = grade_curve[(argb >> 16) & 255], g = grade_curve[(argb >> 8) & 255], b = grade_curve[argb & 255];
    const int luma = (r * 77 + g * 150 + b * 29) >> 8;
    int amount = grade_saturation;
    if (grade_vibrance) {
        // vibrance: muted colors gain more saturation than colors that are already strong
        const int spread = std::max({r, g, b}) - std::min({r, g, b});
        amount += grade_vibrance * (255 - spread) >> 8;
    }
    r = std::clamp(luma + ((r - luma) * amount >> 8), 0, 255);
    g = std::clamp(luma + ((g - luma) * amount >> 8), 0, 255);
    b = std::clamp(luma + ((b - luma) * amount >> 8), 0, 255);
    return 0xFF000000u | (uint32_t)r << 16 | (uint32_t)g << 8 | (uint32_t)b;
}

static inline uint32_t display_color(size_t index, uint16_t pixel) {
    uint32_t argb;
    if (true_color) {
        const uint32_t c = precise_color(index, pixel);
        argb = 0xFF000000u | (c & 255) << 16 | (c & 0xFF00) | (c >> 16 & 255);
    } else {
        argb = rgb_lut[pixel & 0x7FFF];
    }
    return color_grade ? grade(argb) : argb;
}

static void do_convert(const Job& j, Band band) {
    int x0 = j.v[0].nx, y0 = j.v[0].ny, w = j.v[1].nx, h = j.v[1].ny;
    const bool plain = !true_color && !color_grade;
    for (int y = 0; y < h; y++) {
        int vy = (y0 + y) & (VH - 1);
        if (!band.mine(vy)) continue;
        const size_t base = (size_t)vy << (10 + sh);
        const uint16_t* row = &vram[base];
        uint32_t* out = j.dst + (size_t)y * j.pitch;
        if (!plain) {
            for (int x = 0; x < w; x++) {
                const size_t index = base + ((size_t)(x0 + x) & (size_t)(VW - 1));
                out[x] = display_color(index, vram[index]);
            }
            continue;
        }
        if (x0 + w <= VW) {
            row += x0;
            for (int x = 0; x < w; x++) out[x] = rgb_lut[row[x] & 0x7FFF];
        } else {
            for (int x = 0; x < w; x++) out[x] = rgb_lut[row[(x0 + x) & (VW - 1)] & 0x7FFF];
        }
    }
}

static constexpr int kQueueSize = 1 << 14;
static Job queue[kQueueSize];
static std::atomic<uint64_t> q_head{0};  // jobs published
static int n_workers = 0;
struct alignas(64) WorkerState {
    std::atomic<uint64_t> done{0};
    std::thread th;
};
static WorkerState* workers = nullptr;
static std::atomic<bool> workers_quit{false};
static std::mutex q_mutex;
static std::condition_variable q_cv;
static std::atomic<int> q_sleepers{0};
static bool threaded = false;  // queue in use (scale > 1 and workers available)

// Hazard tracking between the emulation thread and the workers: VRAM areas written and read
// by queued jobs since the last sync, in 16x8 native-pixel tiles (8 rows, so a framebuffer
// ending at line 215 does not overlap textures stored from line 216). A job is queued only if
// it reads nothing pending to be written and writes nothing pending to be read; otherwise
// the queue is drained first. Coordinates wrap around VRAM like the hardware does.
struct Rgn { int x0, y0, x1, y1; };  // native, exclusive end
struct TileMap {
    uint64_t bits[64];
    bool any;
    static void norm(Rgn& r) {
        if (r.x1 - r.x0 >= 1024) { r.x0 = 0; r.x1 = 1024; }
        if (r.y1 - r.y0 >= 512) { r.y0 = 0; r.y1 = 512; }
    }
    void mark(Rgn r) {
        norm(r);
        if (r.x1 <= r.x0 || r.y1 <= r.y0) return;
        for (int ty = r.y0 >> 3; ty <= (r.y1 - 1) >> 3; ty++)
            for (int tx = r.x0 >> 4; tx <= (r.x1 - 1) >> 4; tx++) bits[ty & 63] |= 1ull << (tx & 63);
        any = true;
    }
    bool test(Rgn r) const {
        if (!any) return false;
        norm(r);
        if (r.x1 <= r.x0 || r.y1 <= r.y0) return false;
        for (int ty = r.y0 >> 3; ty <= (r.y1 - 1) >> 3; ty++)
            for (int tx = r.x0 >> 4; tx <= (r.x1 - 1) >> 4; tx++)
                if (bits[ty & 63] & (1ull << (tx & 63))) return true;
        return false;
    }
    void clear() { memset(bits, 0, sizeof bits); any = false; }
};
static TileMap pend_write, pend_read;

static void run_job(const Job& j, Band band) {
    switch (j.kind) {
    case JOB_TRI: draw_triangle(j.d, j.v[0], j.v[1], j.v[2], band); break;
    case JOB_RECT:
        draw_rect(j.d, j.v[0].nx, j.v[0].ny, j.v[1].nx, j.v[1].ny, j.v[0].r, j.v[0].g, j.v[0].b, j.v[0].u, j.v[0].v, band);
        break;
    case JOB_LINE: draw_line(j.d, j.v[0], j.v[1], band); break;
    case JOB_FILL: do_fill(j.v[0].nx, j.v[0].ny, j.v[1].nx, j.v[1].ny, (uint16_t)j.v[0].r, (uint32_t)j.v[0].g, band); break;
    case JOB_CONVERT: do_convert(j, band); break;
    case JOB_COPY: do_copy(j, band); break;
    }
}

static void worker_main(int id) {
    WorkerState& me = workers[id];
    Band band{id, n_workers};
    for (;;) {
        uint64_t done = me.done.load(std::memory_order_relaxed);
        uint64_t head = q_head.load(std::memory_order_acquire);
        if (done < head) {
            run_job(queue[done % kQueueSize], band);
            me.done.store(done + 1, std::memory_order_release);
            continue;
        }
        if (workers_quit.load()) return;
        // brief spin, then sleep until new work is published
        bool got = false;
        for (int i = 0; i < 4000 && !got; i++) {
            cpu_relax();
            got = q_head.load(std::memory_order_acquire) > done;
        }
        if (got) continue;
        std::unique_lock<std::mutex> lk(q_mutex);
        q_sleepers++;
        q_cv.wait_for(lk, std::chrono::milliseconds(2),
                      [&] { return q_head.load(std::memory_order_acquire) > done || workers_quit.load(); });
        q_sleepers--;
    }
}

static uint64_t min_done() {
    uint64_t m = UINT64_MAX;
    for (int i = 0; i < n_workers; i++) m = std::min(m, workers[i].done.load(std::memory_order_acquire));
    return m;
}

static void wake_workers() {
    if (q_sleepers.load(std::memory_order_relaxed) > 0) {
        std::lock_guard<std::mutex> lk(q_mutex);
        q_cv.notify_all();
    }
}

// wait until every queued primitive has been rendered
uint64_t g_gpu_stalls = 0;  // syncs that had to wait (profiling)
double g_gpu_wait_s = 0, g_gpu_full_s = 0;
static double wall() { return std::chrono::duration<double>(std::chrono::steady_clock::now().time_since_epoch()).count(); }
uint64_t g_gpu_stall_why[4];  // 0 other, 1 texture hazard, 2 upload, 3 download

static void gpu_sync_why(int why) {
    if (threaded && min_done() < q_head.load(std::memory_order_relaxed)) g_gpu_stall_why[why]++;
    gpu_sync();
}

void gpu_sync() {
    if (!threaded) return;
    uint64_t head = q_head.load(std::memory_order_relaxed);
    if (min_done() < head) {
        g_gpu_stalls++;
        double t = wall();
        wake_workers();
        while (min_done() < head) cpu_relax();
        g_gpu_wait_s += wall() - t;
    }
    pend_write.clear();
    pend_read.clear();
}

static hw::Prim hw_prim(const DrawCtx& d, bool filter) {
    hw::Prim p{};
    p.textured = d.textured;
    p.raw = d.raw;
    p.semi = d.semi;
    p.dither = d.do_dither;
    p.mask_set = d.mask_set;
    p.mask_check = d.mask_check;
    p.filter = filter && d.textured;
    p.semi_mode = d.semi_mode;
    p.depth = d.tp_depth;
    p.tp_x = d.tp_x; p.tp_y = d.tp_y;
    p.clut_x = d.clut_x; p.clut_y = d.clut_y;
    p.tw_mask_x = d.tw_mask_x; p.tw_mask_y = d.tw_mask_y;
    p.tw_off_x = d.tw_off_x; p.tw_off_y = d.tw_off_y;
    p.da_x1 = d.da_x1; p.da_y1 = d.da_y1; p.da_x2 = d.da_x2; p.da_y2 = d.da_y2;
    p.umin = 0; p.umax = 255; p.vmin = 0; p.vmax = 255;
    return p;
}

static void hw_range(int a, int b, int& lo, int& hi) {
    // texture coordinates wrap at 256: a range that crosses the edge uses the whole page
    if (a < 0 || b > 255) { lo = 0; hi = 255; }
    else { lo = a; hi = b; }
}

// GT_HUD_LOG=frame: lists the 2D primitives of that frame (finding the HUD pieces);
// GT_HUD_LOG=+N: the N-th frame drawn by this session (after a loaded state too)
static bool hud_log_now() {
    static const char* at = getenv("GT_HUD_LOG");
    if (!at) return false;
    static const int64_t first = frame_count();
    if (*at == '+') return frame_count() - first == strtoll(at + 1, nullptr, 10);
    return frame_count() == strtoll(at, nullptr, 10);
}

static void hw_job(const Job& j) {
    if (hud_log_now()) {
        const Vertex* v = j.v;
        if (j.kind == JOB_TRI && v[0].inverse_depth <= 0)
            LOGI("hud tri tex=%d depth=%d semi=%d raw=%d clut=%d,%d tp=%d,%d pos=(%d,%d)(%d,%d)(%d,%d) uv=(%d,%d)(%d,%d)(%d,%d)",
                 j.d.textured, j.d.tp_depth, j.d.semi, j.d.raw, j.d.clut_x, j.d.clut_y, j.d.tp_x, j.d.tp_y,
                 v[0].x >> SUB, v[0].y >> SUB, v[1].x >> SUB, v[1].y >> SUB, v[2].x >> SUB, v[2].y >> SUB,
                 v[0].u, v[0].v, v[1].u, v[1].v, v[2].u, v[2].v);
        else if (j.kind == JOB_RECT)
            LOGI("hud rect tex=%d depth=%d semi=%d clut=%d,%d tp=%d,%d pos=%d,%d size=%dx%d uv=%d,%d", j.d.textured,
                 j.d.tp_depth, j.d.semi, j.d.clut_x, j.d.clut_y, j.d.tp_x, j.d.tp_y, v[0].nx, v[0].ny, v[1].nx, v[1].ny,
                 v[0].u, v[0].v);
        else if (j.kind == JOB_LINE)
            LOGI("hud line pos=(%d,%d)-(%d,%d) color=%d,%d,%d", v[0].nx, v[0].ny, v[1].nx, v[1].ny, v[0].r, v[0].g, v[0].b);
    }
    auto vtx = [](const Vertex& v, float w) {
        return hw::Vtx{v.x / (float)(1 << SUB), v.y / (float)(1 << SUB), w, v.r, v.g, v.b, (float)v.u, (float)v.v};
    };
    switch (j.kind) {
    case JOB_TRI: {
        hw::Prim p = hw_prim(j.d, linear_polygon_textures);
        p.round_uv = !p.filter;
        // JINC2 below 8x, as the processor renderer (at 8x the picture is supersampled anyway)
        p.jinc = p.filter && texture_filter == 2 && cur_scale() < 8;
        const int max_u = std::max({j.v[0].u, j.v[1].u, j.v[2].u}), max_v = std::max({j.v[0].v, j.v[1].v, j.v[2].v});
        hw_range(std::min({j.v[0].u, j.v[1].u, j.v[2].u}), max_u, p.umin, p.umax);
        hw_range(std::min({j.v[0].v, j.v[1].v, j.v[2].v}), max_v, p.vmin, p.vmax);
        float w[3] = {1, 1, 1};
        const bool depth = j.v[0].inverse_depth > 0 && j.v[1].inverse_depth > 0 && j.v[2].inverse_depth > 0;
        if ((perspective_textures || perspective_colors) && depth)
            for (int i = 0; i < 3; i++) w[i] = 1.0f / j.v[i].inverse_depth;
        if (texture_lod && depth && p.textured) {
            // texels per screen pixel, from the triangle's texture area over its screen area
            const Vertex &a = j.v[0], &b = j.v[1], &c = j.v[2];
            const double area = std::fabs((double)(b.x - a.x) * (c.y - a.y) - (double)(b.y - a.y) * (c.x - a.x));
            const double uv_area = std::fabs((double)(b.u - a.u) * (c.v - a.v) - (double)(c.u - a.u) * (b.v - a.v));
            if (area > 0) {
                const double rho2 = uv_area * (double)(1 << (2 * SUB)) / area;
                p.lod = rho2 >= 10.24 ? 2 : rho2 >= 2.56 ? 1 : 0;
            }
        }
        if (smooth_sprites && cur_scale() > 1 && p.textured && !depth) {
            // screen-aligned 2D polygon drawn 1:1 (text and HUD made of polygons): smoothed like sprites
            const double x0 = j.v[0].x, y0 = j.v[0].y, x1 = j.v[1].x - x0, y1 = j.v[1].y - y0, x2 = j.v[2].x - x0, y2 = j.v[2].y - y0;
            const double den = x1 * y2 - x2 * y1;
            if (den != 0) {
                const double du1 = j.v[1].u - j.v[0].u, du2 = j.v[2].u - j.v[0].u, dv1 = j.v[1].v - j.v[0].v, dv2 = j.v[2].v - j.v[0].v;
                const double k = (double)(1 << SUB);  // positions are in SUB units
                const double udx = (du1 * y2 - du2 * y1) / den * k, udy = (du2 * x1 - du1 * x2) / den * k;
                const double vdx = (dv1 * y2 - dv2 * y1) / den * k, vdy = (dv2 * x1 - dv1 * x2) / den * k;
                const double unit = 1.0 / cur_scale();
                const auto near_unit = [&](double a) { return std::fabs(std::fabs(a) - unit) <= unit / 64; };
                const auto near_zero = [&](double a) { return std::fabs(a) <= unit / 64; };
                // with the HD HUD, also screen-aligned graphics the game enlarges (the dial of the
                // tachometer, big letters): xBR works in texels, whatever the enlargement
                const auto enlarged = [&](double a) { return std::fabs(a) > unit / 16 && std::fabs(a) <= unit * 1.02; };
                const bool one_to_one = near_unit(udx) && near_unit(vdy);
                const bool magnified = hd_fonts && enlarged(udx) && enlarged(vdy)
                    && std::fabs(udy) <= std::fabs(udx) / 64 && std::fabs(vdx) <= std::fabs(vdy) / 64;
                if ((one_to_one && near_zero(udy) && near_zero(vdx)) || magnified) {
                    p.smooth = true;
                    // the far UV is usually one past the last texel drawn
                    if (p.umax == max_u) p.umax = std::max(p.umin, max_u - 1);
                    if (p.vmax == max_v) p.vmax = std::max(p.vmin, max_v - 1);
                }
            }
        }
        hw::triangle(p, vtx(j.v[0], w[0]), vtx(j.v[1], w[1]), vtx(j.v[2], w[2]));
        break;
    }
    case JOB_RECT: {
        hw::Prim p = hw_prim(j.d, linear_sprite_textures);
        const int u = j.v[0].u, v = j.v[0].v, w = j.v[1].nx, h = j.v[1].ny;
        hw_range(u, u + w - 1, p.umin, p.umax);
        hw_range(v, v + h - 1, p.vmin, p.vmax);
        const SpriteHD* sprite = j.d.sprite;
        if (sprite && sprite->z == cur_scale()) {
            if (sprite->atlas_x < 0 || sprite->atlas_gen != hw::font_generation()) {
                int ax, ay;
                const int W = sprite->w * sprite->z, H = sprite->h * sprite->z;
                if (hw::image_put(W, H, sprite->rgba.data(), ax, ay) || hw::image_put(W, H, sprite->rgba.data(), ax, ay)) {
                    sprite->atlas_x = ax;
                    sprite->atlas_y = ay;
                    sprite->atlas_gen = hw::font_generation();
                } else {
                    sprite = nullptr;
                }
            }
            if (sprite) {
                hw::image_rect(p, j.v[0].nx, j.v[0].ny, w, h, j.v[0].r, j.v[0].g, j.v[0].b, sprite->atlas_x, sprite->atlas_y);
                break;
            }
        }
        const FontGlyph* font = j.d.font;
        if (font && font->z == cur_scale()) {
            if (font->atlas_x < 0 || font->atlas_gen != hw::font_generation()) {
                int ax, ay;
                const int W = font->w * font->z, H = font->h * font->z;
                if (!hw::font_put(W, H, font->coverage.data(), ax, ay) && !hw::font_put(W, H, font->coverage.data(), ax, ay))
                    font = nullptr;
                else {
                    font->atlas_x = ax;
                    font->atlas_y = ay;
                    font->atlas_gen = hw::font_generation();
                }
            }
            if (font) {
                hw::font_rect(p, j.v[0].nx, j.v[0].ny, w, h, j.v[0].r, j.v[0].g, j.v[0].b, font->atlas_x, font->atlas_y,
                              j.d.font_colors);
                break;
            }
        }
        // the full-screen pictures of the menus are smoothed with the HD menus
        const bool menu_image = hd_menu_images && p.textured && !p.semi && w >= 64 && h == 240 && u + w <= 256 && v + h <= 256;
        p.filter = p.textured && (linear_sprite_textures || menu_image);
        p.jinc = p.filter && !menu_image && texture_filter == 2 && cur_scale() < 8;
        p.smooth = smooth_sprites && cur_scale() > 1 && p.textured && !menu_image;
        hw::rect(p, j.v[0].nx, j.v[0].ny, w, h, j.v[0].r, j.v[0].g, j.v[0].b, u, v);
        break;
    }
    case JOB_LINE: {
        hw::Prim p = hw_prim(j.d, false);
        p.smooth_line = hd_fonts;  // HD HUD: the tachometer marks and the like follow their true direction
        hw::line(p, vtx(j.v[0], 1), vtx(j.v[1], 1));
        break;
    }
    case JOB_FILL: {
        hw::fill(j.v[0].nx, j.v[0].ny, j.v[1].nx, j.v[1].ny, (uint32_t)j.v[0].g, (uint16_t)j.v[0].r);
        for (int y = 0; y < j.v[1].ny; y++)
            for (int x = 0; x < j.v[1].nx; x++)
                hw_shadow[(((j.v[0].ny + y) & 511) << 10) | ((j.v[0].nx + x) & 1023)] = (uint16_t)j.v[0].r;
        break;
    }
    case JOB_COPY: {
        hw::copy(j.v[0].nx, j.v[0].ny, j.v[1].nx, j.v[1].ny, j.v[2].nx, j.v[2].ny, j.d.mask_set, j.d.mask_check);
        // the shadow copy follows (font sheets and CLUTs may be moved around this way)
        const int w = j.v[2].nx, h = j.v[2].ny;
        std::vector<uint16_t> tmp((size_t)w * h);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                tmp[(size_t)y * w + x] = hw_shadow[(((j.v[0].ny + y) & 511) << 10) | ((j.v[0].nx + x) & 1023)];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++) {
                uint16_t& d = hw_shadow[(((j.v[1].ny + y) & 511) << 10) | ((j.v[1].nx + x) & 1023)];
                if (!(j.d.mask_check && (d & 0x8000))) d = tmp[(size_t)y * w + x] | (j.d.mask_set ? 0x8000 : 0);
            }
        break;
    }
    default: break;
    }
}

static void submit(const Job& j) {
    if (hw_on) {
        hw_job(j);
        return;
    }
    if (!threaded) {
        run_job(j, Band{0, 1});
        return;
    }
    uint64_t head = q_head.load(std::memory_order_relaxed);
    if (head - min_done() >= kQueueSize) {
        double t = wall();
        wake_workers();
        while (head - min_done() >= kQueueSize) cpu_relax();
        g_gpu_full_s += wall() - t;
    }
    queue[head % kQueueSize] = j;
    q_head.store(head + 1, std::memory_order_release);
    if ((head & 31) == 0) wake_workers();
}

// native area a job writes (for hazard tracking)
static int job_writes(const Job& j, Rgn* out) {
    auto clip = [&](int x0, int y0, int x1, int y1) {
        return Rgn{std::max(x0, (int)j.d.da_x1), std::max(y0, (int)j.d.da_y1), std::min(x1, j.d.da_x2 + 1),
                   std::min(y1, j.d.da_y2 + 1)};
    };
    switch (j.kind) {
    case JOB_TRI:
        // sub-pixel (PGXP) vertices can lie up to 2 native pixels from the integer ones
        out[0] = clip(std::min({j.v[0].nx, j.v[1].nx, j.v[2].nx}) - 2, std::min({j.v[0].ny, j.v[1].ny, j.v[2].ny}) - 2,
                      std::max({j.v[0].nx, j.v[1].nx, j.v[2].nx}) + 2, std::max({j.v[0].ny, j.v[1].ny, j.v[2].ny}) + 2);
        return 1;
    case JOB_LINE:
        out[0] = clip(std::min(j.v[0].nx, j.v[1].nx), std::min(j.v[0].ny, j.v[1].ny), std::max(j.v[0].nx, j.v[1].nx) + 1,
                      std::max(j.v[0].ny, j.v[1].ny) + 1);
        return 1;
    case JOB_RECT:
        out[0] = clip(j.v[0].nx, j.v[0].ny, j.v[0].nx + j.v[1].nx, j.v[0].ny + j.v[1].ny);
        return 1;
    case JOB_FILL:
        out[0] = Rgn{j.v[0].nx, j.v[0].ny, j.v[0].nx + j.v[1].nx, j.v[0].ny + j.v[1].ny};
        return 1;
    case JOB_COPY:
        out[0] = Rgn{j.v[1].nx, j.v[1].ny, j.v[1].nx + j.v[2].nx, j.v[1].ny + j.v[2].ny};
        return 1;
    case JOB_CONVERT: return 0;
    }
    return 0;
}

// texture page and CLUT area a textured primitive reads
static int texture_reads(const DrawCtx& d, int umin, int umax, int vmin, int vmax, Rgn* out) {
    if (!d.textured) return 0;
    int shift = d.tp_depth == 0 ? 2 : d.tp_depth == 1 ? 1 : 0;
    if (d.tw_mask_x || umin < 0 || umax > 255) { umin = 0; umax = 255; }
    if (d.tw_mask_y || vmin < 0 || vmax > 255) { vmin = 0; vmax = 255; }
    out[0] = Rgn{d.tp_x + (umin >> shift), d.tp_y + vmin, d.tp_x + (umax >> shift) + 1, d.tp_y + vmax + 1};
    if (d.tp_depth == 2) return 1;
    out[1] = Rgn{d.clut_x, d.clut_y, d.clut_x + (d.tp_depth == 0 ? 16 : 256), d.clut_y + 1};
    return 2;
}

static void queue_job(const Job& j, const Rgn* reads = nullptr, int nreads = 0) {
    if (threaded) {
        Rgn w[1];
        int nw = job_writes(j, w);
        bool hz = false;
        for (int i = 0; i < nreads && !hz; i++) hz = pend_write.test(reads[i]);  // read after write
        bool raw = hz;
        for (int i = 0; i < nw && !hz; i++) hz = pend_read.test(w[i]);  // write after read
        if (hz) {
            static int logged = 0;
            if (logged < 40 && getenv("GT_HAZARD_LOG")) {
                logged++;
                LOGI("hazard (%s) job %d: write %d,%d-%d,%d read %d,%d-%d,%d", raw ? "RAW" : "WAR", j.kind, nw ? w[0].x0 : 0,
                     nw ? w[0].y0 : 0, nw ? w[0].x1 : 0, nw ? w[0].y1 : 0, nreads ? reads[0].x0 : 0, nreads ? reads[0].y0 : 0,
                     nreads ? reads[0].x1 : 0, nreads ? reads[0].y1 : 0);
            }
            gpu_sync_why(1);
        }
        for (int i = 0; i < nw; i++) pend_write.mark(w[i]);
        for (int i = 0; i < nreads; i++) pend_read.mark(reads[i]);
    }
    submit(j);
}

static void draw_triangle_q(const DrawCtx& d, const Vertex& a, const Vertex& b, const Vertex& c) {
    // the GPU rejects polygons larger than 1023x511 (native)
    if (std::max({a.nx, b.nx, c.nx}) - std::min({a.nx, b.nx, c.nx}) >= 1024 ||
        std::max({a.ny, b.ny, c.ny}) - std::min({a.ny, b.ny, c.ny}) >= 512)
        return;
    Rgn rd[2];
    int nr = texture_reads(d, std::min({a.u, b.u, c.u}), std::max({a.u, b.u, c.u}), std::min({a.v, b.v, c.v}),
                           std::max({a.v, b.v, c.v}), rd);
    Job j;
    j.kind = JOB_TRI;
    j.d = d;
    j.v[0] = a; j.v[1] = b; j.v[2] = c;
    queue_job(j, rd, nr);
}

// ---- command decoding ------------------------------------------------------------------
static inline int sx11(uint32_t v) { return ((int32_t)(v << 21)) >> 21; }

static Vertex read_vertex(const uint32_t* w, uint32_t color, bool precise = false) {
    Vertex v;
    v.nx = sx11(w[0] & 0xFFFF) + off_x;
    v.ny = sx11(w[0] >> 16) + off_y;
    float fx, fy, depth;
    v.inverse_depth = 0;
    if (precise && g_pgxp && pgxp_lookup(w[0], &fx, &fy, &depth)) {
        if (std::isfinite(depth) && depth > 0) v.inverse_depth = 1.0f / depth;
        float k = (float)(cur_scale() << SUB);
        v.x = (int32_t)std::lround((fx - (int16_t)(w[0] & 0xFFFF) + v.nx) * k);
        v.y = (int32_t)std::lround((fy - (int16_t)(w[0] >> 16) + v.ny) * k);
    } else {
        v.x = v.nx * (cur_scale() << SUB);
        v.y = v.ny * (cur_scale() << SUB);
    }
    v.r = color & 0xFF;
    v.g = (color >> 8) & 0xFF;
    v.b = (color >> 16) & 0xFF;
    v.u = v.v = 0;
    return v;
}

static int poly_words(uint32_t op) {
    bool quad = op & 8, tex = op & 4, gour = op & 0x10;
    int n = quad ? 4 : 3;
    return 1 + n * (1 + (tex ? 1 : 0) + (gour ? 1 : 0)) - (gour ? 1 : 0);
}

static void exec_polygon() {
    uint32_t op = cmd[0] >> 24;
    bool quad = op & 8, tex = op & 4, gour = op & 0x10;
    int n = quad ? 4 : 3;
    Vertex v[4];
    uint32_t clut = 0, tpage = 0;
    int i = 0;
    uint32_t color = cmd[0] & 0xFFFFFF;
    for (int k = 0; k < n; k++) {
        if (gour && k > 0) color = cmd[i] & 0xFFFFFF;
        if (k == 0 || gour) i++;
        v[k] = read_vertex(&cmd[i++], color, true);
        if (tex) {
            uint32_t t = cmd[i++];
            v[k].u = t & 0xFF;
            v[k].v = (t >> 8) & 0xFF;
            if (k == 0) clut = t >> 16;
            if (k == 1) tpage = t >> 16;
        }
    }
    DrawCtx d = make_ctx(op, tpage, clut, tex);
    d.gouraud = gour;
    d.do_dither = dither_mode && !true_color && dither && (gour || (d.textured && !d.raw));
    if (tex) {
        // polygon texpage updates the global texpage (bits 0-8, 11)
        stat_texpage = (stat_texpage & ~0x9FFu) | (tpage & 0x9FF);
    }
    if (!gour) for (int k = 1; k < n; k++) { v[k].r = v[0].r; v[k].g = v[0].g; v[k].b = v[0].b; }
    if (d.raw) for (int k = 0; k < n; k++) v[k].r = v[k].g = v[k].b = 128;
    draw_triangle_q(d, v[0], v[1], v[2]);
    if (quad) draw_triangle_q(d, v[1], v[2], v[3]);
}

static void exec_rect() {
    uint32_t op = cmd[0] >> 24;
    bool tex = op & 4;
    int size = (op >> 3) & 3;
    uint32_t color = cmd[0] & 0xFFFFFF;
    int i = 1;
    Vertex p = read_vertex(&cmd[i++], color);
    int u = 0, v = 0;
    uint32_t clut = 0;
    if (tex) {
        uint32_t t = cmd[i++];
        u = t & 0xFF;
        v = (t >> 8) & 0xFF;
        clut = t >> 16;
    }
    int w, h;
    if (size == 0) { w = cmd[i] & 0x3FF; h = (cmd[i] >> 16) & 0x1FF; }
    else if (size == 1) w = h = 1;
    else if (size == 2) w = h = 8;
    else w = h = 16;
    DrawCtx d = make_ctx(op, stat_texpage, clut, tex);
    d.gouraud = false;
    if (hd_fonts && d.textured && !d.semi && d.tp_depth == 0) attach_font(d, u, v, w, h);
    if (hd_fonts && d.textured && !d.semi && d.tp_depth == 0 && !d.font) attach_sprite(d, u, v, w, h, cur_scale());
    Rgn rd[2];
    int nr = texture_reads(d, u, u + w - 1, v, v + h - 1, rd);
    Job j;
    j.kind = JOB_RECT;
    j.d = d;
    j.v[0] = p;
    j.v[0].u = u;
    j.v[0].v = v;
    if (d.raw) j.v[0].r = j.v[0].g = j.v[0].b = 128;
    j.v[1].nx = w;
    j.v[1].ny = h;
    queue_job(j, rd, nr);
}

static void exec_line_segment(const uint32_t* w0, uint32_t c0, const uint32_t* w1, uint32_t c1, uint32_t op) {
    DrawCtx d = make_ctx(op, stat_texpage, 0, false);
    d.gouraud = op & 0x10;
    d.do_dither = dither_mode && !true_color && dither && d.gouraud;
    Job j;
    j.kind = JOB_LINE;
    j.d = d;
    j.v[0] = read_vertex(w0, c0);
    j.v[1] = read_vertex(w1, c1);
    queue_job(j);
}

static void fill_rect() {
    uint32_t c = cmd[0];
    hd_vram_written(cmd[1] & 0x3F0, (cmd[1] >> 16) & 0x1FF, ((cmd[2] & 0x3FF) + 0xF) & ~0xF, (cmd[2] >> 16) & 0x1FF);
    Job j;
    j.kind = JOB_FILL;
    j.d = DrawCtx{};
    j.v[0].nx = cmd[1] & 0x3F0;
    j.v[0].ny = (cmd[1] >> 16) & 0x1FF;
    j.v[1].nx = ((cmd[2] & 0x3FF) + 0xF) & ~0xF;
    j.v[1].ny = (cmd[2] >> 16) & 0x1FF;
    j.v[0].r = (int)(((c >> 3) & 31) | (((c >> 11) & 31) << 5) | (((c >> 19) & 31) << 10));
    j.v[0].g = (int)(c & 0xFFFFFF);
    queue_job(j);
}

uint64_t g_gpu_copies = 0;
static void vram_copy() {
    g_gpu_copies++;
    hd_vram_written(cmd[2] & 0x3FF, (cmd[2] >> 16) & 0x1FF, ((cmd[3] & 0x3FF) - 1) % 1024 + 1, (((cmd[3] >> 16) & 0x1FF) - 1) % 512 + 1);
    Job j;
    j.kind = JOB_COPY;
    j.d = DrawCtx{};
    j.d.mask_set = mask_set;
    j.d.mask_check = mask_check;
    j.v[0].nx = cmd[1] & 0x3FF; j.v[0].ny = (cmd[1] >> 16) & 0x1FF;
    j.v[1].nx = cmd[2] & 0x3FF; j.v[1].ny = (cmd[2] >> 16) & 0x1FF;
    j.v[2].nx = cmd[3] & 0x3FF; j.v[2].ny = (cmd[3] >> 16) & 0x1FF;
    if (!j.v[2].nx) j.v[2].nx = 0x400;
    if (!j.v[2].ny) j.v[2].ny = 0x200;
    if (j.v[0].ny == j.v[1].ny) {
        // source and destination rows are the same: one worker does each row in order
        queue_job(j);
        return;
    }
    Rgn src{j.v[0].nx, j.v[0].ny, j.v[0].nx + j.v[2].nx, j.v[0].ny + j.v[2].ny};
    Rgn dst{j.v[1].nx, j.v[1].ny, j.v[1].nx + j.v[2].nx, j.v[1].ny + j.v[2].ny};
    TileMap t{};
    t.mark(src);
    if (t.test(dst)) {
        // a copy between different but overlapping rows depends on row order: do it here
        gpu_sync();
        run_job(j, Band{0, 1});
        return;
    }
    queue_job(j, &src, 1);
}

static void start_workers() {
    unsigned hc = std::thread::hardware_concurrency();
    n_workers = (int)std::clamp<unsigned>(hc > 2 ? hc - 2 : 1, 1, 12);
    if (const char* e = getenv("GT_GPU_THREADS")) n_workers = std::clamp(atoi(e), 1, 32);
    workers = new WorkerState[n_workers];
    for (int i = 0; i < n_workers; i++) workers[i].th = std::thread(worker_main, i);
    LOGI("GPU: %d render threads", n_workers);
}

static int command_length(uint32_t w) {
    uint32_t op = w >> 24;
    switch (op >> 5) {
    case 1: return poly_words(op);
    case 2: return (op & 8) ? -1 : ((op & 0x10) ? 4 : 3);  // polyline: variable
    case 3: {
        int n = 2;
        if (op & 4) n++;
        if (((op >> 3) & 3) == 0) n++;
        return n;
    }
    case 4: return 4;
    case 5: case 6: return 3;
    default: return op == 0x02 ? 3 : 1;
    }
}

static void exec_command() {
    uint32_t op = cmd[0] >> 24;
    switch (op >> 5) {
    case 1: exec_polygon(); return;
    case 2: {
        bool gour = op & 0x10;
        uint32_t c0 = cmd[0] & 0xFFFFFF, c1 = gour ? cmd[2] & 0xFFFFFF : c0;
        exec_line_segment(&cmd[1], c0, gour ? &cmd[3] : &cmd[2], c1, op);
        return;
    }
    case 3: exec_rect(); return;
    case 4: vram_copy(); return;
    case 5: {
        gpu_sync_why(2);  // uploads are written directly by the emulation thread
        upload.active = true;
        upload.x = cmd[1] & 0x3FF; upload.y = (cmd[1] >> 16) & 0x1FF;
        upload.w = ((cmd[2] & 0xFFFF) - 1) % 1024 + 1; upload.h = (((cmd[2] >> 16) & 0xFFFF) - 1) % 512 + 1;
        upload.cx = upload.cy = 0;
        hd_vram_written(upload.x, upload.y, upload.w, upload.h);
        if (hw_on) hw_words.assign((size_t)upload.w * upload.h, 0);
        return;
    }
    case 6: {
        gpu_sync_why(3);
        download.active = true;
        download.x = cmd[1] & 0x3FF; download.y = (cmd[1] >> 16) & 0x1FF;
        download.w = ((cmd[2] & 0xFFFF) - 1) % 1024 + 1; download.h = (((cmd[2] >> 16) & 0xFFFF) - 1) % 512 + 1;
        download.cx = download.cy = 0;
        if (hw_on) {
            // the graphics card holds the truth: read the area back into the shadow copy
            std::vector<uint16_t> area((size_t)download.w * download.h);
            hw::read(download.x, download.y, download.w, download.h, area.data());
            for (int y = 0; y < download.h; y++)
                for (int x = 0; x < download.w; x++)
                    hw_shadow[(((download.y + y) & 511) << 10) | ((download.x + x) & 1023)] = area[(size_t)y * download.w + x];
        }
        return;
    }
    default: break;
    }
    uint32_t v = cmd[0];
    switch (op) {
    case 0x02: fill_rect(); break;
    case 0x1F: irq_flag = true; irq_raise(IRQ_GPU); break;
    case 0xE1:
        stat_texpage = v & 0x9FF;
        tex_disable = allow_tex_disable && (v & 0x800);
        dither = v & 0x200;
        draw_to_display = v & 0x400;
        break;
    case 0xE2:
        tw_mask_x = v & 31; tw_mask_y = (v >> 5) & 31;
        tw_off_x = (v >> 10) & 31; tw_off_y = (v >> 15) & 31;
        break;
    case 0xE3: da_x1 = v & 0x3FF; da_y1 = (v >> 10) & 0x3FF; break;
    case 0xE4: da_x2 = v & 0x3FF; da_y2 = (v >> 10) & 0x3FF; break;
    case 0xE5: off_x = sx11(v & 0x7FF); off_y = sx11((v >> 11) & 0x7FF); break;
    case 0xE6:
        mask_set = v & 1;
        mask_check = v & 2;
        if ((v & 3) && hw_on) {  // noted once: shows whether the game uses the mask bit at all
            static bool noted = false;
            if (!noted) LOGI("graphics card: the game uses the mask bit (E6=%x)", (unsigned)(v & 3));
            noted = true;
        }
        break;
    default: break;
    }
}

static void upload_word(uint32_t w) {
    if (hw_on) {
        for (int k = 0; k < 2 && upload.active; k++) {
            uint16_t p = (uint16_t)(k ? w >> 16 : w);
            hw_words[(size_t)upload.cy * upload.w + upload.cx] = p;
            hw_shadow[(((upload.y + upload.cy) & 511) << 10) | ((upload.x + upload.cx) & 1023)] = p | (mask_set ? 0x8000 : 0);
            if (++upload.cx >= upload.w) {
                upload.cx = 0;
                if (++upload.cy >= upload.h) upload.active = false;
            }
        }
        if (!upload.active) hw::upload(upload.x, upload.y, upload.w, upload.h, hw_words.data(), mask_set, mask_check);
        return;
    }
    for (int k = 0; k < 2 && upload.active; k++) {
        uint16_t p = (uint16_t)(k ? w >> 16 : w);
        int x = upload.x + upload.cx, y = upload.y + upload.cy;
        if (!(mask_check && (px(x, y) & 0x8000))) px_fill(x, y, p | (mask_set ? 0x8000 : 0));
        if (++upload.cx >= upload.w) {
            upload.cx = 0;
            if (++upload.cy >= upload.h) upload.active = false;
        }
    }
}

void gpu_write_gp0(uint32_t w) {
    if (upload.active) { upload_word(w); return; }
    if (polyline) {
        if ((w & 0xF000F000u) == 0x50005000u && pl.have_prev) { polyline = false; return; }
        if (pl.gour && pl.want_color) { pl.cur_c = w & 0xFFFFFF; pl.want_color = false; return; }
        if (pl.have_prev) exec_line_segment(&pl.prev_v, pl.prev_c, &w, pl.cur_c, pl.op);
        pl.prev_v = w;
        pl.prev_c = pl.cur_c;
        pl.have_prev = true;
        pl.want_color = pl.gour;
        return;
    }
    if (cmd_len == 0) {
        int n = command_length(w);
        uint32_t op = w >> 24;
        if (n < 0) {  // polyline
            polyline = true;
            pl.op = op;
            pl.gour = op & 0x10;
            pl.cur_c = w & 0xFFFFFF;
            pl.have_prev = false;
            pl.want_color = false;
            return;
        }
        (void)op;
        cmd_need = n;
    }
    cmd[cmd_len++] = w;
    if (cmd_len >= cmd_need) {
        exec_command();
        cmd_len = 0;
    }
}

void gpu_write_gp1(uint32_t v) {
    switch (v >> 24) {
    case 0x00:
        cmd_len = 0; polyline = false; upload.active = download.active = false;
        display_disabled = true; dma_dir = 0; irq_flag = false;
        stat_texpage = 0; tex_disable = dither = draw_to_display = false;
        mask_set = mask_check = false;
        tw_mask_x = tw_mask_y = tw_off_x = tw_off_y = 0;
        da_x1 = da_y1 = 0; da_x2 = da_y2 = 0; off_x = off_y = 0;
        disp_x = disp_y = 0; disp_mode = 0;
        break;
    case 0x01: cmd_len = 0; polyline = false; upload.active = false; break;
    case 0x02: irq_flag = false; break;
    case 0x03: display_disabled = v & 1; break;
    case 0x04: dma_dir = v & 3; break;
    case 0x05: disp_x = v & 0x3FE; disp_y = (v >> 10) & 0x1FF; break;
    case 0x06: h_start = v & 0xFFF; h_end = (v >> 12) & 0xFFF; break;
    case 0x07: v_start = v & 0x3FF; v_end = (v >> 10) & 0x3FF; break;
    case 0x08: disp_mode = v & 0xFF; break;
    case 0x09: allow_tex_disable = v & 1; break;
    case 0x10: {
        uint32_t r = 0;
        switch (v & 7) {
        case 2: r = tw_mask_x | (tw_mask_y << 5) | (tw_off_x << 10) | (tw_off_y << 15); break;
        case 3: r = da_x1 | (da_y1 << 10); break;
        case 4: r = da_x2 | (da_y2 << 10); break;
        case 5: r = (off_x & 0x7FF) | ((off_y & 0x7FF) << 11); break;
        case 7: r = 2; break;
        }
        download.active = false;
        extern uint32_t gpu_info_latch;
        gpu_info_latch = r;
        break;
    }
    default: break;
    }
}

uint32_t gpu_info_latch = 0;

uint32_t gpu_read() {
    if (!download.active) return gpu_info_latch;
    uint32_t out = 0;
    for (int k = 0; k < 2 && download.active; k++) {
        const int x = download.x + download.cx, y = download.y + download.cy;
        out |= (uint32_t)(hw_on ? hw_shadow[((y & 511) << 10) | (x & 1023)] : px(x, y)) << (16 * k);
        if (++download.cx >= download.w) {
            download.cx = 0;
            if (++download.cy >= download.h) download.active = false;
        }
    }
    return out;
}

uint32_t gpu_stat() {
    uint32_t s = stat_texpage & 0x7FF;
    if (mask_set) s |= 1u << 11;
    if (mask_check) s |= 1u << 12;
    if (tex_disable) s |= 1u << 15;
    s |= ((disp_mode >> 6) & 1) << 16;   // hres2
    s |= (disp_mode & 3) << 17;          // hres1
    s |= ((disp_mode >> 2) & 1) << 19;   // vres
    s |= ((disp_mode >> 3) & 1) << 20;   // PAL
    s |= ((disp_mode >> 4) & 1) << 21;   // 24-bit
    s |= ((disp_mode >> 5) & 1) << 22;   // interlace
    if (display_disabled) s |= 1u << 23;
    if (irq_flag) s |= 1u << 24;
    s |= 1u << 26;                       // ready for command
    if (download.active) s |= 1u << 27;  // ready to send VRAM to CPU
    s |= 1u << 28;                       // ready for DMA block
    s |= (uint32_t)dma_dir << 29;
    switch (dma_dir) {
    case 1: case 2: s |= 1u << 25; break;
    case 3: if (download.active) s |= 1u << 25; break;
    default: break;
    }
    // odd/even line
    if (!vblank_now) {
        bool interlace = disp_mode & 0x20;
        if (interlace) s |= (uint32_t)(frame_count() & 1) << 31;
        else s |= (uint32_t)(hblank_count(now()) & 1) << 31;
    }
    if (disp_mode & 0x20) s |= (uint32_t)(frame_count() & 1) << 13;
    return s;
}

void gpu_vblank(bool in_vblank) { vblank_now = in_vblank; }

DisplayInfo gpu_display() {
    static const int hres[8] = {256, 320, 512, 640, 368, 368, 368, 368};
    DisplayInfo d;
    int idx = (disp_mode & 3) | ((disp_mode >> 4) & 4);
    d.w = (disp_mode & 0x40) ? 368 : hres[disp_mode & 3];
    (void)idx;
    int lines = v_end - v_start;
    if (lines <= 0 || lines > video_vblank_start() + 16) lines = video_vblank_start();
    d.h = (disp_mode & 0x24) == 0x24 ? lines * 2 : lines;
    d.x = disp_x;
    d.y = disp_y;
    d.rgb24 = disp_mode & 0x10;
    d.enabled = !display_disabled;
    return d;
}

const uint16_t* gpu_vram() { return vram.data(); }

// Convert the displayed 15-bit area (native x, y, w, h) at internal resolution to ARGB,
// on the render threads after all queued drawing. Returns when done.
static hw::Grade hw_grade() { return hw::Grade{color_grade != 0, grade_curve, grade_saturation, grade_vibrance}; }

void gpu_convert_display(uint32_t* dst, int pitch_px, int x, int y, int w, int h) {
    if (hw_on) {
        if (!hw::present_cpu(dst, pitch_px, x, y, w, h, hw_grade()))
            for (int r = 0; r < h * hw_scale; r++) memset(dst + (size_t)r * pitch_px, 0, (size_t)(w * hw_scale) * 4);
        return;
    }
    Job j;
    j.kind = JOB_CONVERT;
    j.v[0].nx = x << sh;
    j.v[0].ny = y << sh;
    j.v[1].nx = w << sh;
    j.v[1].ny = h << sh;
    j.dst = dst;
    j.pitch = pitch_px;
    submit(j);
    gpu_sync();
}
uint16_t gpu_vram_native(int x, int y) { return hw_on ? hw_shadow[((y & 511) << 10) | (x & 1023)] : px(x, y); }

bool gpu_hw_start(SDL_Renderer* renderer, int mode, const std::string& avoid_adapter, std::string& why) {
    if (hw_on) return true;
    gpu_sync();
    hw::Options o;
    o.true_color = true_color;
    o.perspective_textures = perspective_textures;
    o.perspective_colors = perspective_colors;
    o.smooth = smooth_sprites;
    o.avoid_adapter = avoid_adapter;
    o.xbr_contrast = smooth_min_contrast;
    o.xbr_aa = smooth_aa;
    o.xbr_shallow = smooth_shallow;
    if (!hw::start(renderer, 1 << sh, o, mode, why)) return false;
    hw_scale = hw::scale();
    hw_options = o;
    hw_options.avoid_adapter.clear();
    // hand over what VRAM holds now
    hw_shadow.assign((size_t)1024 * 512, 0);
    for (int y = 0; y < 512; y++)
        for (int x = 0; x < 1024; x++) hw_shadow[((size_t)y << 10) | x] = px(x, y);
    hw::upload(0, 0, 1024, 512, hw_shadow.data(), false, false);
    hw_on = true;
    threaded = false;
    // the internal-resolution planes are not used any more
    std::vector<uint16_t>().swap(vram);
    std::vector<uint32_t>().swap(hi);
    return true;
}
bool gpu_hw_active() { return hw_on; }
void gpu_hw_stats(uint64_t out[4]) {
    const hw::Stats s = hw::stats();
    out[0] = s.draws; out[1] = s.flushes; out[2] = s.copies; out[3] = s.readbacks;
}
const char* gpu_hw_adapter() { return hw::adapter(); }
std::string gpu_video_adapter(SDL_Renderer* renderer) { return hw::describe(renderer); }
void gpu_hw_release() { if (hw_on) hw::release(); }

// The renderer's device was reset (driver update or crash, the laptop switched cards...): start
// again on the new device from the shadow copy (what was drawn comes back with the next frame),
// or hand the drawing to the processor.
void gpu_hw_device_reset(SDL_Renderer* renderer, bool to_processor) {
    if (!hw_on) return;
    hw::stop();
    std::string why = "test";
    if (!to_processor && hw::start(renderer, hw_scale, hw_options, 2, why)) {
        hw_scale = hw::scale();
        hw::upload(0, 0, 1024, 512, hw_shadow.data(), false, false);
        LOGW("graphics card reset: drawing again on %s", hw::adapter());
        return;
    }
    LOGW("graphics card reset: cannot draw on it again (%s); the processor draws from now on", why.c_str());
    hw_on = false;
    sh = 0;  // the processor renderer: the largest power of two up to the scale in use
    while (sh < 3 && (2 << sh) <= hw_scale) sh++;
#if defined(__i386__) || defined(__arm__)
    sh = std::min(sh, 1);
#endif
    LOGI("processor recovery: effective resolution %dx", 1 << sh);
    VW = 1024 << sh;
    VH = 512 << sh;
    vram.assign((size_t)VW * VH, 0);
    if (true_color) hi.assign(vram.size(), 0);
    for (int y = 0; y < 512; y++)
        for (int x = 0; x < 1024; x++) px_fill(x, y, hw_shadow[((size_t)y << 10) | x]);
    threaded = sh > 0;
    if (threaded && !workers) start_workers();
}
bool gpu_hw_present(SDL_Texture* target) {
    if (!hw_on) return false;
    const DisplayInfo d = gpu_display();
    if (!d.enabled || d.rgb24) return false;
    return hw::present(target, d.x, d.y, d.w, d.h, hw_grade());
}
int gpu_scale() { return cur_scale(); }

void gpu_set_scale(int scale) {
    if (hw_on) {
        // any whole scale; one the graphics card had no memory for is not tried again in this
        // session (with too little memory for the scale asked, the largest one that fits)
        static int refused = 0;
        int want = std::clamp(scale, 1, 8);
        if (refused && want >= refused) want = refused - 1;
        const int menu_scales[] = {8, 6, 4, 3, 2, 1};
        bool reduced = false;
        for (int t : menu_scales) {
            if (t > want) continue;
            if (t == hw_scale) break;
            if (hw::set_scale(t)) {
                hw_scale = hw::scale();
                sh = 0;
                while (sh < 3 && (2 << sh) <= hw_scale) sh++;
                break;
            }
            reduced = true;
            if (t > hw_scale) refused = t;
            else break;  // the existing allocation is still valid
        }
        if (reduced) LOGI("graphics card: effective resolution %dx", hw_scale);
        return;
    }
    int nsh = 0;
    while (nsh < 3 && (2 << nsh) <= scale) nsh++;
    gpu_sync();
    threaded = nsh > 0;
    if (threaded && !workers) start_workers();
    if (nsh == sh) return;
    // resample the current contents so a change while running keeps the picture
    std::vector<uint16_t> old;
    old.swap(vram);
    int osh = sh;
    sh = nsh;
    VW = 1024 << sh;
    VH = 512 << sh;
    std::vector<uint32_t> old_hi;
    if (true_color) old_hi.swap(hi);
    vram.assign((size_t)VW * VH, 0);
    if (true_color) hi.assign((size_t)VW * VH, 0);
    const bool copy_hi = true_color && old_hi.size() == old.size();
    // Menus (480 lines) and races (240 lines) use different scales, so this runs at every change
    // between them: split the rows over several threads to keep the switch short.
    auto resample = [&](int y0, int y1) {
        for (int y = y0; y < y1; y++) {
            const int oy = osh >= sh ? y << (osh - sh) : y >> (sh - osh);
            const size_t row = (size_t)y << (10 + sh), orow = (size_t)oy << (10 + osh);
            for (int x = 0; x < VW; x++) {
                const int ox = osh >= sh ? x << (osh - sh) : x >> (sh - osh);
                vram[row | x] = old[orow | ox];
                if (copy_hi) hi[row | x] = old_hi[orow | ox];
            }
        }
    };
    const int parts = (int)std::max(1u, std::min(16u, std::thread::hardware_concurrency()));
    std::vector<std::thread> helpers;
    for (int i = 1; i < parts; i++) helpers.emplace_back(resample, VH * i / parts, VH * (i + 1) / parts);
    resample(0, VH / parts);
    for (auto& t : helpers) t.join();
}

void gpu_set_dither(bool on) { dither_mode = on ? 1 : 0; }

void gpu_set_true_color(bool on) {
    if (hw_on) {
        true_color = on;
        hw::set_true_color(on);
        return;
    }
    gpu_sync();
    true_color = on;
    if (on) hi.assign(vram.size(), 0);
    else std::vector<uint32_t>().swap(hi);
}
bool gpu_true_color() { return true_color; }

void gpu_set_texture_filter(int mode) { texture_filter = mode == 2 ? 2 : 1; }
void gpu_set_smooth_sprites(bool on) {
    gpu_sync();
    smooth_sprites = on;
    if (const char* v = getenv("GT_XBR_CONTRAST")) smooth_min_contrast = (float)atof(v);
    if (const char* v = getenv("GT_XBR_AA")) smooth_aa = std::max(0.05f, (float)atof(v));
    if (const char* v = getenv("GT_XBR_SHALLOW")) smooth_shallow = atoi(v) != 0;
}
void gpu_set_texture_lod(bool on) { gpu_sync(); texture_lod = on; }

void gpu_set_color_grade(int mode) {
    gpu_sync();
    color_grade = mode >= 1 && mode <= 2 ? mode : 0;
    grade_saturation = 256;
    grade_vibrance = 0;
    for (int i = 0; i < 256; i++) {
        double x = i / 255.0, y = x;
        if (color_grade == 1) {
            // Vivo: a light S-curve and vibrance; skin and sky gain color, strong colors stay put
            y = x + 0.16 * (x - 0.5) * (1 - std::abs(2 * x - 1)) * 2;
            grade_saturation = 280;
            grade_vibrance = 140;
        } else if (color_grade == 2) {
            // Cinema: filmic contrast with soft shadows and highlights, a little more color
            const double s = x * x * (3 - 2 * x);
            y = 0.03 + 0.95 * (x + 0.6 * (s - x));
            grade_saturation = 292;
        }
        grade_curve[i] = (uint8_t)std::clamp((int)std::lround(y * 255), 0, 255);
    }
}
bool gpu_dither() { return dither_mode != 0; }

void gpu_init() {
    gpu_sync();
    if (hw_on) {
        std::fill(hw_shadow.begin(), hw_shadow.end(), 0);
        hw::upload(0, 0, 1024, 512, hw_shadow.data(), false, false);
    } else {
        std::fill(vram.begin(), vram.end(), 0);
    }
    gpu_write_gp1(0);
}

void gpu_state(StateIO& s) {
    s.section(0x47505501);
    gpu_sync();
    s.io(stat_texpage);
    s.io(tex_disable);
    s.io(allow_tex_disable);
    s.io(dither);
    s.io(draw_to_display);
    s.io(mask_set);
    s.io(mask_check);
    s.io(tw_mask_x);
    s.io(tw_mask_y);
    s.io(tw_off_x);
    s.io(tw_off_y);
    s.io(da_x1);
    s.io(da_y1);
    s.io(da_x2);
    s.io(da_y2);
    s.io(off_x);
    s.io(off_y);
    s.io(display_disabled);
    s.io(dma_dir);
    s.io(disp_x);
    s.io(disp_y);
    s.io(h_start);
    s.io(h_end);
    s.io(v_start);
    s.io(v_end);
    s.io(disp_mode);
    s.io(irq_flag);
    s.io(vblank_now);
    s.io(cmd);
    s.io(cmd_len);
    s.io(cmd_need);
    s.io(polyline);
    s.io(pl);
    s.io(upload);
    s.io(download);
    // VRAM at the internal resolution it was saved with; converted if that differs now
    // (drawing on the graphics card saves the native VRAM: scale 1)
    int saved_sh = hw_on ? 0 : sh;
    s.io(saved_sh);
    if (!s.loading) {
        if (hw_on) {
            hw::read(0, 0, 1024, 512, hw_shadow.data());
            s.vec(hw_shadow);
            return;
        }
        s.vec(vram);
        return;
    }
    std::vector<uint16_t> img;
    s.vec(img);
    if (!s.ok) return;
    if (hw_on) {
        const int ssh = saved_sh;
        for (int y = 0; y < 512; y++)
            for (int x = 0; x < 1024; x++) {
                const size_t si = ((size_t)(y << ssh) << (10 + ssh)) | (size_t)(x << ssh);
                hw_shadow[((size_t)y << 10) | x] = si < img.size() ? img[si] : 0;
            }
        hw::upload(0, 0, 1024, 512, hw_shadow.data(), false, false);
        return;
    }
    if (true_color) std::fill(hi.begin(), hi.end(), 0);  // exact colors are not saved
    if (saved_sh == sh && img.size() == vram.size()) {
        vram.swap(img);
        return;
    }
    int ssh = saved_sh;
    for (int y = 0; y < 512; y++)
        for (int x = 0; x < 1024; x++) {
            size_t si = ((size_t)(y << ssh) << (10 + ssh)) | (size_t)(x << ssh);
            px_fill(x, y, si < img.size() ? img[si] : 0);
        }
}

}  // namespace psx
