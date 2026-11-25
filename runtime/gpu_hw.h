// Drawing on the graphics card (Direct3D 11, on the same device as the SDL renderer and its
// GPU filters). gpu.cpp decodes the PS1 GPU commands as before and hands each primitive here
// instead of rasterizing it on the CPU; VRAM lives in a render target at the internal scale.
#pragma once
#include <cstdint>
#include <string>

struct SDL_Renderer;
struct SDL_Texture;

namespace psx {
namespace hw {

struct Prim {
    bool textured, raw, semi, dither, mask_set, mask_check, filter;
    bool smooth;    // xBR smoothing of 2D graphics
    bool round_uv;  // triangles: texture position rounded to the nearest texel
    int lod;        // distant 3D: 0 full detail, 1 2x2 average, 2 4x4 average
    bool jinc;      // filtered with JINC2 instead of bilinear
    bool smooth_line;  // lines drawn along their true direction (HD HUD)
    int semi_mode;  // 0 B/2+F/2, 1 B+F, 2 B-F, 3 B+F/4
    int depth;      // 0 4-bit, 1 8-bit, 2 15-bit
    int tp_x, tp_y, clut_x, clut_y;
    int tw_mask_x, tw_mask_y, tw_off_x, tw_off_y;
    int da_x1, da_y1, da_x2, da_y2;  // drawing area, native pixels, inclusive
    int umin, umax, vmin, vmax;      // texture rectangle used by the primitive
};

// x, y: sample position at the internal resolution (integer = pixel sample point)
// w: perspective divisor (1 = affine, as on the PS1)
struct Vtx {
    float x, y, w;
    int r, g, b;
    float u, v;
};

struct Options {
    bool true_color = false;
    bool perspective_textures = false;
    bool perspective_colors = false;
    bool smooth = false;  // xBR for 2D graphics (an extra shader)
    float xbr_contrast = 14.f, xbr_aa = .6f;
    bool xbr_shallow = true;
    std::string avoid_adapter;  // automatic mode: a graphics card that crashed the game before
};

// mode: 1 automatic (a real graphics card only), 2 forced (any Direct3D 11 device)
bool start(SDL_Renderer* renderer, int scale, const Options& options, int mode, std::string& why);
bool active();
const char* adapter();
// false: no memory for the new scale on the graphics card; the old scale stays
bool set_scale(int scale);  // any whole scale from 1 to 8 (not only powers of two)
int scale();
// name of the graphics card under an SDL Direct3D 11 renderer ("" otherwise)
std::string describe(SDL_Renderer* renderer);
void set_true_color(bool on);

void triangle(const Prim& p, const Vtx& a, const Vtx& b, const Vtx& c);
void rect(const Prim& p, int x, int y, int w, int h, int r, int g, int b, int u, int v);
void line(const Prim& p, const Vtx& a, const Vtx& b);
void fill(int x, int y, int w, int h, uint32_t rgb24, uint16_t rgb15);
void copy(int sx, int sy, int dx, int dy, int w, int h, bool mask_set, bool mask_check);
// native pixels, row pitch = w
void upload(int x, int y, int w, int h, const uint16_t* data, bool mask_set, bool mask_check);
void read(int x, int y, int w, int h, uint16_t* out);

struct Grade {
    bool on;
    const uint8_t* curve;  // 256 entries
    int saturation, vibrance;  // 8.8 fixed point, as in gpu.cpp
};
// Draws the displayed area (native x, y, w, h) at the internal resolution into an SDL target
// texture of exactly (w*scale) x (h*scale).
bool present(SDL_Texture* target, int x, int y, int w, int h, const Grade& grade);
// The same picture read back into memory (screenshots, CPU filters). ARGB8888.
bool present_cpu(uint32_t* dst, int pitch_px, int x, int y, int w, int h, const Grade& grade);

// HD font glyphs: coverage (fill, shadow, outline) uploaded to an atlas. The generation
// changes when the atlas starts over; glyphs placed in an older one must be uploaded again.
uint32_t font_generation();
bool font_put(int w, int h, const uint8_t* coverage, int& ax, int& ay);
void font_rect(const Prim& p, int x, int y, int w, int h, int r, int g, int b, int ax, int ay, const uint16_t colors[3]);
// HD sprites (race HUD): straight color and coverage, one atlas texel per internal pixel
bool image_put(int w, int h, const uint8_t* rgba, int& ax, int& ay);
void image_rect(const Prim& p, int x, int y, int w, int h, int r, int g, int b, int ax, int ay);

// the graphics card stopped working (device removed); stop() lets everything go
bool lost();
void stop();

// finish queued drawing and hand the device context back to SDL's renderer
void release();

// statistics for --profile
struct Stats { uint64_t draws, flushes, copies, readbacks; };
Stats stats();

}  // namespace hw
}  // namespace psx
