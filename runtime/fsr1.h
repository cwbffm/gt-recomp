#pragma once

#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <condition_variable>
#include <functional>
#include <mutex>
#include <thread>
#include <vector>

// Scalar C++ adaptation of AMD FidelityFX FSR 1 EASU and RCAS.
// Copyright (c) 2021 Advanced Micro Devices, Inc.
// See LICENSE-FidelityFX-FSR1.txt for the MIT license.
namespace fsr1 {

struct Color {
    float r, g, b;
    float luma() const { return .5f * (r + b) + g; }
};

inline Color unpack(uint32_t pixel) {
    return {float((pixel >> 16) & 255), float((pixel >> 8) & 255), float(pixel & 255)};
}

inline uint32_t pack(Color color) {
    const auto channel = [](float value) { return (uint32_t)std::clamp(int(value + .5f), 0, 255); };
    return 0xff000000u | channel(color.r) << 16 | channel(color.g) << 8 | channel(color.b);
}

inline float gradient_ratio(float direction, float first, float second) {
    const float divisor = std::max(std::abs(first), std::abs(second));
    if (divisor == 0) return 0;
    const float ratio = std::min(1.0f, std::abs(direction) / divisor);
    return ratio * ratio;
}

inline uint32_t easu_pixel(const uint32_t* src, int pitch, int w, int h, float sx, float sy) {
    const int x = (int)std::floor(sx), y = (int)std::floor(sy);
    const float px = sx - x, py = sy - y;
    constexpr std::array<int, 12> tx{0, 1, -1, 0, 1, 2, -1, 0, 1, 2, 0, 1};
    constexpr std::array<int, 12> ty{-1, -1, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2};
    const int columns[] = {std::clamp(x - 1, 0, w - 1), std::clamp(x, 0, w - 1),
        std::clamp(x + 1, 0, w - 1), std::clamp(x + 2, 0, w - 1)};
    const uint32_t* rows[] = {src + (size_t)std::clamp(y - 1, 0, h - 1) * pitch,
        src + (size_t)std::clamp(y, 0, h - 1) * pitch, src + (size_t)std::clamp(y + 1, 0, h - 1) * pitch,
        src + (size_t)std::clamp(y + 2, 0, h - 1) * pitch};
    Color taps[12];
    for (int i = 0; i < 12; ++i) taps[i] = unpack(rows[ty[i] + 1][columns[tx[i] + 1]]);
    float dx = 0, dy = 0, length = 0;
    const auto direction = [&](float weight, int a, int b, int c, int d, int e) {
        const float la = taps[a].luma(), lb = taps[b].luma(), lc = taps[c].luma();
        const float ld = taps[d].luma(), le = taps[e].luma();
        const float gx = ld - lb, gy = le - la;
        dx += gx * weight;
        dy += gy * weight;
        length += weight * (gradient_ratio(gx, ld - lc, lc - lb) + gradient_ratio(gy, le - lc, lc - la));
    };
    direction((1 - px) * (1 - py), 0, 2, 3, 4, 7);
    direction(px * (1 - py), 1, 3, 4, 5, 8);
    direction((1 - px) * py, 3, 6, 7, 8, 10);
    direction(px * py, 4, 7, 8, 9, 11);
    const float norm = dx * dx + dy * dy;
    if (norm < 1.0f / 32768.0f) { dx = 1; dy = 0; }
    else { const float inv = 1 / std::sqrt(norm); dx *= inv; dy *= inv; }
    length *= .5f;
    length *= length;
    const float stretch = 1 / std::max(std::abs(dx), std::abs(dy));
    const float lenx = 1 + (stretch - 1) * length, leny = 1 - .5f * length;
    const float lobe = .5f + (.21f - .5f) * length, limit = 1 / lobe;
    Color total{};
    float sum = 0;
    for (int i = 0; i < 12; ++i) {
        const float ox = tx[i] - px, oy = ty[i] - py;
        const float rx = (ox * dx + oy * dy) * lenx, ry = (-ox * dy + oy * dx) * leny;
        const float distance = std::min(rx * rx + ry * ry, limit);
        const float base = .4f * distance - 1, window = lobe * distance - 1;
        const float weight = (1.5625f * base * base - .5625f) * window * window;
        total.r += taps[i].r * weight;
        total.g += taps[i].g * weight;
        total.b += taps[i].b * weight;
        sum += weight;
    }
    const auto resolve = [&](float Color::*channel) {
        const float lo = std::min({taps[3].*channel, taps[4].*channel, taps[7].*channel, taps[8].*channel});
        const float hi = std::max({taps[3].*channel, taps[4].*channel, taps[7].*channel, taps[8].*channel});
        return std::clamp(total.*channel / sum, lo, hi);
    };
    return pack({resolve(&Color::r), resolve(&Color::g), resolve(&Color::b)});
}

inline uint32_t rcas_pixel(Color center, Color up, Color down, Color left, Color right) {
    const auto channel_lobe = [&](float Color::*channel) {
        const float lo = std::min({up.*channel, down.*channel, left.*channel, right.*channel});
        const float hi = std::max({up.*channel, down.*channel, left.*channel, right.*channel});
        const float min_hit = hi > 0 ? -std::min(lo, center.*channel) / (4 * hi) : 0;
        const float max_hit = lo < 255 ? (255 - std::max(hi, center.*channel)) / (4 * (lo - 255)) : 0;
        return std::max(min_hit, max_hit);
    };
    // 0.5 stops of attenuation, with the reference RCAS clamp.
    const float lobe = std::clamp(std::max({channel_lobe(&Color::r), channel_lobe(&Color::g),
        channel_lobe(&Color::b)}), -.1875f, 0.0f) * .70710678f;
    const float norm = 1 / (1 + 4 * lobe);
    const auto resolve = [&](float Color::*channel) {
        return (center.*channel + lobe * (up.*channel + down.*channel + left.*channel + right.*channel)) * norm;
    };
    return pack({resolve(&Color::r), resolve(&Color::g), resolve(&Color::b)});
}

// The pool is used only by the frontend thread and only while FSR is selected.
class Rows {
    std::mutex mutex;
    std::condition_variable ready, finished;
    std::vector<std::thread> workers;
    std::function<void(int)> pass;
    unsigned generation = 0, pending = 0;
    int height = 0;
    bool stop = false;

    void worker(unsigned index) {
        std::unique_lock lock(mutex);
        unsigned seen = 0;
        while (true) {
            ready.wait(lock, [&] { return stop || seen != generation; });
            if (stop) return;
            seen = generation;
            const int step = int(workers.size());
            lock.unlock();
            for (int y = int(index); y < height; y += step) pass(y);
            lock.lock();
            if (--pending == 0) finished.notify_one();
        }
    }

public:
    Rows() {
        const unsigned count = std::clamp(std::thread::hardware_concurrency(), 1u, 8u);
        for (unsigned i = 0; i < count; ++i) workers.emplace_back([this, i] { worker(i); });
    }

    ~Rows() {
        {
            std::lock_guard lock(mutex);
            stop = true;
        }
        ready.notify_all();
        for (auto& worker : workers) worker.join();
    }

    void run(int rows, std::function<void(int)> function) {
        std::unique_lock lock(mutex);
        height = rows;
        pass = std::move(function);
        pending = (unsigned)workers.size();
        ++generation;
        ready.notify_all();
        finished.wait(lock, [&] { return pending == 0; });
    }
};

inline void upscale(std::vector<uint32_t>& output, const uint32_t* src, int pitch, int w, int h,
                    int out_w, int out_h) {
    static std::vector<uint32_t> edges;
    static Rows rows;
    const size_t count = (size_t)out_w * out_h;
    edges.resize(count);
    output.resize(count);
    const float sx = float(w) / out_w, sy = float(h) / out_h;
    rows.run(out_h, [&](int y) {
        for (int x = 0; x < out_w; ++x)
            edges[(size_t)y * out_w + x] = easu_pixel(src, pitch, w, h, (x + .5f) * sx - .5f, (y + .5f) * sy - .5f);
    });
    rows.run(out_h, [&](int y) {
        const auto* row = edges.data() + (size_t)y * out_w;
        const auto* up = edges.data() + (size_t)std::max(0, y - 1) * out_w;
        const auto* down = edges.data() + (size_t)std::min(out_h - 1, y + 1) * out_w;
        for (int x = 0; x < out_w; ++x)
            output[(size_t)y * out_w + x] = rcas_pixel(unpack(row[x]), unpack(up[x]), unpack(down[x]),
                unpack(row[std::max(0, x - 1)]), unpack(row[std::min(out_w - 1, x + 1)]));
    });
}

}
