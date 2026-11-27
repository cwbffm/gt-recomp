// Drawing on the graphics card: Direct3D 11, sharing the SDL renderer's device.
//
// VRAM is an R8G8B8A8 render target of (1024*S) x (512*S). The color channels hold the pixel
// (exact 8-bit color at 24-bit, the 5-bit value expanded as (c << 3 | c >> 2) otherwise) and
// alpha holds the mask bit. Primitives sample their textures and CLUTs from a copy of that
// target, refreshed only when a draw reads an area written since the last copy, so the
// emulated machine still sees one native 1024x512 VRAM (the top-left sample of every block).
// Semi-transparency uses dual-source blending: the shader tells the blender, per pixel, how
// much of the new and the old color to keep, so opaque and semi-transparent texels of one
// primitive go in one draw. The mask bit check uses the stencil buffer, rebuilt from alpha
// only when a primitive asks for it.
#include "gpu_hw.h"

#ifdef _WIN32

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <d3d11.h>
#include <d3dcompiler.h>
#include <dxgi.h>

#include <algorithm>
#include <cmath>
#include <cstring>
#include <vector>

#include <SDL.h>
#include "psx.h"

extern "C" void* GT_SDL_D3D11TargetView(SDL_Texture* texture);
extern "C" void GT_SDL_D3D11Restore(SDL_Renderer* renderer);

namespace psx {
namespace hw {
namespace {

template <class T> void rel(T*& p) {
    if (p) {
        p->Release();
        p = nullptr;
    }
}

const char kShader[] = R"HLSL(
cbuffer G : register(b0) {
    float4 rt;    // target width, height, 1/width, 1/height
    int4 cfg;     // (unused), scale, 24-bit color, pass (0 all, 1 opaque texels, 2 semi texels)
    int4 area;    // per pass: origin / mask bit to set
    float4 gr;    // color grading: saturation, vibrance (8.8), on
};
Texture2D<float4> src : register(t0);
Texture2D<uint> up16 : register(t1);
Texture1D<float> curve : register(t2);
Texture2D<float4> atlas : register(t3);

struct VIn {
    float2 pos : POSITION;
    float w : TEXCOORD0;
    float4 col : COLOR0;
    float2 uv : TEXCOORD1;
    uint4 p : TEXCOORD2;
    uint lim : TEXCOORD3;
};
struct VOut {
    float4 pos : SV_Position;
    COLI float4 col : COLOR0;
    UVI float2 uv : TEXCOORD0;
    nointerpolation uint4 p : TEXCOORD1;
    nointerpolation uint lim : TEXCOORD2;
};

VOut vs_main(VIn i) {
    VOut o;
    float2 n = float2((i.pos.x + 0.5) * rt.z * 2.0 - 1.0, 1.0 - (i.pos.y + 0.5) * rt.w * 2.0);
    o.pos = float4(n * i.w, 0.0, i.w);
    o.col = i.col;
    o.uv = i.uv;
    o.p = i.p;
    o.lim = i.lim;
    return o;
}

static const int dith[16] = { -4, 0, -3, 1, 2, -2, 3, -1, -3, 1, -4, 0, 3, -1, 2, -2 };

float3 ex5c(uint c) {
    uint3 q = uint3(c & 31u, (c >> 5) & 31u, (c >> 10) & 31u);
    return (float3)((q << 3) | (q >> 2));
}
uint pack15(float4 t) {
    uint3 c = uint3(t.rgb * 255.0 + 0.5) >> 3;
    return c.r | (c.g << 5) | (c.b << 10) | (t.a > 0.5 ? 0x8000u : 0u);
}
float4 vload(int2 q) {
    // the scale need not be a power of two (3x, 5x, 6x): wrap with a modulo
    int w = 1024 * cfg.y, h = 512 * cfg.y;
    return src.Load(int3(((q.x % w) + w) % w, ((q.y % h) + h) % h, 0));
}
float4 nload(int2 n, int2 sub) {
    return src.Load(int3((n.x & 1023) * cfg.y + sub.x, (n.y & 511) * cfg.y + sub.y, 0));
}

// texel (u, v) of the primitive's texture; for 15-bit textures 'sub' picks the sample inside
// the scaled texel (render-to-texture keeps its detail). Returns the stored color and its word.
float4 texel(uint4 p, int u, int v, int2 sub, out uint raw) {
    u = u & 255;
    v = v & 255;
    int mx = (int)(p.z & 31u), my = (int)((p.z >> 5) & 31u);
    int ox = (int)((p.z >> 10) & 31u), oy = (int)((p.z >> 15) & 31u);
    u = (u & ~(mx * 8)) | ((ox & mx) * 8);
    v = (v & ~(my * 8)) | ((oy & my) * 8);
    int2 tp = int2((int)(p.x & 0xFFFFu), (int)(p.x >> 16));
    int2 cl = int2((int)(p.y & 0xFFFFu), (int)(p.y >> 16));
    uint depth = (p.w >> 3) & 3u;
    float4 t;
    if (depth == 0u) {
        uint w = pack15(nload(tp + int2(u >> 2, v), int2(0, 0)));
        t = nload(cl + int2((int)((w >> ((uint)(u & 3) * 4u)) & 15u), 0), int2(0, 0));
    } else if (depth == 1u) {
        uint w = pack15(nload(tp + int2(u >> 1, v), int2(0, 0)));
        t = nload(cl + int2((int)((w >> ((uint)(u & 1) * 8u)) & 255u), 0), int2(0, 0));
    } else {
        t = nload(tp + int2(u, v), sub);
    }
    raw = pack15(t);
    return t;
}

// bilinear filtering as the processor renderer does it: between the texel and its right, lower
// and diagonal neighbours (inside the primitive's texture rectangle); next to a transparent
// texel, or one with the other semi-transparency bit, the texel is drawn as it is
// JINC2, as gpu.cpp does it: the 4x4 texels around, weighted by distance, the result kept
// within the four nearest (no ringing); false next to a transparent or other-bit texel
bool jinc2(uint4 p, uint lim, float2 uv, uint center, inout float4 c) {
    int2 b = int2(floor(uv));
    float2 fr = uv - (float2)b;
    int2 lo = int2((int)(lim & 255u), (int)((lim >> 16) & 255u));
    int2 hi = int2(max(lo.x, (int)((lim >> 8) & 255u)), max(lo.y, (int)(lim >> 24)));
    const float wa = 0.44 * 3.14159265, wb = 0.82 * 3.14159265;
    float3 acc = float3(0, 0, 0), mn = float3(999, 999, 999), mx = float3(-999, -999, -999);
    float wsum = 0.0;
    bool ok = true;
    [loop] for (int k = 0; k < 16; k++) {
        int i = k & 3, j = k >> 2;
        int2 q = clamp(b + int2(i - 1, j - 1), lo, hi);
        uint r;
        float4 t = texel(p, q.x, q.y, int2(0, 0), r);
        if (r == 0u || ((r ^ center) & 0x8000u) != 0u) ok = false;
        float d = length(float2(i - 1, j - 1) - fr);
        float w = d < 1e-5 ? wa * wb : sin(d * wa) * sin(d * wb) / (d * d);
        float3 v = floor(t.rgb * 255.0 + 0.5);
        acc += w * v;
        wsum += w;
        if ((i == 1 || i == 2) && (j == 1 || j == 2)) {
            mn = min(mn, v);
            mx = max(mx, v);
        }
    }
    if (!ok) return false;
    c.rgb = clamp(floor(acc / wsum + 0.5), mn, mx) / 255.0;
    return true;
}

float4 filtered(uint4 p, uint lim, float2 uv, bool jinc, out uint raw) {
    int2 b = int2(floor(uv));
    float2 fr = uv - (float2)b;
    int2 hi = int2((int)((lim >> 8) & 255u), (int)(lim >> 24));
    uint rc, rr, rb, rd;
    float4 c = texel(p, b.x, b.y, int2(0, 0), rc);
    raw = rc;
    if (rc == 0u) return c;
    if (jinc && any(fr != 0.0) && jinc2(p, lim, uv, rc, c)) return c;
    int2 o = min(b + 1, hi);
    float4 r = texel(p, o.x, b.y, int2(0, 0), rr);
    float4 d = texel(p, b.x, o.y, int2(0, 0), rb);
    float4 g = texel(p, o.x, o.y, int2(0, 0), rd);
    uint bit = rc & 0x8000u;
    if (rr == 0u || rb == 0u || rd == 0u || (rr & 0x8000u) != bit || (rb & 0x8000u) != bit || (rd & 0x8000u) != bit)
        return c;
    float4 top = lerp(c, r, fr.x), bottom = lerp(d, g, fr.x);
    return float4(lerp(top, bottom, fr.y).rgb, c.a);
}

// distant polygons: the average of the texel's 2x2 or 4x4 block (same transparency and bit)
float4 averaged(uint4 p, uint lim, float2 uv, uint lod, out uint raw) {
    int2 at = int2(floor(uv));
    uint center;
    float4 c = texel(p, at.x, at.y, int2(0, 0), center);
    raw = center;
    if (center == 0u) return c;
    int n = 1 << lod;
    int2 lo = int2((int)(lim & 255u), (int)((lim >> 16) & 255u));
    int2 hi = int2((int)((lim >> 8) & 255u), (int)(lim >> 24));
    int2 base = at & ~(n - 1);
    float3 sum = float3(0, 0, 0);
    float count = 0.0;
    [loop] for (int k = 0; k < n * n; k++) {
        int2 q = clamp(base + int2(k % n, k / n), lo, hi);
        uint r;
        float4 t = texel(p, q.x, q.y, int2(0, 0), r);
        if (r != 0u && (r & 0x8000u) == (center & 0x8000u)) {
            sum += floor(t.rgb * 255.0 + 0.5);
            count += 1.0;
        }
    }
    if (count > 0.0) c.rgb = floor(sum / count + 0.5) / 255.0;
    return c;
}

struct POut {
    float4 c : SV_Target0;
    float4 b : SV_Target1;
};

#if XBR
uint traw(uint4 p, int u, int v) {
    uint r;
    texel(p, u, v, int2(0, 0), r);
    return r;
}
float3 yuv15(uint p) {
    float3 c = float3(p & 31u, (p >> 5) & 31u, (p >> 10) & 31u) / 31.0;
    return float3(48.0 * dot(c, float3(0.299, 0.587, 0.114)), 7.0 * dot(c, float3(-0.169, -0.331, 0.499)),
                  6.0 * dot(c, float3(0.499, -0.418, -0.0813)));
}
float dfx(uint a, uint b, float3 ya, float3 yb) {
    float3 d = abs(ya - yb);
    return ((a == 0u) != (b == 0u)) ? 100.0 : d.x + d.y + d.z;
}
float ramp(float value, float limit, float gradient, float pixel) {
    return saturate((value - limit) / (gradient * pixel) + 0.5);
}

// xBR level 2 (Hyllian's rules, MIT), as in gpu.cpp: the texel's 5x5 neighbourhood decides,
// per corner, whether an edge cuts it and which neighbour takes over beyond that edge.
// uc, vc: texture position of the pixel. Returns the coverage of 'second' over 'first'.
float xbr(uint4 p, uint lim, float uc, float vc, float texels_per_pixel, out uint first, out uint second) {
    // (straight-line code: no arrays or loops, which some shader compilers handle badly)
    int u = (int)floor(uc), v = (int)floor(vc);
    int umin = (int)(lim & 255u), vmin = (int)((lim >> 16) & 255u);
    int umax = max(umin, (int)((lim >> 8) & 255u)), vmax = max(vmin, (int)(lim >> 24));
    uint n0 = 0u, n1 = 0u, n2 = 0u, n3 = 0u, n4 = 0u, n5 = 0u, n6 = 0u, n7 = 0u, n8 = 0u, n9 = 0u, n10 = 0u, n11 = 0u, n12 = 0u, n13 = 0u, n14 = 0u, n15 = 0u, n16 = 0u, n17 = 0u, n18 = 0u, n19 = 0u, n20 = 0u, n21 = 0u, n22 = 0u, n23 = 0u, n24 = 0u;
    n12 = traw(p, u, v);
    n7 = traw(p, clamp(u + (0), umin, umax), clamp(v + (-1), vmin, vmax));
    n11 = traw(p, clamp(u + (-1), umin, umax), clamp(v + (0), vmin, vmax));
    n13 = traw(p, clamp(u + (1), umin, umax), clamp(v + (0), vmin, vmax));
    n17 = traw(p, clamp(u + (0), umin, umax), clamp(v + (1), vmin, vmax));
    first = n12;
    second = n12;
    // flat area: no corner can have an edge (the usual case, decided from 5 taps)
    if (n7 == n12 && n11 == n12 && n13 == n12 && n17 == n12) return 0.0;
    n0 = traw(p, clamp(u + (-2), umin, umax), clamp(v + (-2), vmin, vmax));
    n1 = traw(p, clamp(u + (-1), umin, umax), clamp(v + (-2), vmin, vmax));
    n2 = traw(p, clamp(u + (0), umin, umax), clamp(v + (-2), vmin, vmax));
    n3 = traw(p, clamp(u + (1), umin, umax), clamp(v + (-2), vmin, vmax));
    n4 = traw(p, clamp(u + (2), umin, umax), clamp(v + (-2), vmin, vmax));
    n5 = traw(p, clamp(u + (-2), umin, umax), clamp(v + (-1), vmin, vmax));
    n6 = traw(p, clamp(u + (-1), umin, umax), clamp(v + (-1), vmin, vmax));
    n8 = traw(p, clamp(u + (1), umin, umax), clamp(v + (-1), vmin, vmax));
    n9 = traw(p, clamp(u + (2), umin, umax), clamp(v + (-1), vmin, vmax));
    n10 = traw(p, clamp(u + (-2), umin, umax), clamp(v + (0), vmin, vmax));
    n14 = traw(p, clamp(u + (2), umin, umax), clamp(v + (0), vmin, vmax));
    n15 = traw(p, clamp(u + (-2), umin, umax), clamp(v + (1), vmin, vmax));
    n16 = traw(p, clamp(u + (-1), umin, umax), clamp(v + (1), vmin, vmax));
    n18 = traw(p, clamp(u + (1), umin, umax), clamp(v + (1), vmin, vmax));
    n19 = traw(p, clamp(u + (2), umin, umax), clamp(v + (1), vmin, vmax));
    n20 = traw(p, clamp(u + (-2), umin, umax), clamp(v + (2), vmin, vmax));
    n21 = traw(p, clamp(u + (-1), umin, umax), clamp(v + (2), vmin, vmax));
    n22 = traw(p, clamp(u + (0), umin, umax), clamp(v + (2), vmin, vmax));
    n23 = traw(p, clamp(u + (1), umin, umax), clamp(v + (2), vmin, vmax));
    n24 = traw(p, clamp(u + (2), umin, umax), clamp(v + (2), vmin, vmax));
    float3 y0 = yuv15(n0);
    float3 y1 = yuv15(n1);
    float3 y2 = yuv15(n2);
    float3 y3 = yuv15(n3);
    float3 y4 = yuv15(n4);
    float3 y5 = yuv15(n5);
    float3 y6 = yuv15(n6);
    float3 y7 = yuv15(n7);
    float3 y8 = yuv15(n8);
    float3 y9 = yuv15(n9);
    float3 y10 = yuv15(n10);
    float3 y11 = yuv15(n11);
    float3 y12 = yuv15(n12);
    float3 y13 = yuv15(n13);
    float3 y14 = yuv15(n14);
    float3 y15 = yuv15(n15);
    float3 y16 = yuv15(n16);
    float3 y17 = yuv15(n17);
    float3 y18 = yuv15(n18);
    float3 y19 = yuv15(n19);
    float3 y20 = yuv15(n20);
    float3 y21 = yuv15(n21);
    float3 y22 = yuv15(n22);
    float3 y23 = yuv15(n23);
    float3 y24 = yuv15(n24);
    float fpx = uc - u, fpy = vc - v;
    // the anti-aliased edge is one screen pixel wide, whatever the enlargement of the graphic
    float pixel = XBR_AA * texels_per_pixel;
    float best = 0.0;
    {  // corner 0
        float dEF = dfx(n12, n13, y12, y13);
        float dEH = dfx(n12, n17, y12, y17);
        float dFB = dfx(n13, n7, y13, y7);
        float dHD = dfx(n17, n11, y17, y11);
        float dEI = dfx(n12, n18, y12, y18);
        float dFI4 = dfx(n13, n19, y13, y19);
        float dHI5 = dfx(n17, n23, y17, y23);
        float dEG = dfx(n12, n16, y12, y16);
        float dEC = dfx(n12, n8, y12, y8);
        float dIH5 = dfx(n18, n22, y18, y22);
        float dIF4 = dfx(n18, n14, y18, y14);
        float dHF = dfx(n17, n13, y17, y13);
        float dFG = dfx(n13, n16, y13, y16);
        float dHC = dfx(n17, n8, y17, y8);
        float dDG = dfx(n11, n16, y11, y16);
        float dBC = dfx(n7, n8, y7, y8);
        bool skip = dEF < 15.0 || dEH < 15.0;
        skip = skip || !((dFB >= 15.0 && dHD >= 15.0) || (dEI < 15.0 && dFI4 >= 15.0 && dHI5 >= 15.0) || dEG < 15.0 || dEC < 15.0);
        skip = skip || !(dEC + dEG + dIH5 + dIF4 + 4.0 * dHF < dHD + dHI5 + dFI4 + dFB + 4.0 * dEI);
        bool pickF = dEF <= dEH;
        skip = skip || (pickF ? dEF : dEH) < XBR_CONTRAST;
        if (!skip) {
            float x = fpx, yy = fpy;
            float blend = ramp(x + yy, 1.5, 1.41421356, pixel);
            if (XBR_SHALLOW && 2.0 * dFG <= dHC && dEG >= 15.0 && dDG >= 15.0) blend = max(blend, ramp(0.5 * x + yy, 1.0, 1.118034, pixel));
            if (XBR_SHALLOW && dFG >= 2.0 * dHC && dEC >= 15.0 && dBC >= 15.0) blend = max(blend, ramp(2.0 * x + yy, 2.0, 2.236068, pixel));
            if (blend > best) { best = blend; second = pickF ? n13 : n17; }
        }
    }
    {  // corner 1
        float dEF = dfx(n12, n11, y12, y11);
        float dEH = dfx(n12, n17, y12, y17);
        float dFB = dfx(n11, n7, y11, y7);
        float dHD = dfx(n17, n13, y17, y13);
        float dEI = dfx(n12, n16, y12, y16);
        float dFI4 = dfx(n11, n15, y11, y15);
        float dHI5 = dfx(n17, n21, y17, y21);
        float dEG = dfx(n12, n18, y12, y18);
        float dEC = dfx(n12, n6, y12, y6);
        float dIH5 = dfx(n16, n22, y16, y22);
        float dIF4 = dfx(n16, n10, y16, y10);
        float dHF = dfx(n17, n11, y17, y11);
        float dFG = dfx(n11, n18, y11, y18);
        float dHC = dfx(n17, n6, y17, y6);
        float dDG = dfx(n13, n18, y13, y18);
        float dBC = dfx(n7, n6, y7, y6);
        bool skip = dEF < 15.0 || dEH < 15.0;
        skip = skip || !((dFB >= 15.0 && dHD >= 15.0) || (dEI < 15.0 && dFI4 >= 15.0 && dHI5 >= 15.0) || dEG < 15.0 || dEC < 15.0);
        skip = skip || !(dEC + dEG + dIH5 + dIF4 + 4.0 * dHF < dHD + dHI5 + dFI4 + dFB + 4.0 * dEI);
        bool pickF = dEF <= dEH;
        skip = skip || (pickF ? dEF : dEH) < XBR_CONTRAST;
        if (!skip) {
            float x = 1.0 - fpx, yy = fpy;
            float blend = ramp(x + yy, 1.5, 1.41421356, pixel);
            if (XBR_SHALLOW && 2.0 * dFG <= dHC && dEG >= 15.0 && dDG >= 15.0) blend = max(blend, ramp(0.5 * x + yy, 1.0, 1.118034, pixel));
            if (XBR_SHALLOW && dFG >= 2.0 * dHC && dEC >= 15.0 && dBC >= 15.0) blend = max(blend, ramp(2.0 * x + yy, 2.0, 2.236068, pixel));
            if (blend > best) { best = blend; second = pickF ? n11 : n17; }
        }
    }
    {  // corner 2
        float dEF = dfx(n12, n13, y12, y13);
        float dEH = dfx(n12, n7, y12, y7);
        float dFB = dfx(n13, n17, y13, y17);
        float dHD = dfx(n7, n11, y7, y11);
        float dEI = dfx(n12, n8, y12, y8);
        float dFI4 = dfx(n13, n9, y13, y9);
        float dHI5 = dfx(n7, n3, y7, y3);
        float dEG = dfx(n12, n6, y12, y6);
        float dEC = dfx(n12, n18, y12, y18);
        float dIH5 = dfx(n8, n2, y8, y2);
        float dIF4 = dfx(n8, n14, y8, y14);
        float dHF = dfx(n7, n13, y7, y13);
        float dFG = dfx(n13, n6, y13, y6);
        float dHC = dfx(n7, n18, y7, y18);
        float dDG = dfx(n11, n6, y11, y6);
        float dBC = dfx(n17, n18, y17, y18);
        bool skip = dEF < 15.0 || dEH < 15.0;
        skip = skip || !((dFB >= 15.0 && dHD >= 15.0) || (dEI < 15.0 && dFI4 >= 15.0 && dHI5 >= 15.0) || dEG < 15.0 || dEC < 15.0);
        skip = skip || !(dEC + dEG + dIH5 + dIF4 + 4.0 * dHF < dHD + dHI5 + dFI4 + dFB + 4.0 * dEI);
        bool pickF = dEF <= dEH;
        skip = skip || (pickF ? dEF : dEH) < XBR_CONTRAST;
        if (!skip) {
            float x = fpx, yy = 1.0 - fpy;
            float blend = ramp(x + yy, 1.5, 1.41421356, pixel);
            if (XBR_SHALLOW && 2.0 * dFG <= dHC && dEG >= 15.0 && dDG >= 15.0) blend = max(blend, ramp(0.5 * x + yy, 1.0, 1.118034, pixel));
            if (XBR_SHALLOW && dFG >= 2.0 * dHC && dEC >= 15.0 && dBC >= 15.0) blend = max(blend, ramp(2.0 * x + yy, 2.0, 2.236068, pixel));
            if (blend > best) { best = blend; second = pickF ? n13 : n7; }
        }
    }
    {  // corner 3
        float dEF = dfx(n12, n11, y12, y11);
        float dEH = dfx(n12, n7, y12, y7);
        float dFB = dfx(n11, n17, y11, y17);
        float dHD = dfx(n7, n13, y7, y13);
        float dEI = dfx(n12, n6, y12, y6);
        float dFI4 = dfx(n11, n5, y11, y5);
        float dHI5 = dfx(n7, n1, y7, y1);
        float dEG = dfx(n12, n8, y12, y8);
        float dEC = dfx(n12, n16, y12, y16);
        float dIH5 = dfx(n6, n2, y6, y2);
        float dIF4 = dfx(n6, n10, y6, y10);
        float dHF = dfx(n7, n11, y7, y11);
        float dFG = dfx(n11, n8, y11, y8);
        float dHC = dfx(n7, n16, y7, y16);
        float dDG = dfx(n13, n8, y13, y8);
        float dBC = dfx(n17, n16, y17, y16);
        bool skip = dEF < 15.0 || dEH < 15.0;
        skip = skip || !((dFB >= 15.0 && dHD >= 15.0) || (dEI < 15.0 && dFI4 >= 15.0 && dHI5 >= 15.0) || dEG < 15.0 || dEC < 15.0);
        skip = skip || !(dEC + dEG + dIH5 + dIF4 + 4.0 * dHF < dHD + dHI5 + dFI4 + dFB + 4.0 * dEI);
        bool pickF = dEF <= dEH;
        skip = skip || (pickF ? dEF : dEH) < XBR_CONTRAST;
        if (!skip) {
            float x = 1.0 - fpx, yy = 1.0 - fpy;
            float blend = ramp(x + yy, 1.5, 1.41421356, pixel);
            if (XBR_SHALLOW && 2.0 * dFG <= dHC && dEG >= 15.0 && dDG >= 15.0) blend = max(blend, ramp(0.5 * x + yy, 1.0, 1.118034, pixel));
            if (XBR_SHALLOW && dFG >= 2.0 * dHC && dEC >= 15.0 && dBC >= 15.0) blend = max(blend, ramp(2.0 * x + yy, 2.0, 2.236068, pixel));
            if (blend > best) { best = blend; second = pickF ? n11 : n7; }
        }
    }
    return best;
}

float3 shade(uint p, float3 tint, bool raw) {
    float3 c = ex5c(p);
    return raw ? c : min(float3(255.0, 255.0, 255.0), floor(c * tint / 128.0));
}
#endif

POut ps_draw(VOut i) {
    uint f = i.p.w;
    int2 pix = int2(i.pos.xy);
    int2 nat = pix / cfg.y;
    // texels per pixel (outside any branch: derivatives need every pixel of the quad)
    float tpp = max(abs(ddx(i.uv.x)), abs(ddy(i.uv.y)));
    float3 c = floor(i.col.rgb * 255.0 + 0.5);
    bool semi = (f & 4u) != 0u;
    bool msk = (f & 64u) != 0u;
    if ((f & 65536u) != 0u) {
        // HD sprite (race HUD): its color and coverage from the atlas, drawn over the picture
        float4 t = atlas.Load(int3(int2(floor(i.uv + 0.0001)), 0));
        if (t.a <= 0.0) discard;
        float3 rgb = floor(t.rgb * 255.0 + 0.5);
        if ((f & 2u) == 0u) rgb = min(float3(255.0, 255.0, 255.0), floor(rgb * c / 128.0));
        POut io;
        io.c = float4(rgb * t.a / 255.0, msk ? 1.0 : 0.0);
        io.b = float4(1.0, 1.0, 1.0, 1.0 - t.a);
        return io;
    }
    if ((f & 1024u) != 0u) {
        // HD font: the glyph's fill, shadow and outline coverage, drawn over the picture
        float3 cov = atlas.Load(int3(int2(floor(i.uv + 0.0001)), 0)).rgb;
        uint c0 = i.p.x & 0xFFFFu, c1 = i.p.x >> 16, c2 = i.p.y & 0xFFFFu;
        float3 sum = float3(0, 0, 0);
        float cv = 0.0;
        if (c0 != 0u) { sum += ex5c(c0) * cov.r; cv += cov.r; }
        if (c1 != 0u) { sum += ex5c(c1) * cov.g; cv += cov.g; }
        if (c2 != 0u) { sum += ex5c(c2) * cov.b; cv += cov.b; }
        if (cv <= 0.0) discard;
        if ((f & 2u) == 0u) sum = min(sum * c / 128.0, float3(255.0, 255.0, 255.0));
        POut fo;
        fo.c = float4(sum / 255.0, msk ? 1.0 : 0.0);
        fo.b = float4(1.0, 1.0, 1.0, 1.0 - min(cv, 1.0));
        return fo;
    }
    if ((f & 1u) != 0u) {
        uint raw;
        float4 t;
        // triangles round their texture position like the processor renderer; sprites are exact
        const bool tri = (f & 4096u) != 0u;
        const bool nearest = (f & 128u) == 0u || ((f >> 13) & 3u) != 0u;
        float2 uv = i.uv + (tri && nearest ? 0.5 : 0.0001);
        if (tri) uv = clamp(uv, 0.0, 255.99);
#if XBR
        if ((f & 2048u) != 0u) {
            // smooth 2D graphics (xBR): a shader of its own, only for these primitives
            uint fst, snd;
            float2 at = i.uv + (tri ? 0.5 : 0.5 / cfg.y);
            float cover = xbr(i.p, i.lim, at.x, at.y, tpp, fst, snd);
            uint pick = cover >= 0.5 ? snd : fst;
            if (cfg.z != 0 && cover > 0.0 && cover < 1.0 && !semi) {
                const bool rawc = (f & 2u) != 0u;
                float3 srcc = float3(0, 0, 0);
                float dstw = 0.0;
                if (fst != 0u) srcc += shade(fst, c, rawc) * (1.0 - cover); else dstw += 1.0 - cover;
                if (snd != 0u) srcc += shade(snd, c, rawc) * cover; else dstw += cover;
                if (dstw >= 0.999) discard;
                uint flag = (pick != 0u ? pick : (fst | snd)) & 0x8000u;
                POut so;
                so.c = float4(floor(srcc + 0.5) / 255.0, (msk || flag != 0u) ? 1.0 : 0.0);
                so.b = float4(1.0, 1.0, 1.0, dstw);
                return so;
            }
            raw = pick;
            t = float4(ex5c(pick) / 255.0, (pick & 0x8000u) != 0u ? 1.0 : 0.0);
        } else
#endif
        if (((f >> 13) & 3u) != 0u) {
            t = averaged(i.p, i.lim, uv, (f >> 13) & 3u, raw);
        } else if ((f & 128u) != 0u) {
            t = filtered(i.p, i.lim, uv, (f & 32768u) != 0u, raw);
        } else {
            int2 iu = int2(floor(uv));
            int2 sub = int2(0, 0);
            if (((f >> 3) & 3u) == 2u) sub = min(int2(frac(uv) * cfg.y), int2(cfg.y - 1, cfg.y - 1));
            t = texel(i.p, iu.x, iu.y, sub, raw);
        }
        if (raw == 0u) discard;
        semi = semi && (raw & 0x8000u) != 0u;
        msk = msk || (raw & 0x8000u) != 0u;
        float3 tc = floor(t.rgb * 255.0 + 0.5);
        c = (f & 2u) != 0u ? tc : min(float3(255.0, 255.0, 255.0), floor(tc * c / 128.0));
    }
    if (cfg.w == 1 && semi) discard;
    if (cfg.w == 2 && !semi) discard;
    if ((f & 32u) != 0u && cfg.z == 0)
        c = clamp(c + (float)dith[(nat.y & 3) * 4 + (nat.x & 3)], 0.0, 255.0);
    if (cfg.z == 0) {
        uint3 q = uint3(c) >> 3;
        c = (float3)((q << 3) | (q >> 2));
    }
    POut o;
    o.c = float4(c / 255.0, msk ? 1.0 : 0.0);
    float4 bw = float4(1.0, 1.0, 1.0, 0.0);
    if (semi) {
        uint m = (f >> 8) & 3u;
        if (m == 0u) bw = float4(0.5, 0.5, 0.5, 0.5);
        else if (m == 3u) bw = float4(0.25, 0.25, 0.25, 1.0);
        else bw = float4(1.0, 1.0, 1.0, 1.0);
    }
    o.b = bw;
    return o;
}

float4 ps_upload(VOut i) : SV_Target0 {
    int2 l = int2(floor(i.uv + 0.0001));
    uint w = up16.Load(int3(l, 0));
    uint3 q = uint3(w & 31u, (w >> 5) & 31u, (w >> 10) & 31u);
    float3 c = (float3)((q << 3) | (q >> 2)) / 255.0;
    return float4(c, ((w & 0x8000u) != 0u || area.x != 0) ? 1.0 : 0.0);
}

float4 ps_copy(VOut i) : SV_Target0 {
    float4 t = vload(int2(floor(i.uv + 0.0001)));
    if (area.x != 0) t.a = 1.0;
    return t;
}

uint ps_read(VOut i) : SV_Target0 {
    return pack15(nload(int2(i.pos.xy), int2(0, 0)));
}

float4 ps_display(VOut i) : SV_Target0 {
    float4 t = vload(int2(i.pos.xy) + area.xy);
    if (gr.z < 0.5) return float4(t.rgb, 1.0);
    int3 c = int3(t.rgb * 255.0 + 0.5);
    int r = (int)(curve.Load(int2(c.r, 0)) * 255.0 + 0.5);
    int g = (int)(curve.Load(int2(c.g, 0)) * 255.0 + 0.5);
    int b = (int)(curve.Load(int2(c.b, 0)) * 255.0 + 0.5);
    int luma = (r * 77 + g * 150 + b * 29) >> 8;
    int amount = (int)gr.x;
    if (gr.y != 0.0) {
        int spread = max(r, max(g, b)) - min(r, min(g, b));
        amount += ((int)gr.y * (255 - spread)) >> 8;
    }
    r = clamp(luma + (((r - luma) * amount) >> 8), 0, 255);
    g = clamp(luma + (((g - luma) * amount) >> 8), 0, 255);
    b = clamp(luma + (((b - luma) * amount) >> 8), 0, 255);
    return float4(float3(r, g, b) / 255.0, 1.0);
}

void ps_stencil(VOut i) {
    if (vload(int2(i.pos.xy)).a < 0.5) discard;
}
)HLSL";

struct GV {
    float x, y, w;
    uint32_t col;
    float u, v;
    uint32_t p[4];
    uint32_t lim;
};

struct CB {
    float rt[4];
    int32_t cfg[4];
    int32_t area[4];
    float gr[4];
};

enum Blend { BL_ADD, BL_SUB, BL_NONE };
enum Sten { ST_OFF, ST_CHECK, ST_CHECK_SET };

struct Key {
    int blend, pass, sten, ps;
    D3D11_RECT sc;
    bool operator==(const Key& o) const {
        return blend == o.blend && pass == o.pass && sten == o.sten && ps == o.ps && sc.left == o.sc.left && sc.top == o.sc.top
            && sc.right == o.sc.right && sc.bottom == o.sc.bottom;
    }
};

constexpr size_t kVBBytes = 8u << 20;
constexpr int TILE = 16, TW = 1024 / TILE, TH = 512 / TILE;

struct State {
    bool on = false;
    SDL_Renderer* sdl = nullptr;
    ID3D11Device* dev = nullptr;
    ID3D11DeviceContext* ctx = nullptr;
    char adapter[160] = "";
    Options opt;
    int scale = 1, VW = 1024, VH = 512, max_scale = 8;

    ID3D11Texture2D *vram = nullptr, *vcopy = nullptr;
    ID3D11RenderTargetView* vram_rtv = nullptr;
    ID3D11ShaderResourceView *vram_srv = nullptr, *vcopy_srv = nullptr;
    ID3D11Texture2D* ds = nullptr;
    ID3D11DepthStencilView* dsv = nullptr;
    bool stencil_valid = false;

    ID3D11Texture2D* up = nullptr;
    ID3D11ShaderResourceView* up_srv = nullptr;
    ID3D11Texture2D *nat = nullptr, *nat_stage = nullptr;
    ID3D11RenderTargetView* nat_rtv = nullptr;
    ID3D11Texture2D *disp = nullptr, *disp_stage = nullptr;
    ID3D11RenderTargetView* disp_rtv = nullptr;
    int disp_w = 0, disp_h = 0;
    ID3D11Texture2D* atlas = nullptr;  // HD font glyphs (fill, shadow, outline coverage)
    ID3D11ShaderResourceView* atlas_srv = nullptr;
    int atlas_x = 0, atlas_y = 0, atlas_row = 0;
    uint32_t atlas_gen = 1;
    ID3D11Texture1D* curve = nullptr;
    ID3D11ShaderResourceView* curve_srv = nullptr;
    uint8_t curve_now[256];
    bool curve_loaded = false;

    ID3D11Buffer *vb = nullptr, *cb = nullptr;
    size_t vb_pos = 0;
    CB cb_now{};
    bool cb_loaded = false;
    ID3D11InputLayout* il = nullptr;
    ID3D11VertexShader* vs = nullptr;
    ID3D11PixelShader *ps_draw = nullptr, *ps_xbr = nullptr, *ps_upload = nullptr, *ps_copy = nullptr, *ps_read = nullptr,
                      *ps_display = nullptr, *ps_stencil = nullptr;
    ID3D11BlendState *bs_add = nullptr, *bs_sub = nullptr, *bs_none = nullptr;
    ID3D11DepthStencilState *dss_off = nullptr, *dss_check = nullptr, *dss_check_set = nullptr, *dss_mark = nullptr;
    ID3D11RasterizerState* rs = nullptr;

    std::vector<GV> verts;
    Key key{};
    bool batch_breaks_stencil = false;
    bool own = false;

    bool dirty[TH][TW];
    bool any_dirty = false;
    int dx0 = 0, dy0 = 0, dx1 = 0, dy1 = 0;  // bounding box of dirty tiles (native)

    Stats st{};
};
State S;

// ---- device helpers -------------------------------------------------------------------------
bool make_tex(int w, int h, DXGI_FORMAT fmt, UINT bind, D3D11_USAGE usage, UINT cpu, ID3D11Texture2D** out) {
    D3D11_TEXTURE2D_DESC d{};
    d.Width = (UINT)w;
    d.Height = (UINT)h;
    d.MipLevels = 1;
    d.ArraySize = 1;
    d.Format = fmt;
    d.SampleDesc.Count = 1;
    d.Usage = usage;
    d.BindFlags = bind;
    d.CPUAccessFlags = cpu;
    return SUCCEEDED(S.dev->CreateTexture2D(&d, nullptr, out));
}

void release_scaled() {
    rel(S.vram_rtv);
    rel(S.vram_srv);
    rel(S.vcopy_srv);
    rel(S.vram);
    rel(S.vcopy);
    rel(S.dsv);
    rel(S.ds);
    S.stencil_valid = false;
}

bool create_scaled() {
    const UINT rt_bind = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
    // (R8G8B8A8 renders on every Direct3D 10-level card; B8G8R8A8 is optional there)
    if (!make_tex(S.VW, S.VH, DXGI_FORMAT_R8G8B8A8_UNORM, rt_bind, D3D11_USAGE_DEFAULT, 0, &S.vram)) return false;
    if (!make_tex(S.VW, S.VH, DXGI_FORMAT_R8G8B8A8_UNORM, D3D11_BIND_SHADER_RESOURCE, D3D11_USAGE_DEFAULT, 0, &S.vcopy))
        return false;
    if (FAILED(S.dev->CreateRenderTargetView(S.vram, nullptr, &S.vram_rtv))) return false;
    if (FAILED(S.dev->CreateShaderResourceView(S.vram, nullptr, &S.vram_srv))) return false;
    if (FAILED(S.dev->CreateShaderResourceView(S.vcopy, nullptr, &S.vcopy_srv))) return false;
    const float black[4] = {0, 0, 0, 0};
    S.ctx->ClearRenderTargetView(S.vram_rtv, black);
    return true;
}

bool ensure_ds() {
    if (S.dsv) return true;
    if (!make_tex(S.VW, S.VH, DXGI_FORMAT_D24_UNORM_S8_UINT, D3D11_BIND_DEPTH_STENCIL, D3D11_USAGE_DEFAULT, 0, &S.ds))
        return false;
    if (FAILED(S.dev->CreateDepthStencilView(S.ds, nullptr, &S.dsv))) {
        rel(S.ds);
        return false;
    }
    S.stencil_valid = false;
    return true;
}

void set_cb(float w, float h, int pass, const int area[4], const float gr[4] = nullptr) {
    CB c{};
    c.rt[0] = w;
    c.rt[1] = h;
    c.rt[2] = 1.0f / w;
    c.rt[3] = 1.0f / h;
    c.cfg[0] = 0;
    c.cfg[1] = S.scale;
    c.cfg[2] = S.opt.true_color ? 1 : 0;
    c.cfg[3] = pass;
    if (area) memcpy(c.area, area, sizeof c.area);
    if (gr) memcpy(c.gr, gr, sizeof c.gr);
    if (S.cb_loaded && !memcmp(&c, &S.cb_now, sizeof c)) return;
    S.cb_now = c;
    S.cb_loaded = true;
    S.ctx->UpdateSubresource(S.cb, 0, nullptr, &c, 0, 0);
}

// take the device context from SDL: its queued commands go first
void begin() {
    if (S.own) return;
    SDL_RenderFlush(S.sdl);
    S.own = true;
    S.ctx->IASetInputLayout(S.il);
    S.ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    UINT stride = sizeof(GV), offset = 0;
    S.ctx->IASetVertexBuffers(0, 1, &S.vb, &stride, &offset);
    S.ctx->VSSetShader(S.vs, nullptr, 0);
    S.ctx->VSSetConstantBuffers(0, 1, &S.cb);
    S.ctx->PSSetConstantBuffers(0, 1, &S.cb);
    S.ctx->RSSetState(S.rs);
}

void viewport(int w, int h) {
    D3D11_VIEWPORT v{};
    v.Width = (float)w;
    v.Height = (float)h;
    v.MaxDepth = 1.0f;
    S.ctx->RSSetViewports(1, &v);
}

void scissor(int x0, int y0, int x1, int y1) {
    D3D11_RECT r{x0, y0, x1, y1};
    S.ctx->RSSetScissorRects(1, &r);
}

// write vertices into the ring buffer and draw them
void draw_verts(const GV* v, size_t n) {
    if (!n) return;
    const size_t bytes = n * sizeof(GV);
    if (bytes > kVBBytes) {
        // never happens with batches capped below; split to be safe
        const size_t half = (n / 2) / 3 * 3;
        draw_verts(v, half);
        draw_verts(v + half, n - half);
        return;
    }
    D3D11_MAP mode = D3D11_MAP_WRITE_NO_OVERWRITE;
    if (S.vb_pos + bytes > kVBBytes) {
        S.vb_pos = 0;
        mode = D3D11_MAP_WRITE_DISCARD;
    }
    D3D11_MAPPED_SUBRESOURCE m;
    if (FAILED(S.ctx->Map(S.vb, 0, mode, 0, &m))) return;
    memcpy((uint8_t*)m.pData + S.vb_pos, v, bytes);
    S.ctx->Unmap(S.vb, 0);
    S.ctx->Draw((UINT)n, (UINT)(S.vb_pos / sizeof(GV)));
    S.vb_pos += bytes;
    S.st.draws++;
}

void bind_vram_target(bool with_ds) {
    ID3D11ShaderResourceView* srv[1] = {S.vcopy_srv};
    S.ctx->PSSetShaderResources(0, 1, srv);
    S.ctx->PSSetShaderResources(3, 1, &S.atlas_srv);
    S.ctx->OMSetRenderTargets(1, &S.vram_rtv, with_ds ? S.dsv : nullptr);
    viewport(S.VW, S.VH);
}

void unbind_srvs() {
    ID3D11ShaderResourceView* none[4] = {nullptr, nullptr, nullptr, nullptr};
    S.ctx->PSSetShaderResources(0, 4, none);
}

void quad(std::vector<GV>& out, float x0, float y0, float x1, float y1, float u0, float v0, float u1, float v1,
          uint32_t col = 0xFFFFFFFF) {
    GV a{x0, y0, 1, col, u0, v0, {0, 0, 0, 0}, 0}, b = a, c = a, d = a;
    b.x = x1; b.u = u1;
    c.y = y1; c.v = v1;
    d.x = x1; d.y = y1; d.u = u1; d.v = v1;
    out.push_back(a); out.push_back(b); out.push_back(c);
    out.push_back(b); out.push_back(d); out.push_back(c);
}

// rebuild the stencil (mask bits) from VRAM alpha
void rebuild_stencil() {
    if (!ensure_ds()) return;
    S.ctx->ClearDepthStencilView(S.dsv, D3D11_CLEAR_STENCIL, 1.0f, 0);
    ID3D11RenderTargetView* none = nullptr;
    S.ctx->OMSetRenderTargets(1, &none, S.dsv);
    ID3D11ShaderResourceView* srv[1] = {S.vram_srv};
    S.ctx->PSSetShaderResources(0, 1, srv);
    viewport(S.VW, S.VH);
    scissor(0, 0, S.VW, S.VH);
    int area[4] = {0, 0, 0, 0};
    set_cb((float)S.VW, (float)S.VH, 0, area);
    S.ctx->PSSetShader(S.ps_stencil, nullptr, 0);
    S.ctx->OMSetBlendState(S.bs_none, nullptr, 0xFFFFFFFF);
    S.ctx->OMSetDepthStencilState(S.dss_mark, 1);
    std::vector<GV> q;
    quad(q, -0.5f, -0.5f, S.VW - 0.5f, S.VH - 0.5f, 0, 0, 0, 0);
    draw_verts(q.data(), q.size());
    unbind_srvs();
    S.stencil_valid = true;
}

void set_stencil(int mode) {
    if (mode == ST_OFF) S.ctx->OMSetDepthStencilState(S.dss_off, 0);
    else if (mode == ST_CHECK) S.ctx->OMSetDepthStencilState(S.dss_check, 1);
    else S.ctx->OMSetDepthStencilState(S.dss_check_set, 1);
}

void flush() {
    if (S.verts.empty()) return;
    begin();
    const bool use_ds = S.key.sten != ST_OFF;
    if (use_ds && (!ensure_ds() || !S.stencil_valid)) rebuild_stencil();
    bind_vram_target(use_ds && S.dsv);
    S.ctx->RSSetScissorRects(1, &S.key.sc);
    int area[4] = {0, 0, 0, 0};
    set_cb((float)S.VW, (float)S.VH, S.key.pass, area);
    S.ctx->PSSetShader(S.key.ps && S.ps_xbr ? S.ps_xbr : S.ps_draw, nullptr, 0);
    ID3D11BlendState* bs = S.key.blend == BL_ADD ? S.bs_add : S.key.blend == BL_SUB ? S.bs_sub : S.bs_none;
    S.ctx->OMSetBlendState(bs, nullptr, 0xFFFFFFFF);
    set_stencil(use_ds && S.dsv ? S.key.sten : ST_OFF);
    draw_verts(S.verts.data(), S.verts.size());
    S.verts.clear();
    if (S.batch_breaks_stencil) S.stencil_valid = false;
    S.batch_breaks_stencil = false;
    S.st.flushes++;
}

// ---- VRAM copy for texture reads ------------------------------------------------------------
void mark_dirty(int x0, int y0, int x1, int y1) {  // native, exclusive, already inside VRAM
    if (x1 <= x0 || y1 <= y0) return;
    const int tx0 = x0 / TILE, ty0 = y0 / TILE, tx1 = (x1 - 1) / TILE, ty1 = (y1 - 1) / TILE;
    for (int y = ty0; y <= ty1; y++)
        for (int x = tx0; x <= tx1; x++) S.dirty[y][x] = true;
    if (!S.any_dirty) {
        S.dx0 = tx0 * TILE; S.dy0 = ty0 * TILE; S.dx1 = (tx1 + 1) * TILE; S.dy1 = (ty1 + 1) * TILE;
    } else {
        S.dx0 = std::min(S.dx0, tx0 * TILE); S.dy0 = std::min(S.dy0, ty0 * TILE);
        S.dx1 = std::max(S.dx1, (tx1 + 1) * TILE); S.dy1 = std::max(S.dy1, (ty1 + 1) * TILE);
    }
    S.any_dirty = true;
}

// mark an area that may wrap around the VRAM edges
void mark_wrapped(int x, int y, int w, int h) {
    x &= 1023;
    y &= 511;
    w = std::min(w, 1024);
    h = std::min(h, 512);
    const int w0 = std::min(w, 1024 - x), h0 = std::min(h, 512 - y);
    mark_dirty(x, y, x + w0, y + h0);
    if (w0 < w) mark_dirty(0, y, w - w0, y + h0);
    if (h0 < h) mark_dirty(x, 0, x + w0, h - h0);
    if (w0 < w && h0 < h) mark_dirty(0, 0, w - w0, h - h0);
}

bool hits_dirty(int x0, int y0, int x1, int y1) {
    if (!S.any_dirty || x1 <= S.dx0 || x0 >= S.dx1 || y1 <= S.dy0 || y0 >= S.dy1) return false;
    const int tx0 = std::max(0, x0 / TILE), ty0 = std::max(0, y0 / TILE);
    const int tx1 = std::min(TW - 1, (x1 - 1) / TILE), ty1 = std::min(TH - 1, (y1 - 1) / TILE);
    for (int y = ty0; y <= ty1; y++)
        for (int x = tx0; x <= tx1; x++)
            if (S.dirty[y][x]) return true;
    return false;
}

bool hits_wrapped(int x, int y, int w, int h) {
    x &= 1023;
    y &= 511;
    w = std::min(w, 1024);
    h = std::min(h, 512);
    const int w0 = std::min(w, 1024 - x), h0 = std::min(h, 512 - y);
    return hits_dirty(x, y, x + w0, y + h0) || (w0 < w && hits_dirty(0, y, w - w0, y + h0))
        || (h0 < h && hits_dirty(x, 0, x + w0, h - h0)) || (w0 < w && h0 < h && hits_dirty(0, 0, w - w0, h - h0));
}

// bring the texture copy up to date with everything drawn so far
void sync_copy() {
    if (!S.any_dirty) return;
    flush();
    begin();
    D3D11_BOX box{};
    box.left = (UINT)(S.dx0 * S.scale);
    box.top = (UINT)(S.dy0 * S.scale);
    box.right = (UINT)(S.dx1 * S.scale);
    box.bottom = (UINT)(S.dy1 * S.scale);
    box.back = 1;
    // the copy may not be bound while it is written
    unbind_srvs();
    S.ctx->CopySubresourceRegion(S.vcopy, 0, box.left, box.top, 0, S.vram, 0, &box);
    memset(S.dirty, 0, sizeof S.dirty);
    S.any_dirty = false;
    S.st.copies++;
}

void need(int x, int y, int w, int h) {
    if (hits_wrapped(x, y, w, h)) sync_copy();
}

void need_texture(const Prim& p) {
    int u0 = p.umin, u1 = p.umax, v0 = p.vmin, v1 = p.vmax;
    if (p.tw_mask_x) { u0 = 0; u1 = 255; }
    if (p.tw_mask_y) { v0 = 0; v1 = 255; }
    if (p.filter || p.lod) { u1 = std::min(255, u1 + 3); v1 = std::min(255, v1 + 3); }
    if (p.depth == 0) {
        need(p.tp_x + u0 / 4, p.tp_y + v0, u1 / 4 - u0 / 4 + 1, v1 - v0 + 1);
        need(p.clut_x, p.clut_y, 16, 1);
    } else if (p.depth == 1) {
        need(p.tp_x + u0 / 2, p.tp_y + v0, u1 / 2 - u0 / 2 + 1, v1 - v0 + 1);
        need(p.clut_x, p.clut_y, 256, 1);
    } else {
        need(p.tp_x + u0, p.tp_y + v0, u1 - u0 + 1, v1 - v0 + 1);
    }
}

// ---- primitives -----------------------------------------------------------------------------
uint32_t flags_of(const Prim& p) {
    return (p.textured ? 1u : 0u) | (p.raw ? 2u : 0u) | (p.semi ? 4u : 0u) | ((uint32_t)p.depth << 3)
        | (p.dither ? 32u : 0u) | (p.mask_set ? 64u : 0u) | (p.filter && p.textured ? 128u : 0u)
        | ((uint32_t)p.semi_mode << 8) | (p.smooth && p.textured ? 2048u : 0u) | (p.round_uv ? 4096u : 0u) | ((uint32_t)(p.lod & 3) << 13) | (p.jinc && p.filter && p.textured ? 32768u : 0u);
}

GV gv(const Prim& p, const Vtx& v) {
    GV o;
    o.x = v.x;
    o.y = v.y;
    o.w = v.w > 0 ? v.w : 1.0f;
    o.col = (uint32_t)std::clamp(v.r, 0, 255) | (uint32_t)std::clamp(v.g, 0, 255) << 8
        | (uint32_t)std::clamp(v.b, 0, 255) << 16 | 0xFF000000u;
    o.u = v.u;
    o.v = v.v;
    o.p[0] = (uint32_t)p.tp_x | (uint32_t)p.tp_y << 16;
    o.p[1] = (uint32_t)p.clut_x | (uint32_t)p.clut_y << 16;
    o.p[2] = (uint32_t)p.tw_mask_x | (uint32_t)p.tw_mask_y << 5 | (uint32_t)p.tw_off_x << 10 | (uint32_t)p.tw_off_y << 15;
    o.p[3] = flags_of(p);
    o.lim = (uint32_t)p.umin | (uint32_t)p.umax << 8 | (uint32_t)p.vmin << 16 | (uint32_t)p.vmax << 24;
    return o;
}

void use_key(const Key& k) {
    if (!S.verts.empty() && !(k == S.key)) flush();
    if (S.verts.size() >= 60000) flush();
    S.key = k;
}

// queue the vertices of one primitive (a multiple of 3), in one or two passes
void emit(const Prim& p, const GV* v, int n, int bx0, int by0, int bx1, int by1) {
    // drawing area (native, inclusive) clipped to the bounding box
    const int x0 = std::max(bx0, p.da_x1), y0 = std::max(by0, p.da_y1);
    const int x1 = std::min(bx1, p.da_x2 + 1), y1 = std::min(by1, p.da_y2 + 1);
    if (x1 <= x0 || y1 <= y0) return;
    if (p.textured) need_texture(p);
    Key k{};
    k.sc = D3D11_RECT{p.da_x1 * S.scale, p.da_y1 * S.scale, (p.da_x2 + 1) * S.scale, (p.da_y2 + 1) * S.scale};
    k.sten = p.mask_check ? (p.mask_set ? ST_CHECK_SET : ST_CHECK) : ST_OFF;
    k.ps = p.smooth && p.textured ? 1 : 0;
    const bool breaks = k.sten == ST_OFF || (k.sten == ST_CHECK && p.textured);
    const bool sub = p.semi && p.semi_mode == 2;
    auto put = [&](int blend, int pass) {
        k.blend = blend;
        k.pass = pass;
        use_key(k);
        S.verts.insert(S.verts.end(), v, v + n);
        if (breaks) S.batch_breaks_stencil = true;
    };
    if (sub && p.textured) {
        put(BL_ADD, 1);
        put(BL_SUB, 2);
    } else {
        put(sub ? BL_SUB : BL_ADD, 0);
    }
    mark_dirty(std::clamp(x0, 0, 1024), std::clamp(y0, 0, 512), std::clamp(x1, 0, 1024), std::clamp(y1, 0, 512));
}

}  // namespace

// ---- public interface -----------------------------------------------------------------------
bool active() { return S.on; }
const char* adapter() { return S.adapter; }
Stats stats() { return S.st; }

// Compiled shaders are kept in data/shader-cache: from the second start on they load at once,
// and the shader compiler (d3dcompiler_47.dll) is only needed the first time.
static bool shader_code(pD3DCompile fn, const char* entry, const char* target, const D3D_SHADER_MACRO* macros,
                        std::vector<uint8_t>& out, std::string& why) {
    uint64_t h = 14695981039346656037ull;
    auto mix = [&](const char* text) {
        for (const char* c = text; *c; c++) h = (h ^ (uint8_t)*c) * 1099511628211ull;
        h = (h ^ 0xFF) * 1099511628211ull;
    };
    mix("gt-hw-1");
    mix(kShader);
    mix(entry);
    mix(target);
    for (const D3D_SHADER_MACRO* m = macros; m && m->Name; m++) {
        mix(m->Name);
        mix(m->Definition);
    }
    char path[64];
    snprintf(path, sizeof path, "shader-cache/%016llx.dxbc", (unsigned long long)h);
    if (FILE* f = fopen(path, "rb")) {
        fseek(f, 0, SEEK_END);
        const long n = ftell(f);
        fseek(f, 0, SEEK_SET);
        out.resize(n > 0 ? (size_t)n : 0);
        const bool ok = n > 0 && fread(out.data(), 1, out.size(), f) == out.size();
        fclose(f);
        if (ok) return true;
    }
    if (!fn) {
        why = "D3DCompiler 47 not available";
        return false;
    }
    ID3DBlob* code = nullptr;
    ID3DBlob* errors = nullptr;
    HRESULT hr = fn(kShader, sizeof kShader - 1, "gt_hw", macros, nullptr, entry, target, D3DCOMPILE_OPTIMIZATION_LEVEL3, 0,
                    &code, &errors);
    if (FAILED(hr) || !code) {
        why = std::string("shader ") + entry + ": " + (errors ? (const char*)errors->GetBufferPointer() : "compile failed");
        if (why.size() > 400) why.resize(400);
    } else {
        out.assign((const uint8_t*)code->GetBufferPointer(), (const uint8_t*)code->GetBufferPointer() + code->GetBufferSize());
        CreateDirectoryA("shader-cache", nullptr);
        if (FILE* f = fopen(path, "wb")) {
            fwrite(out.data(), 1, out.size(), f);
            fclose(f);
        }
    }
    if (errors) errors->Release();
    if (code) code->Release();
    return SUCCEEDED(hr) && !out.empty();
}

static void shutdown_all() {
    release_scaled();
    rel(S.up_srv); rel(S.up); rel(S.nat_rtv); rel(S.nat); rel(S.nat_stage);
    rel(S.disp_rtv); rel(S.disp); rel(S.disp_stage); rel(S.curve_srv); rel(S.curve);
    rel(S.atlas_srv); rel(S.atlas);
    rel(S.vb); rel(S.cb); rel(S.il); rel(S.vs);
    rel(S.ps_draw); rel(S.ps_xbr); rel(S.ps_upload); rel(S.ps_copy); rel(S.ps_read); rel(S.ps_display); rel(S.ps_stencil);
    rel(S.bs_add); rel(S.bs_sub); rel(S.bs_none);
    rel(S.dss_off); rel(S.dss_check); rel(S.dss_check_set); rel(S.dss_mark);
    rel(S.rs); rel(S.ctx); rel(S.dev);
    S.on = false;
    S.own = false;
    S.verts.clear();
    S.vb_pos = 0;
    S.cb_loaded = S.curve_loaded = false;
    S.disp_w = S.disp_h = 0;
    S.atlas_x = S.atlas_y = S.atlas_row = 0;
    S.atlas_gen++;  // glyphs placed on the old device are uploaded again
    S.any_dirty = false;
    S.stencil_valid = false;
}

// the device is gone (driver reset, the laptop switched cards): everything is let go
void stop() {
    if (!S.on) return;
    shutdown_all();
}

bool lost() { return S.on && S.dev && FAILED(S.dev->GetDeviceRemovedReason()); }

bool start(SDL_Renderer* renderer, int scale, const Options& options, int mode, std::string& why) {
    if (S.on) return true;
    SDL_RendererInfo info{};
    if (!renderer || SDL_GetRendererInfo(renderer, &info) != 0 || strcmp(info.name, "direct3d11") != 0) {
        why = "the video presentation is not Direct3D 11";
        return false;
    }
    S.sdl = renderer;
    S.dev = SDL_RenderGetD3D11Device(renderer);
    if (!S.dev) {
        why = "no Direct3D 11 device";
        return false;
    }
    S.dev->GetImmediateContext(&S.ctx);
    if (S.dev->GetFeatureLevel() < D3D_FEATURE_LEVEL_10_0) {
        why = "the graphics card supports only Direct3D 9-level features";
        shutdown_all();
        return false;
    }
    {
        IDXGIDevice* dxgi = nullptr;
        IDXGIAdapter* ad = nullptr;
        DXGI_ADAPTER_DESC desc{};
        if (SUCCEEDED(S.dev->QueryInterface(__uuidof(IDXGIDevice), (void**)&dxgi)) && SUCCEEDED(dxgi->GetAdapter(&ad))
            && SUCCEEDED(ad->GetDesc(&desc))) {
            WideCharToMultiByte(CP_UTF8, 0, desc.Description, -1, S.adapter, sizeof S.adapter, nullptr, nullptr);
            // Microsoft Basic Render Driver (WARP) draws on the processor, slower than our own renderer
            bool refuse = false;
            if (mode == 1 && desc.VendorId == 0x1414 && desc.DeviceId == 0x8c) {
                why = "no graphics card (Microsoft Basic Render Driver)";
                refuse = true;
            } else if (mode == 1 && !options.avoid_adapter.empty() && options.avoid_adapter == S.adapter) {
                why = "this graphics card closed the game with an error before at this scale (gpu-failed.txt)";
                refuse = true;
            }
            if (refuse) {
                if (ad) ad->Release();
                if (dxgi) dxgi->Release();
                shutdown_all();
                return false;
            }
        }
        if (ad) ad->Release();
        if (dxgi) dxgi->Release();
    }
    // (only needed when the shader cache does not have the shaders yet)
    static HMODULE lib = []() -> HMODULE {
        wchar_t system_dir[MAX_PATH];
        const UINT length = GetSystemDirectoryW(system_dir, MAX_PATH);
        if (!length || length >= MAX_PATH) return nullptr;
        const std::wstring compiler = std::wstring(system_dir, length) + L"\\d3dcompiler_47.dll";
        return LoadLibraryW(compiler.c_str());
    }();
    pD3DCompile fn = lib ? (pD3DCompile)(void*)GetProcAddress(lib, "D3DCompile") : nullptr;
    S.opt = options;
    char xbr_contrast[32], xbr_aa[32];
    snprintf(xbr_contrast, sizeof xbr_contrast, "%.4f", options.xbr_contrast);
    snprintf(xbr_aa, sizeof xbr_aa, "%.4f", options.xbr_aa);
    const D3D_SHADER_MACRO macros[] = {
        {"COLI", options.perspective_colors ? "linear" : "noperspective"},
        {"UVI", options.perspective_textures ? "linear" : "noperspective"},
        {"XBR_CONTRAST", xbr_contrast},
        {"XBR_AA", xbr_aa},
        {"XBR_SHALLOW", options.xbr_shallow ? "true" : "false"},
        {"XBR", "0"},
        {nullptr, nullptr}};
    D3D_SHADER_MACRO xbr_macros[7];
    memcpy(xbr_macros, macros, sizeof xbr_macros);
    xbr_macros[5].Definition = "1";
    struct Entry { const char* name; const char* target; void** out; };
    std::vector<uint8_t> vs_code;
    if (!shader_code(fn, "vs_main", "vs_4_0", macros, vs_code, why)) {
        shutdown_all();
        return false;
    }
    bool ok = SUCCEEDED(S.dev->CreateVertexShader(vs_code.data(), vs_code.size(), nullptr, &S.vs));
    const D3D11_INPUT_ELEMENT_DESC layout[] = {
        {"POSITION", 0, DXGI_FORMAT_R32G32_FLOAT, 0, 0, D3D11_INPUT_PER_VERTEX_DATA, 0},
        {"TEXCOORD", 0, DXGI_FORMAT_R32_FLOAT, 0, 8, D3D11_INPUT_PER_VERTEX_DATA, 0},
        {"COLOR", 0, DXGI_FORMAT_R8G8B8A8_UNORM, 0, 12, D3D11_INPUT_PER_VERTEX_DATA, 0},
        {"TEXCOORD", 1, DXGI_FORMAT_R32G32_FLOAT, 0, 16, D3D11_INPUT_PER_VERTEX_DATA, 0},
        {"TEXCOORD", 2, DXGI_FORMAT_R32G32B32A32_UINT, 0, 24, D3D11_INPUT_PER_VERTEX_DATA, 0},
        {"TEXCOORD", 3, DXGI_FORMAT_R32_UINT, 0, 40, D3D11_INPUT_PER_VERTEX_DATA, 0},
    };
    ok = ok && SUCCEEDED(S.dev->CreateInputLayout(layout, 6, vs_code.data(), vs_code.size(), &S.il));
    const Entry ps[] = {{"ps_draw", "ps_4_0", (void**)&S.ps_draw},     {"ps_upload", "ps_4_0", (void**)&S.ps_upload},
                        {"ps_copy", "ps_4_0", (void**)&S.ps_copy},     {"ps_read", "ps_4_0", (void**)&S.ps_read},
                        {"ps_display", "ps_4_0", (void**)&S.ps_display}, {"ps_stencil", "ps_4_0", (void**)&S.ps_stencil}};
    for (const Entry& e : ps) {
        std::vector<uint8_t> code;
        if (!ok) break;
        if (!shader_code(fn, e.name, e.target, macros, code, why)) {
            ok = false;
            break;
        }
        ok = SUCCEEDED(S.dev->CreatePixelShader(code.data(), code.size(), nullptr, (ID3D11PixelShader**)e.out));
        if (!ok) why = std::string("cannot create shader ") + e.name;
    }
    if (ok && options.smooth) {
        // smooth 2D graphics: the xBR variant, compiled only when the option is on
        std::vector<uint8_t> code;
        std::string xwhy;
        if (shader_code(fn, "ps_draw", "ps_4_0", xbr_macros, code, xwhy)) {
            if (FAILED(S.dev->CreatePixelShader(code.data(), code.size(), nullptr, &S.ps_xbr))) S.ps_xbr = nullptr;
        }
        if (!S.ps_xbr) LOGW("graphics card: smooth 2D graphics unavailable (%s)", xwhy.c_str());
    }
    if (!ok) {
        if (why.empty()) why = "cannot create the shaders";
        shutdown_all();
        return false;
    }

    // blend: dual source (the shader gives the weights of the new and the old color)
    D3D11_BLEND_DESC bd{};
    bd.RenderTarget[0].BlendEnable = TRUE;
    bd.RenderTarget[0].SrcBlend = D3D11_BLEND_SRC1_COLOR;
    bd.RenderTarget[0].DestBlend = D3D11_BLEND_SRC1_ALPHA;
    bd.RenderTarget[0].BlendOp = D3D11_BLEND_OP_ADD;
    bd.RenderTarget[0].SrcBlendAlpha = D3D11_BLEND_ONE;
    bd.RenderTarget[0].DestBlendAlpha = D3D11_BLEND_ZERO;
    bd.RenderTarget[0].BlendOpAlpha = D3D11_BLEND_OP_ADD;
    bd.RenderTarget[0].RenderTargetWriteMask = D3D11_COLOR_WRITE_ENABLE_ALL;
    ok = SUCCEEDED(S.dev->CreateBlendState(&bd, &S.bs_add));
    bd.RenderTarget[0].BlendOp = D3D11_BLEND_OP_REV_SUBTRACT;
    ok = ok && SUCCEEDED(S.dev->CreateBlendState(&bd, &S.bs_sub));
    bd.RenderTarget[0].BlendEnable = FALSE;
    ok = ok && SUCCEEDED(S.dev->CreateBlendState(&bd, &S.bs_none));

    D3D11_DEPTH_STENCIL_DESC dd{};
    dd.DepthEnable = FALSE;
    dd.DepthWriteMask = D3D11_DEPTH_WRITE_MASK_ZERO;
    dd.DepthFunc = D3D11_COMPARISON_ALWAYS;
    ok = ok && SUCCEEDED(S.dev->CreateDepthStencilState(&dd, &S.dss_off));
    dd.StencilEnable = TRUE;
    dd.StencilReadMask = dd.StencilWriteMask = 1;
    // check: draw only where the mask bit is clear (ref 1 != stencil)
    dd.FrontFace.StencilFunc = D3D11_COMPARISON_NOT_EQUAL;
    dd.FrontFace.StencilPassOp = D3D11_STENCIL_OP_KEEP;
    dd.FrontFace.StencilFailOp = D3D11_STENCIL_OP_KEEP;
    dd.FrontFace.StencilDepthFailOp = D3D11_STENCIL_OP_KEEP;
    dd.BackFace = dd.FrontFace;
    ok = ok && SUCCEEDED(S.dev->CreateDepthStencilState(&dd, &S.dss_check));
    dd.FrontFace.StencilPassOp = D3D11_STENCIL_OP_REPLACE;
    dd.BackFace = dd.FrontFace;
    ok = ok && SUCCEEDED(S.dev->CreateDepthStencilState(&dd, &S.dss_check_set));
    dd.FrontFace.StencilFunc = D3D11_COMPARISON_ALWAYS;
    dd.BackFace = dd.FrontFace;
    ok = ok && SUCCEEDED(S.dev->CreateDepthStencilState(&dd, &S.dss_mark));

    D3D11_RASTERIZER_DESC rd{};
    rd.FillMode = D3D11_FILL_SOLID;
    rd.CullMode = D3D11_CULL_NONE;
    rd.ScissorEnable = TRUE;
    rd.DepthClipEnable = FALSE;
    ok = ok && SUCCEEDED(S.dev->CreateRasterizerState(&rd, &S.rs));

    D3D11_BUFFER_DESC b{};
    b.ByteWidth = (UINT)kVBBytes;
    b.Usage = D3D11_USAGE_DYNAMIC;
    b.BindFlags = D3D11_BIND_VERTEX_BUFFER;
    b.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;
    ok = ok && SUCCEEDED(S.dev->CreateBuffer(&b, nullptr, &S.vb));
    D3D11_BUFFER_DESC c{};
    c.ByteWidth = sizeof(CB);
    c.Usage = D3D11_USAGE_DEFAULT;
    c.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
    ok = ok && SUCCEEDED(S.dev->CreateBuffer(&c, nullptr, &S.cb));

    ok = ok && make_tex(1024, 512, DXGI_FORMAT_R16_UINT, D3D11_BIND_SHADER_RESOURCE, D3D11_USAGE_DEFAULT, 0, &S.up);
    ok = ok && SUCCEEDED(S.dev->CreateShaderResourceView(S.up, nullptr, &S.up_srv));
    ok = ok && make_tex(1024, 512, DXGI_FORMAT_R16_UINT, D3D11_BIND_RENDER_TARGET, D3D11_USAGE_DEFAULT, 0, &S.nat);
    ok = ok && SUCCEEDED(S.dev->CreateRenderTargetView(S.nat, nullptr, &S.nat_rtv));
    ok = ok && make_tex(1024, 512, DXGI_FORMAT_R16_UINT, 0, D3D11_USAGE_STAGING, D3D11_CPU_ACCESS_READ, &S.nat_stage);
    D3D11_TEXTURE1D_DESC cd{};
    cd.Width = 256;
    cd.MipLevels = 1;
    cd.ArraySize = 1;
    cd.Format = DXGI_FORMAT_R8_UNORM;
    cd.Usage = D3D11_USAGE_DEFAULT;
    cd.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    ok = ok && SUCCEEDED(S.dev->CreateTexture1D(&cd, nullptr, &S.curve));
    ok = ok && SUCCEEDED(S.dev->CreateShaderResourceView(S.curve, nullptr, &S.curve_srv));
    ok = ok && make_tex(2048, 2048, DXGI_FORMAT_R8G8B8A8_UNORM, D3D11_BIND_SHADER_RESOURCE, D3D11_USAGE_DEFAULT, 0, &S.atlas);
    ok = ok && SUCCEEDED(S.dev->CreateShaderResourceView(S.atlas, nullptr, &S.atlas_srv));

    // any whole scale the card can hold (Direct3D 10-level cards: 8192 pixels, so up to 8x)
    const int max_scale = S.dev->GetFeatureLevel() >= D3D_FEATURE_LEVEL_11_0 ? 16 : 8;
    S.max_scale = std::min(8, max_scale);
    S.scale = std::clamp(scale, 1, S.max_scale);
    S.VW = 1024 * S.scale;
    S.VH = 512 * S.scale;
    ok = ok && create_scaled();
    if (!ok) {
        if (why.empty()) why = "cannot create the video memory on the graphics card";
        shutdown_all();
        return false;
    }
    memset(S.dirty, 0, sizeof S.dirty);
    S.any_dirty = false;
    S.on = true;
    S.own = false;
    S.verts.reserve(65536);
    return true;
}

void release() {
    if (!S.on) return;
    flush();
    if (S.own) {
        unbind_srvs();
        ID3D11RenderTargetView* none = nullptr;
        S.ctx->OMSetRenderTargets(1, &none, nullptr);
        GT_SDL_D3D11Restore(S.sdl);
        S.own = false;
    }
}

void set_true_color(bool on) {
    if (!S.on || S.opt.true_color == on) return;
    flush();
    S.opt.true_color = on;
}

void triangle(const Prim& p, const Vtx& a, const Vtx& b, const Vtx& c) {
    if (!S.on) return;
    GV v[3] = {gv(p, a), gv(p, b), gv(p, c)};
    const float k = 1.0f / (float)S.scale;
    const int x0 = (int)std::floor(std::min({a.x, b.x, c.x}) * k), y0 = (int)std::floor(std::min({a.y, b.y, c.y}) * k);
    const int x1 = (int)std::ceil(std::max({a.x, b.x, c.x}) * k) + 1, y1 = (int)std::ceil(std::max({a.y, b.y, c.y}) * k) + 1;
    emit(p, v, 3, x0, y0, x1, y1);
}

void rect(const Prim& p, int x, int y, int w, int h, int r, int g, int b, int u, int v) {
    if (!S.on || w <= 0 || h <= 0) return;
    const float s = (float)S.scale;
    Vtx base{x * s, y * s, 1, r, g, b, (float)u, (float)v};
    Vtx br = base;
    br.x = (x + w) * s;
    br.y = (y + h) * s;
    br.u = (float)(u + w);
    br.v = (float)(v + h);
    // pixel centers are offset by half a pixel in the vertex shader: the quad's edges sit
    // half a pixel before the first and last sample point
    GV a = gv(p, base), d = gv(p, br), b2 = a, c2 = a;
    a.x -= 0.5f; a.y -= 0.5f; d.x -= 0.5f; d.y -= 0.5f;
    b2 = a; b2.x = d.x; b2.u = d.u;
    c2 = a; c2.y = d.y; c2.v = d.v;
    // UVs at the quad corners are those of the sample points half a pixel inside
    const float du = 0.5f / s;
    a.u -= du; a.v -= du; b2.u = d.u - du; b2.v = a.v; c2.u = a.u; c2.v = d.v - du; d.u -= du; d.v -= du;
    GV q[6] = {a, b2, c2, b2, d, c2};
    emit(p, q, 6, x, y, x + w, y + h);
}

void line(const Prim& p, const Vtx& a, const Vtx& b) {
    if (!S.on) return;
    const float s = (float)S.scale;
    if (p.smooth_line && S.scale > 1) {
        // HD: a band one native pixel wide along the true direction of the line, from the centre
        // of its first pixel to the centre of its last, instead of a staircase of pixel blocks
        const float h = s * 0.5f;
        const float ax = a.x + h - 0.5f, ay = a.y + h - 0.5f, bx = b.x + h - 0.5f, by = b.y + h - 0.5f;
        float ux = bx - ax, uy = by - ay;
        const float len = std::sqrt(ux * ux + uy * uy);
        if (len < 0.5f) { ux = 1; uy = 0; } else { ux /= len; uy /= len; }
        const float nx = -uy * h, ny = ux * h, ex = ux * h, ey = uy * h;
        Vtx q[4] = {a, a, b, b};
        q[0].x = ax - ex + nx; q[0].y = ay - ey + ny;
        q[1].x = ax - ex - nx; q[1].y = ay - ey - ny;
        q[2].x = bx + ex + nx; q[2].y = by + ey + ny;
        q[3].x = bx + ex - nx; q[3].y = by + ey - ny;
        GV v[6];
        const int order[6] = {0, 1, 2, 1, 3, 2};
        for (int i = 0; i < 6; i++) v[i] = gv(p, q[order[i]]);
        const float k = 1.0f / s;
        const int x0 = (int)std::floor(std::min(a.x, b.x) * k) - 1, y0 = (int)std::floor(std::min(a.y, b.y) * k) - 1;
        const int x1 = (int)std::floor(std::max(a.x, b.x) * k) + 3, y1 = (int)std::floor(std::max(a.y, b.y) * k) + 3;
        emit(p, v, 6, x0, y0, x1, y1);
        return;
    }
    const float dx = b.x - a.x, dy = b.y - a.y;
    Vtx q[4];
    if (std::fabs(dx) >= std::fabs(dy)) {
        const Vtx& l = dx >= 0 ? a : b;
        const Vtx& r = dx >= 0 ? b : a;
        q[0] = l; q[1] = r; q[1].x += s; q[2] = l; q[2].y += s; q[3] = r; q[3].x += s; q[3].y += s;
    } else {
        const Vtx& t = dy >= 0 ? a : b;
        const Vtx& bo = dy >= 0 ? b : a;
        q[0] = t; q[1] = t; q[1].x += s; q[2] = bo; q[2].y += s; q[3] = bo; q[3].x += s; q[3].y += s;
    }
    GV v[6];
    const int order[6] = {0, 1, 2, 1, 3, 2};
    for (int i = 0; i < 6; i++) {
        v[i] = gv(p, q[order[i]]);
        v[i].x -= 0.5f;
        v[i].y -= 0.5f;
    }
    const float k = 1.0f / s;
    const int x0 = (int)std::floor(std::min(a.x, b.x) * k), y0 = (int)std::floor(std::min(a.y, b.y) * k);
    const int x1 = (int)std::floor(std::max(a.x, b.x) * k) + 2, y1 = (int)std::floor(std::max(a.y, b.y) * k) + 2;
    emit(p, v, 6, x0, y0, x1, y1);
}

void fill(int x, int y, int w, int h, uint32_t rgb24, uint16_t rgb15) {
    if (!S.on || w <= 0 || h <= 0) return;
    uint32_t col;
    if (S.opt.true_color) {
        col = rgb24 & 0xFFFFFF;
    } else {
        auto ex = [](uint32_t c) { return (c << 3) | (c >> 2); };
        col = ex(rgb15 & 31) | ex((rgb15 >> 5) & 31) << 8 | ex((rgb15 >> 10) & 31) << 16;
    }
    col |= 0xFF000000u;
    Key k{};
    k.blend = BL_NONE;
    k.pass = 0;
    k.sten = ST_OFF;
    k.sc = D3D11_RECT{0, 0, S.VW, S.VH};
    use_key(k);
    S.batch_breaks_stencil = true;
    x &= 1023;
    y &= 511;
    w = std::min(w, 1024);
    h = std::min(h, 512);
    const float s = (float)S.scale;
    auto piece = [&](int px, int py, int pw, int ph) {
        if (pw <= 0 || ph <= 0) return;
        const size_t at = S.verts.size();
        // fills keep the 24-bit color exactly: no dithering, no texture (flags 0)
        quad(S.verts, px * s - 0.5f, py * s - 0.5f, (px + pw) * s - 0.5f, (py + ph) * s - 0.5f, 0, 0, 0, 0, col);
        for (size_t i = at; i < S.verts.size(); i++) S.verts[i].p[3] = 0;
        mark_dirty(px, py, px + pw, py + ph);
    };
    const int w0 = std::min(w, 1024 - x), h0 = std::min(h, 512 - y);
    piece(x, y, w0, h0);
    piece(0, y, w - w0, h0);
    piece(x, 0, w0, h - h0);
    piece(0, 0, w - w0, h - h0);
}

// one pass of a full-screen-like operation into VRAM (upload or copy), split at the VRAM edges
static void vram_pass(ID3D11PixelShader* ps, ID3D11ShaderResourceView* srv, int slot, int x, int y, int w, int h, float u0,
                      float v0, float uscale, bool mask_set, bool mask_check) {
    flush();
    begin();
    const bool check = mask_check && ensure_ds();
    if (check && !S.stencil_valid) rebuild_stencil();
    unbind_srvs();
    S.ctx->OMSetRenderTargets(1, &S.vram_rtv, check ? S.dsv : nullptr);
    S.ctx->PSSetShaderResources(slot, 1, &srv);
    viewport(S.VW, S.VH);
    scissor(0, 0, S.VW, S.VH);
    int area[4] = {mask_set ? 1 : 0, 0, 0, 0};
    set_cb((float)S.VW, (float)S.VH, 0, area);
    S.ctx->PSSetShader(ps, nullptr, 0);
    S.ctx->OMSetBlendState(S.bs_none, nullptr, 0xFFFFFFFF);
    set_stencil(check ? (mask_set ? ST_CHECK_SET : ST_CHECK) : ST_OFF);
    std::vector<GV> q;
    const float s = (float)S.scale;
    x &= 1023;
    y &= 511;
    w = std::min(w, 1024);
    h = std::min(h, 512);
    auto piece = [&](int px, int py, int pw, int ph, int ox, int oy) {
        if (pw <= 0 || ph <= 0) return;
        // source coordinates follow the destination: native for uploads, internal for copies
        const float a = u0 + ox * uscale, b = v0 + oy * uscale;
        quad(q, px * s - 0.5f, py * s - 0.5f, (px + pw) * s - 0.5f, (py + ph) * s - 0.5f, a, b, a + pw * uscale, b + ph * uscale);
        mark_dirty(px, py, px + pw, py + ph);
    };
    const int w0 = std::min(w, 1024 - x), h0 = std::min(h, 512 - y);
    piece(x, y, w0, h0, 0, 0);
    piece(0, y, w - w0, h0, w0, 0);
    piece(x, 0, w0, h - h0, 0, h0);
    piece(0, 0, w - w0, h - h0, w0, h0);
    draw_verts(q.data(), q.size());
    unbind_srvs();
    if (!check || !mask_set) S.stencil_valid = false;
}

void upload(int x, int y, int w, int h, const uint16_t* data, bool mask_set, bool mask_check) {
    if (!S.on || w <= 0 || h <= 0) return;
    flush();
    begin();
    w = std::min(w, 1024);
    h = std::min(h, 512);
    D3D11_BOX box{0, 0, 0, (UINT)w, (UINT)h, 1};
    unbind_srvs();
    S.ctx->UpdateSubresource(S.up, 0, &box, data, (UINT)(w * 2), 0);
    // UVs are native texels of the upload; at scale S each covers S x S pixels
    vram_pass(S.ps_upload, S.up_srv, 1, x, y, w, h, 0.0f, 0.0f, 1.0f, mask_set, mask_check);
}

void copy(int sx, int sy, int dx, int dy, int w, int h, bool mask_set, bool mask_check) {
    if (!S.on || w <= 0 || h <= 0) return;
    need(sx, sy, w, h);
    // the source is read from the copy: refresh it if the destination overlaps (the copy is
    // then exact even when source and destination overlap)
    sync_copy();
    vram_pass(S.ps_copy, S.vcopy_srv, 0, dx, dy, w, h, (float)((sx & 1023) * S.scale), (float)((sy & 511) * S.scale),
              (float)S.scale, mask_set, mask_check);
}

void read(int x, int y, int w, int h, uint16_t* out) {
    if (!S.on || w <= 0 || h <= 0) return;
    flush();
    begin();
    unbind_srvs();
    S.ctx->OMSetRenderTargets(1, &S.nat_rtv, nullptr);
    S.ctx->PSSetShaderResources(0, 1, &S.vram_srv);
    viewport(1024, 512);
    scissor(0, 0, 1024, 512);
    int area[4] = {0, 0, 0, 0};
    set_cb(1024.0f, 512.0f, 0, area);
    S.ctx->PSSetShader(S.ps_read, nullptr, 0);
    S.ctx->OMSetBlendState(S.bs_none, nullptr, 0xFFFFFFFF);
    S.ctx->OMSetDepthStencilState(S.dss_off, 0);
    x &= 1023;
    y &= 511;
    w = std::min(w, 1024);
    h = std::min(h, 512);
    std::vector<GV> q;
    struct Piece { int x, y, w, h, ox, oy; };
    const int w0 = std::min(w, 1024 - x), h0 = std::min(h, 512 - y);
    const Piece pieces[4] = {{x, y, w0, h0, 0, 0}, {0, y, w - w0, h0, w0, 0}, {x, 0, w0, h - h0, 0, h0},
                             {0, 0, w - w0, h - h0, w0, h0}};
    for (const Piece& pc : pieces)
        if (pc.w > 0 && pc.h > 0)
            quad(q, pc.x - 0.5f, pc.y - 0.5f, pc.x + pc.w - 0.5f, pc.y + pc.h - 0.5f, 0, 0, 0, 0);
    draw_verts(q.data(), q.size());
    unbind_srvs();
    ID3D11RenderTargetView* none = nullptr;
    S.ctx->OMSetRenderTargets(1, &none, nullptr);
    S.ctx->CopyResource(S.nat_stage, S.nat);
    D3D11_MAPPED_SUBRESOURCE m;
    if (FAILED(S.ctx->Map(S.nat_stage, 0, D3D11_MAP_READ, 0, &m))) return;
    for (const Piece& pc : pieces) {
        if (pc.w <= 0 || pc.h <= 0) continue;
        for (int r = 0; r < pc.h; r++) {
            const uint16_t* row = (const uint16_t*)((const uint8_t*)m.pData + (size_t)(pc.y + r) * m.RowPitch) + pc.x;
            memcpy(out + (size_t)(pc.oy + r) * w + pc.ox, row, (size_t)pc.w * 2);
        }
    }
    S.ctx->Unmap(S.nat_stage, 0);
    S.st.readbacks++;
}

static bool display_pass(ID3D11RenderTargetView* rtv, int tw, int th, int x, int y, const Grade& grade) {
    flush();
    begin();
    float gr[4] = {0, 0, 0, 0};
    if (grade.on && grade.curve) {
        if (!S.curve_loaded || memcmp(S.curve_now, grade.curve, 256) != 0) {
            memcpy(S.curve_now, grade.curve, 256);
            S.ctx->UpdateSubresource(S.curve, 0, nullptr, S.curve_now, 256, 0);
            S.curve_loaded = true;
        }
        gr[0] = (float)grade.saturation;
        gr[1] = (float)grade.vibrance;
        gr[2] = 1.0f;
    }
    unbind_srvs();
    S.ctx->OMSetRenderTargets(1, &rtv, nullptr);
    ID3D11ShaderResourceView* srv[3] = {S.vram_srv, nullptr, S.curve_srv};
    S.ctx->PSSetShaderResources(0, 3, srv);
    viewport(tw, th);
    scissor(0, 0, tw, th);
    int area[4] = {(x & 1023) * S.scale, (y & 511) * S.scale, 0, 0};
    set_cb((float)tw, (float)th, 0, area, gr);
    S.ctx->PSSetShader(S.ps_display, nullptr, 0);
    S.ctx->OMSetBlendState(S.bs_none, nullptr, 0xFFFFFFFF);
    S.ctx->OMSetDepthStencilState(S.dss_off, 0);
    std::vector<GV> q;
    quad(q, -0.5f, -0.5f, tw - 0.5f, th - 0.5f, 0, 0, 0, 0);
    draw_verts(q.data(), q.size());
    unbind_srvs();
    return true;
}

bool present(SDL_Texture* target, int x, int y, int w, int h, const Grade& grade) {
    if (!S.on || !target) return false;
    ID3D11RenderTargetView* rtv = (ID3D11RenderTargetView*)GT_SDL_D3D11TargetView(target);
    if (!rtv) return false;
    display_pass(rtv, w * S.scale, h * S.scale, x, y, grade);
    release();
    return true;
}

bool present_cpu(uint32_t* dst, int pitch_px, int x, int y, int w, int h, const Grade& grade) {
    if (!S.on) return false;
    const int tw = w * S.scale, th = h * S.scale;
    if (!S.disp || S.disp_w != tw || S.disp_h != th) {
        rel(S.disp_rtv);
        rel(S.disp);
        rel(S.disp_stage);
        if (!make_tex(tw, th, DXGI_FORMAT_B8G8R8A8_UNORM, D3D11_BIND_RENDER_TARGET, D3D11_USAGE_DEFAULT, 0, &S.disp)
            || FAILED(S.dev->CreateRenderTargetView(S.disp, nullptr, &S.disp_rtv))
            || !make_tex(tw, th, DXGI_FORMAT_B8G8R8A8_UNORM, 0, D3D11_USAGE_STAGING, D3D11_CPU_ACCESS_READ, &S.disp_stage)) {
            rel(S.disp_rtv);
            rel(S.disp);
            rel(S.disp_stage);
            return false;
        }
        S.disp_w = tw;
        S.disp_h = th;
    }
    display_pass(S.disp_rtv, tw, th, x, y, grade);
    ID3D11RenderTargetView* none = nullptr;
    S.ctx->OMSetRenderTargets(1, &none, nullptr);
    S.ctx->CopyResource(S.disp_stage, S.disp);
    D3D11_MAPPED_SUBRESOURCE m;
    bool ok = SUCCEEDED(S.ctx->Map(S.disp_stage, 0, D3D11_MAP_READ, 0, &m));
    if (ok) {
        for (int r = 0; r < th; r++)
            memcpy(dst + (size_t)r * pitch_px, (const uint8_t*)m.pData + (size_t)r * m.RowPitch, (size_t)tw * 4);
        S.ctx->Unmap(S.disp_stage, 0);
    }
    S.st.readbacks++;
    release();
    return ok;
}

uint32_t font_generation() { return S.atlas_gen; }

bool image_put(int w, int h, const uint8_t* rgba, int& ax, int& ay) {
    if (!S.on || w <= 0 || h <= 0 || w > 2048 || h > 2048) return false;
    if (S.atlas_x + w > 2048) {
        S.atlas_x = 0;
        S.atlas_y += S.atlas_row;
        S.atlas_row = 0;
    }
    if (S.atlas_y + h > 2048) {
        flush();
        S.atlas_x = S.atlas_y = S.atlas_row = 0;
        S.atlas_gen++;
        return false;
    }
    flush();
    begin();
    D3D11_BOX box{(UINT)S.atlas_x, (UINT)S.atlas_y, 0, (UINT)(S.atlas_x + w), (UINT)(S.atlas_y + h), 1};
    unbind_srvs();
    S.ctx->UpdateSubresource(S.atlas, 0, &box, rgba, (UINT)(w * 4), 0);
    ax = S.atlas_x;
    ay = S.atlas_y;
    S.atlas_x += w;
    S.atlas_row = std::max(S.atlas_row, h);
    return true;
}

void image_rect(const Prim& p, int x, int y, int w, int h, int r, int g, int b, int ax, int ay) {
    if (!S.on || w <= 0 || h <= 0) return;
    const float s = (float)S.scale;
    Prim q = p;
    q.textured = false;
    q.semi = false;
    Vtx base{x * s, y * s, 1, r, g, b, (float)ax, (float)ay};
    GV a = gv(q, base);
    a.p[3] = 65536u | (p.raw ? 2u : 0u) | (p.mask_set ? 64u : 0u);
    a.x -= 0.5f; a.y -= 0.5f; a.u -= 0.5f; a.v -= 0.5f;
    GV d = a;
    d.x += w * s; d.y += h * s; d.u += w * s; d.v += h * s;
    GV b2 = a, c2 = a;
    b2.x = d.x; b2.u = d.u;
    c2.y = d.y; c2.v = d.v;
    GV v[6] = {a, b2, c2, b2, d, c2};
    emit(q, v, 6, x, y, x + w, y + h);
}

bool font_put(int w, int h, const uint8_t* coverage, int& ax, int& ay) {
    if (!S.on || w <= 0 || h <= 0 || w > 2048 || h > 2048) return false;
    if (S.atlas_x + w > 2048) {
        S.atlas_x = 0;
        S.atlas_y += S.atlas_row;
        S.atlas_row = 0;
    }
    if (S.atlas_y + h > 2048) {
        // full: start over (glyphs are uploaded again as they are drawn)
        flush();
        S.atlas_x = S.atlas_y = S.atlas_row = 0;
        S.atlas_gen++;
        return false;
    }
    std::vector<uint8_t> rgba((size_t)w * h * 4);
    for (size_t i = 0; i < (size_t)w * h; i++) {
        rgba[i * 4] = coverage[i * 3];
        rgba[i * 4 + 1] = coverage[i * 3 + 1];
        rgba[i * 4 + 2] = coverage[i * 3 + 2];
        rgba[i * 4 + 3] = 255;
    }
    flush();
    begin();
    D3D11_BOX box{(UINT)S.atlas_x, (UINT)S.atlas_y, 0, (UINT)(S.atlas_x + w), (UINT)(S.atlas_y + h), 1};
    unbind_srvs();
    S.ctx->UpdateSubresource(S.atlas, 0, &box, rgba.data(), (UINT)(w * 4), 0);
    ax = S.atlas_x;
    ay = S.atlas_y;
    S.atlas_x += w;
    S.atlas_row = std::max(S.atlas_row, h);
    return true;
}

void font_rect(const Prim& p, int x, int y, int w, int h, int r, int g, int b, int ax, int ay, const uint16_t colors[3]) {
    if (!S.on || w <= 0 || h <= 0) return;
    const float s = (float)S.scale;
    Prim q = p;
    q.textured = false;  // reads the atlas, not VRAM
    q.semi = false;
    Vtx base{x * s, y * s, 1, r, g, b, (float)ax, (float)ay};
    GV a = gv(q, base);
    a.p[0] = (uint32_t)colors[0] | (uint32_t)colors[1] << 16;
    a.p[1] = colors[2];
    a.p[2] = 0;
    a.p[3] = 1024u | (p.raw ? 2u : 0u) | (p.mask_set ? 64u : 0u);
    // one atlas texel per internal pixel; corners half a pixel before the first sample point
    a.x -= 0.5f; a.y -= 0.5f; a.u -= 0.5f; a.v -= 0.5f;
    GV d = a;
    d.x += w * s; d.y += h * s; d.u += w * s; d.v += h * s;
    GV b2 = a, c2 = a;
    b2.x = d.x; b2.u = d.u;
    c2.y = d.y; c2.v = d.v;
    GV v[6] = {a, b2, c2, b2, d, c2};
    emit(q, v, 6, x, y, x + w, y + h);
}

bool set_scale(int scale) {
    if (!S.on) return false;
    scale = std::clamp(scale, 1, S.max_scale);
    if (scale == S.scale) return true;
    // keep the picture: read the native VRAM, rebuild at the new scale and write it back
    std::vector<uint16_t> keep((size_t)1024 * 512);
    read(0, 0, 1024, 512, keep.data());
    begin();
    unbind_srvs();
    ID3D11RenderTargetView* none = nullptr;
    S.ctx->OMSetRenderTargets(1, &none, nullptr);
    // the old surfaces stay until the new ones exist: if the graphics card has no memory for
    // the new scale, the game goes on at the old one
    ID3D11Texture2D *old_vram = S.vram, *old_vcopy = S.vcopy, *old_ds = S.ds;
    ID3D11RenderTargetView* old_rtv = S.vram_rtv;
    ID3D11ShaderResourceView *old_srv = S.vram_srv, *old_csrv = S.vcopy_srv;
    ID3D11DepthStencilView* old_dsv = S.dsv;
    const int old_scale = S.scale;
    const bool old_stencil = S.stencil_valid;
    S.vram = S.vcopy = S.ds = nullptr;
    S.vram_rtv = nullptr;
    S.vram_srv = S.vcopy_srv = nullptr;
    S.dsv = nullptr;
    auto dims = [](int k) {
        S.scale = k;
        S.VW = 1024 * k;
        S.VH = 512 * k;
    };
    dims(scale);
    const char* test_fail_scale = SDL_getenv("GT_TEST_FAIL_GPU_SCALE");
    const bool simulate_failure = test_fail_scale && SDL_atoi(test_fail_scale) == scale;
    if (simulate_failure || !create_scaled()) {
        release_scaled();
        dims(old_scale);
        S.vram = old_vram; S.vcopy = old_vcopy; S.ds = old_ds;
        S.vram_rtv = old_rtv; S.vram_srv = old_srv; S.vcopy_srv = old_csrv; S.dsv = old_dsv;
        S.stencil_valid = old_stencil;
        LOGW("graphics card: no memory for %dx (%dx%d); staying at %dx", scale, 1024 * scale, 512 * scale, S.scale);
        return false;
    }
    rel(old_rtv); rel(old_srv); rel(old_csrv); rel(old_dsv); rel(old_vram); rel(old_vcopy); rel(old_ds);
    memset(S.dirty, 0, sizeof S.dirty);
    S.any_dirty = false;
    S.cb_loaded = false;
    upload(0, 0, 1024, 512, keep.data(), false, false);
    sync_copy();
    return true;
}

int scale() { return S.scale; }

std::string describe(SDL_Renderer* renderer) {
    std::string name;
    SDL_RendererInfo info{};
    if (!renderer || SDL_GetRendererInfo(renderer, &info) != 0 || strcmp(info.name, "direct3d11") != 0) return name;
    ID3D11Device* dev = SDL_RenderGetD3D11Device(renderer);
    if (!dev) return name;
    IDXGIDevice* dxgi = nullptr;
    IDXGIAdapter* ad = nullptr;
    DXGI_ADAPTER_DESC desc{};
    if (SUCCEEDED(dev->QueryInterface(__uuidof(IDXGIDevice), (void**)&dxgi)) && SUCCEEDED(dxgi->GetAdapter(&ad))
        && SUCCEEDED(ad->GetDesc(&desc))) {
        char text[160] = "";
        WideCharToMultiByte(CP_UTF8, 0, desc.Description, -1, text, sizeof text, nullptr, nullptr);
        name = text;
    }
    if (ad) ad->Release();
    if (dxgi) dxgi->Release();
    dev->Release();
    return name;
}

}  // namespace hw
}  // namespace psx

#else  // not Windows: the processor draws

namespace psx {
namespace hw {
bool start(SDL_Renderer*, int, const Options&, int, std::string& why) {
    why = "only available on Windows (Direct3D 11)";
    return false;
}
bool active() { return false; }
const char* adapter() { return ""; }
bool set_scale(int) { return false; }
int scale() { return 1; }
void stop() {}
bool lost() { return false; }
std::string describe(SDL_Renderer*) { return std::string(); }
void set_true_color(bool) {}
void triangle(const Prim&, const Vtx&, const Vtx&, const Vtx&) {}
void rect(const Prim&, int, int, int, int, int, int, int, int, int) {}
void line(const Prim&, const Vtx&, const Vtx&) {}
void fill(int, int, int, int, uint32_t, uint16_t) {}
void copy(int, int, int, int, int, int, bool, bool) {}
void upload(int, int, int, int, const uint16_t*, bool, bool) {}
void read(int, int, int, int, uint16_t*) {}
bool present(SDL_Texture*, int, int, int, int, const Grade&) { return false; }
bool present_cpu(uint32_t*, int, int, int, int, int, const Grade&) { return false; }
uint32_t font_generation() { return 0; }
bool font_put(int, int, const uint8_t*, int&, int&) { return false; }
void font_rect(const Prim&, int, int, int, int, int, int, int, int, int, const uint16_t*) {}
bool image_put(int, int, const uint8_t*, int&, int&) { return false; }
void image_rect(const Prim&, int, int, int, int, int, int, int, int, int) {}
void release() {}
Stats stats() { return Stats{}; }
}  // namespace hw
}  // namespace psx

#endif
