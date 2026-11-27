// SDL2 frontend: window/video, audio, input, pacing, and startup.
#include <SDL.h>
#ifdef _WIN32
#include <windows.h>
#include <SDL_syswm.h>
#include <SDL_system.h>
#endif

#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstring>
#include <filesystem>
#include <string>
#include <thread>
#include <vector>

#include "pgxp.h"
#include "psx.h"
#include "state.h"

extern "C" FILE* g_trace_file;
extern "C" long long g_break_cycles;
extern bool arcade_manufacturers_enabled;
extern bool simulation_credits_enabled;

namespace psx {

#ifdef GT_ACHIEVEMENTS
void ra_init(); void ra_frame(); void ra_reset(); void ra_finish();
#endif
bool g_quit = false;
std::string g_data_dir = ".";

#ifdef _WIN32
// Laptops with two graphics cards: the NVIDIA (Optimus) and AMD (switchable graphics) drivers run
// a program that exports these on the dedicated card. Windows 10 and later also get it from the
// renderer, which asks for the fastest card (SDL_render_d3d11.c).
extern "C" __declspec(dllexport) unsigned long NvOptimusEnablement = 1;
extern "C" __declspec(dllexport) int AmdPowerXpressRequestHighPerformance = 1;
#endif
bool bios_flush_cards();

static SDL_Window* window = nullptr;
static bool scanlines = false;
static bool presentation_vsync = false;
enum class OutputFilter { Nearest, Linear, Sharp, Adaptive, Cas, Fsr, Crt };
// GPU post-processing (Direct3D 11 / Vulkan via DXVK): name of the shader the SDL renderer runs
// while drawing the game picture, or nullptr when the filter runs on the CPU (or not at all).
static const char* gpu_post_shader = nullptr;
// GPU anti-aliasing (FXAA at the picture's resolution, before the upscaler)
static bool gpu_aa_requested = false, gpu_aa = false;
static SDL_Texture* aa_target = nullptr;
static int aa_w = 0, aa_h = 0;
// Efeitos de imagem na resolução da imagem do jogo, antes do FSR/CAS (Direct3D 11): SMAA em três
// passadas (no lugar do FXAA), brilho das luzes (bloom) e filtro de cor por LUT 32×32×32.
static bool aa_smaa_requested = false, aa_smaa = false;
static int bloom_requested = 0, bloom_level = 0;  // 0 desligado, 1 leve, 2 médio
static std::string lut_requested;                  // "tv", "modern" ou "golden"
static bool lut_on = false;
struct FxTarget { SDL_Texture* tex = nullptr; int w = 0, h = 0; };
static FxTarget fx_edges, fx_weights, fx_bloom_a, fx_bloom_b, fx_grade;
#ifdef _WIN32
extern "C" void GT_SDL_SetPostInput(SDL_Texture* texture);
extern "C" void GT_SDL_SetColorLut(const unsigned char* rgba);
#endif
static OutputFilter output_filter = OutputFilter::Linear;
static bool fmv_linear_filter = true;
static bool fmv_original_aspect = true;
static bool crop_overscan = false;
static const char* preferred_renderer = nullptr;
// who draws the game: 0 the processor, 1 automatic (graphics card when there is a real one), 2 graphics card
static int renderer_request = 0;
static std::string gpu_start_failure;
static bool started_with_gpu = false;
static bool integer_scale = false;
static bool external_capture = false;
static bool start_fullscreen = false;  // --fullscreen: own borderless fullscreen window (driver frame generation, HDR)
// In its own fullscreen window the runtime draws what the launcher draws around the embedded game:
// the side bezel (a BMP the launcher renders at the monitor size) and the FPS counter.
static std::string bezel_path;
static SDL_Texture* bezel_texture = nullptr;
static int fps_corner = -1;  // -1 off, 0 top left, 1 top right, 2 bottom center
static double g_display_fps = 0;
// Ajuste automático do 8x, lembrado entre sessões (data/perf-8x.txt) para não travar de novo:
// 0 = nada, 1 = SMAA e brilho desligados no 8x, 2 = 8x trocado por 4x.
static int perf_step = 0;
static std::string perf_machine() {
    char key[64];
    snprintf(key, sizeof key, "cpu%d-ram%d", SDL_GetCPUCount(), SDL_GetSystemRAM() / 1024);
    return key;
}
static int perf_load() {
    FILE* f = fopen("perf-8x.txt", "r");
    if (!f) return 0;
    char machine[64] = "";
    int step = 0;
    if (fscanf(f, "%63s %d", machine, &step) != 2 || perf_machine() != machine) step = 0;
    fclose(f);
    return step >= 0 && step <= 2 ? step : 0;
}
// Drawing on the graphics card: what the speed check settled on for a card (scale, effects off),
// so the next sessions on that card start there. The launcher deletes it when the scale changes.
struct GpuPerf { std::string adapter; int scale = 0; bool light = false; };
static GpuPerf gpu_perf_load() {
    GpuPerf p;
    if (FILE* f = fopen("perf-gpu.txt", "r")) {
        char line[256];
        while (fgets(line, sizeof line, f)) {
            std::string text(line);
            while (!text.empty() && (text.back() == '\n' || text.back() == '\r')) text.pop_back();
            if (!text.compare(0, 8, "adapter=")) p.adapter = text.substr(8);
            else if (!text.compare(0, 6, "scale=")) p.scale = atoi(text.c_str() + 6);
            else if (!text.compare(0, 6, "light=")) p.light = atoi(text.c_str() + 6) != 0;
        }
        fclose(f);
    }
    return p;
}
static void gpu_perf_save(const GpuPerf& p) {
    if (FILE* f = fopen("perf-gpu.txt", "w")) {
        fprintf(f, "adapter=%s\nscale=%d\nlight=%d\n", p.adapter.c_str(), p.scale, p.light ? 1 : 0);
        fclose(f);
    }
}
static void perf_save(int step) {
    if (FILE* f = fopen("perf-8x.txt", "w")) {
        fprintf(f, "%s %d\n", perf_machine().c_str(), step);
        fclose(f);
    }
}
// FPS badge glyphs rendered by the launcher with its own font (Consolas), so the counter looks the same
// in the game's own fullscreen window as over the embedded game: "0123456789.,FPS " in equal cells.
static std::string fps_font_path;
static SDL_Texture* fps_font = nullptr;
static int fps_cell_w = 0, fps_cell_h = 0;
static bool fps_comma = false;
static bool post_hint_cleared = false;  // the GPU filter hint was cleared for overlays this frame
static bool launcher_host_set();
static void draw_fps_overlay(const SDL_Rect& game);
static const char* texture_filter_name = "bilinear";
static bool smooth_hud = false, texture_lod_on = false;
static const char* color_grade_name = "original";
static bool downsample_output = false;
static int cas_strength = 25;
static bool overlay_turbo = false;
static int audio_volume = 100;
#ifdef _WIN32
static HWND launcher_host = nullptr;
#ifdef GT_ACHIEVEMENTS
void ra_notify(unsigned id) {
    if (launcher_host) PostMessageW(GetAncestor(launcher_host,GA_ROOT), WM_APP + 29, id, 0);
}
#endif
static bool attach_to_launcher() {
    SDL_SysWMinfo info{};
    SDL_VERSION(&info.version);
    if (!SDL_GetWindowWMInfo(window, &info)) return false;
    HWND child = info.info.win.window;
    LONG_PTR style = GetWindowLongPtrW(child, GWL_STYLE);
    SetWindowLongPtrW(child, GWL_STYLE,
                     (style & ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX)) |
                     WS_CHILD | WS_CLIPSIBLINGS);
    SetLastError(ERROR_SUCCESS);
    if (!SetParent(child, launcher_host) && GetLastError() != ERROR_SUCCESS) return false;
    RECT size{};
    GetClientRect(launcher_host, &size);
    return SetWindowPos(child, HWND_TOP, 0, 0, size.right, size.bottom,
                        SWP_FRAMECHANGED | SWP_NOACTIVATE) != FALSE;
}
#endif
static SDL_Renderer* renderer = nullptr;
static SDL_Texture* texture = nullptr;
static int tex_w = 0, tex_h = 0;
static SDL_AudioDeviceID audio_dev = 0;
// every connected controller is read and their inputs combined: devices SDL has a mapping
// for use the standard layout, others (e.g. vJoy, DirectInput pads without a mapping) a
// generic one
static std::vector<SDL_GameController*> gamepads;
static std::vector<SDL_Joystick*> joysticks;
static SDL_JoystickID player_devices[2] = {-1, -1};
static bool second_player = true;

static int player_port(SDL_JoystickID id) {
    if (id < 0) return -1;
    for (int port = 0; port < 2; ++port)
        if (player_devices[port] == id) return port;
    return -1;
}

static void assign_device(SDL_JoystickID id) {
    if (id < 0) return;
    for (int port = 0; port < (second_player ? 2 : 1); ++port) {
        if (player_devices[port] >= 0) continue;
        player_devices[port] = id;
        LOGI("controller assigned to player %d (SDL device %d)", port + 1, (int)id);
        return;
    }
}
static std::vector<uint32_t> frame(1024 * 512);
static uint64_t frame_counter = 0;
static double next_frame_time = 0;
static bool fast_forward = false;
static bool paused = false;
// the launcher's session menu is open: the controller drives the menu instead of the game
static bool launcher_menu = false;
static bool menu_return_blocked = false;
// Select/Back that closed the menu: Select + Start is ignored briefly so the menu does not reopen
static Uint32 menu_back_at = 0;
static uint64_t exit_after_frames = 0;
// Internal resolution chosen by the user (--scale, gt.cfg). 480-line (interlaced) modes,
// such as Simulation Mode's menus, are rendered at half of it: the same output height as a
// 240-line mode at the full scale, for a quarter of the rendering work.
#ifdef __ANDROID__
static constexpr int kMaxUserScale = 2;  // phones: 1x or 2x
#else
static constexpr int kMaxUserScale = 4;
#endif
static int user_scale = 4;
// Picture shape: 0 = 4:3 (original), 1 = 16:9, 2 = fill (the window's or phone screen's own
// aspect). Wider shapes render a wider field of view (runtime/gte.cpp); the HUD stretches.
static int aspect_mode = 0;
static int next_aspect_mode() { return (aspect_mode + 1) % (gt2_boot ? 4 : 3); }
static double forced_aspect = 0;  // --aspect W:H (testing phone shapes on a PC)
static const char* const aspect_names[] = {"4:3", "16:9", "fill", "21:9"};
static double target_aspect(int ww, int wh) {
    if (forced_aspect > 0) return forced_aspect;
    if (aspect_mode == 1) return 16.0 / 9.0;
    if (aspect_mode == 3) return 21.0 / 9.0;
    if (aspect_mode == 2 && ww > 0 && wh > 0) return std::max(4.0 / 3.0, (double)ww / wh);
    return 4.0 / 3.0;
}
static bool hd_menus = false;  // --hd-menu-images (launcher: HD textures)
static bool hd_menus_slow = false;  // full-scale menus were too slow here: half scale for the session
static int effective_scale(const DisplayInfo& d) {
    // on the graphics card the menus cost nothing extra: everything uses the chosen scale
    if (gpu_hw_active()) return user_scale;
    // interlaced menus have twice the lines, so half the scale keeps their cost (the 3D cars in the
    // garage and the showrooms) the same as a race
    if (d.h <= VBLANK_START_LINE + 16) return user_scale;
    int scale = std::max(1, user_scale / 2);
    // with HD textures, menus get the full scale (up to 4x): the redrawn font and the menu images
    // keep their detail, and on a 1080p screen the larger picture is reduced like supersampling.
    // If that is too slow here, the frame-rate check in frontend_vblank turns it off.
    while (hd_menus && !hd_menus_slow && scale < user_scale && scale < 4) scale *= 2;
    return scale;
}
static int state_slot = 1;      // save state slot (F2/F3)
static uint64_t save_at_frame = 0;  // --save-state-at N slot / --load-state slot (tests)
static int save_at_slot = 0, load_at_start = 0;
static uint64_t load_at_frame = 0;
static int load_at_slot = 0;
static int display_index = -1;  // monitor to open the window on (--display / display= in gt.cfg)

// --keys "frame:button[+button]:duration,..." scripted input for automated tests
struct KeyEvent { uint64_t frame, until; uint16_t mask; };
static std::vector<KeyEvent> key_script;
static uint16_t button_bit(const std::string& n) {
    static const char* names[16] = {"select", "l3", "r3", "start", "up", "right", "down", "left",
                                    "l2", "r2", "l1", "r1", "triangle", "circle", "cross", "square"};
    for (int i = 0; i < 16; i++) if (n == names[i]) return (uint16_t)(1u << i);
    return 0;
}
static void parse_keys(const std::string& spec) {
    size_t pos = 0;
    while (pos < spec.size()) {
        size_t end = spec.find(',', pos);
        std::string item = spec.substr(pos, end == std::string::npos ? std::string::npos : end - pos);
        pos = end == std::string::npos ? spec.size() : end + 1;
        size_t a = item.find(':'), b = item.rfind(':');
        if (a == std::string::npos) continue;
        KeyEvent e{};
        e.frame = strtoull(item.c_str(), nullptr, 10);
        std::string btns = item.substr(a + 1, (b > a ? b : item.size()) - a - 1);
        uint64_t dur = b > a ? strtoull(item.c_str() + b + 1, nullptr, 10) : 6;
        e.until = e.frame + (dur ? dur : 6);
        size_t p2 = 0;
        while (p2 <= btns.size()) {
            size_t q = btns.find('+', p2);
            e.mask |= button_bit(btns.substr(p2, q == std::string::npos ? std::string::npos : q - p2));
            if (q == std::string::npos) break;
            p2 = q + 1;
        }
        key_script.push_back(e);
    }
}
static uint64_t shot_frame = 0;
static uint64_t shot_every = 0;
static std::string shot_dir;
static std::string shot_path;

static int frame_w = 0, frame_h = 0;

static void save_screenshot(const std::string& path) {
    SDL_Surface* s = SDL_CreateRGBSurfaceWithFormatFrom(frame.data(), frame_w, frame_h, 32, frame_w * 4, SDL_PIXELFORMAT_ARGB8888);
    if (s) {
        // absolute path: on Android, SDL opens relative paths as (read-only) APK assets
        std::error_code ec;
        std::string abs = std::filesystem::absolute(path, ec).string();
        if (SDL_SaveBMP(s, (ec ? path : abs).c_str()) != 0) LOGW("screenshot %s: %s", path.c_str(), SDL_GetError());
        SDL_FreeSurface(s);
    }
}

static void display_size(int& w, int& h);
static void convert_display(uint32_t* dst, int pitch, int w, int h);

void frontend_save_state_preview(const std::string& path) {
    int width_px, height_px;
    display_size(width_px, height_px);
    if (width_px < 1 || height_px < 1) return;
    std::vector<uint32_t> snapshot((size_t)width_px * height_px);
    convert_display(snapshot.data(), width_px, width_px, height_px);
    SDL_Surface* image = SDL_CreateRGBSurfaceWithFormatFrom(snapshot.data(), width_px, height_px, 32, width_px * 4,
                                                           SDL_PIXELFORMAT_ARGB8888);
    if (!image) return;
    int width = std::min(width_px, 240);
    int height = std::max(1, width * height_px / width_px);
    SDL_Surface* thumb = SDL_CreateRGBSurfaceWithFormat(0, width, height, 32, SDL_PIXELFORMAT_ARGB8888);
    if (thumb) {
        if (SDL_BlitScaled(image, nullptr, thumb, nullptr) == 0)
            SDL_SaveBMP(thumb, (path + ".bmp").c_str());
        SDL_FreeSurface(thumb);
    }
    SDL_FreeSurface(image);
}

static double now_seconds() {
    using namespace std::chrono;
    return duration<double>(steady_clock::now().time_since_epoch()).count();
}

// size of the displayed picture (internal resolution; 24-bit video mode stays native)
static void display_size(int& w, int& h) {
    DisplayInfo d = gpu_display();
    int sc = d.rgb24 ? 1 : gpu_scale();
    w = d.w * sc;
    h = d.h * sc;
}

// displayed area -> ARGB rows at dst (pitch in pixels)
static void convert_display(uint32_t* dst, int pitch, int w, int h) {
    DisplayInfo d = gpu_display();
    if (!d.enabled) {
        for (int y = 0; y < h; y++) memset(dst + (size_t)y * pitch, 0, (size_t)w * 4);
        return;
    }
    if (!d.rgb24) {
        gpu_convert_display(dst, pitch, d.x, d.y, d.w, d.h);
        return;
    }
    gpu_sync();
    for (int y = 0; y < h; y++) {
        int vy = (d.y + y) & 511;
        auto byte = [&](int bx) {
            uint16_t p = gpu_vram_native((bx >> 1) & 1023, vy);
            return (uint8_t)(bx & 1 ? p >> 8 : p);
        };
        for (int x = 0; x < w; x++) {
            int bx = (d.x * 2 + x * 3) % 2048;
            uint8_t r = byte(bx), g = byte((bx + 1) % 2048), b = byte((bx + 2) % 2048);
            dst[(size_t)y * pitch + x] = 0xFF000000u | (r << 16) | (g << 8) | b;
        }
    }
}

// persistent user settings (gt.cfg next to the game)
static void load_settings() {
    FILE* f = fopen("gt.cfg", "r");
    if (!f) return;
    char line[256];
    while (fgets(line, sizeof line, f)) {
        int v;
        if (sscanf(line, "widescreen=%d", &v) == 1) aspect_mode = v ? 1 : 0;  // older gt.cfg
        if (sscanf(line, "aspect=%d", &v) == 1 && v >= 0 && v <= 3) aspect_mode = v;
        if (sscanf(line, "scale=%d", &v) == 1) user_scale = v;
        if (sscanf(line, "pgxp=%d", &v) == 1) g_pgxp = v != 0;
        if (sscanf(line, "dither=%d", &v) == 1) gpu_set_dither(v != 0);
        if (sscanf(line, "display=%d", &v) == 1) display_index = v;
    }
    fclose(f);
}

static void save_settings() {
    FILE* f = fopen("gt.cfg", "w");
    if (!f) return;
    fprintf(f, "aspect=%d\n", aspect_mode);
    fprintf(f, "scale=%d\n", user_scale);
    fprintf(f, "pgxp=%d\n", g_pgxp ? 1 : 0);
    fprintf(f, "dither=%d\n", gpu_dither() ? 1 : 0);
    if (display_index >= 0) fprintf(f, "display=%d\n", display_index);
    fclose(f);
}

static void update_pad() {
    const uint8_t* k = SDL_GetKeyboardState(nullptr);
    uint16_t buttons[2] = {0xFFFF, 0xFFFF};
    int port = 0;
    auto press = [&](int bit) { buttons[port] &= ~(1u << bit); };
    if (menu_return_blocked && !launcher_menu) {
        bool held = false;
        for (auto* pad : gamepads)
            held |= SDL_GameControllerGetButton(pad, SDL_CONTROLLER_BUTTON_BACK) ||
                    SDL_GameControllerGetButton(pad, SDL_CONTROLLER_BUTTON_START) ||
                    SDL_GameControllerGetButton(pad, SDL_CONTROLLER_BUTTON_A) ||
                    SDL_GameControllerGetButton(pad, SDL_CONTROLLER_BUTTON_B);
        for (auto* pad : joysticks) {
            const int count = SDL_JoystickNumButtons(pad);
            held |= (count > 0 && SDL_JoystickGetButton(pad, 0)) ||
                    (count > 1 && SDL_JoystickGetButton(pad, 1)) ||
                    (count > 8 && SDL_JoystickGetButton(pad, 8)) ||
                    (count > 9 && SDL_JoystickGetButton(pad, 9));
        }
        menu_return_blocked = held;
    }
    // keyboard
    if (k[SDL_SCANCODE_SPACE]) press(0);
    if (k[SDL_SCANCODE_RETURN]) press(3);
    if (k[SDL_SCANCODE_UP]) press(4);
    if (k[SDL_SCANCODE_RIGHT]) press(5);
    if (k[SDL_SCANCODE_DOWN]) press(6);
    if (k[SDL_SCANCODE_LEFT]) press(7);
    if (k[SDL_SCANCODE_LCTRL]) press(8);
    if (k[SDL_SCANCODE_RCTRL]) press(9);
    if (k[SDL_SCANCODE_LSHIFT]) press(10);
    if (k[SDL_SCANCODE_RSHIFT]) press(11);
    if (k[SDL_SCANCODE_Z]) press(12);
    if (k[SDL_SCANCODE_V]) press(13);
    if (k[SDL_SCANCODE_C]) press(14);
    if (k[SDL_SCANCODE_X]) press(15);
    if (k[SDL_SCANCODE_LEFTBRACKET]) press(1);
    if (k[SDL_SCANCODE_RIGHTBRACKET]) press(2);
    for (SDL_GameController* gamepad : gamepads) {
        if (launcher_menu || menu_return_blocked) break;
        port = player_port(SDL_JoystickInstanceID(SDL_GameControllerGetJoystick(gamepad)));
        if (port < 0) continue;
        auto btn = [&](SDL_GameControllerButton sb, int bit) { if (SDL_GameControllerGetButton(gamepad, sb)) press(bit); };
        btn(SDL_CONTROLLER_BUTTON_BACK, 0);
        btn(SDL_CONTROLLER_BUTTON_START, 3);
        btn(SDL_CONTROLLER_BUTTON_DPAD_UP, 4);
        btn(SDL_CONTROLLER_BUTTON_DPAD_RIGHT, 5);
        btn(SDL_CONTROLLER_BUTTON_DPAD_DOWN, 6);
        btn(SDL_CONTROLLER_BUTTON_DPAD_LEFT, 7);
        btn(SDL_CONTROLLER_BUTTON_LEFTSHOULDER, 10);
        btn(SDL_CONTROLLER_BUTTON_RIGHTSHOULDER, 11);
        btn(SDL_CONTROLLER_BUTTON_Y, 12);
        btn(SDL_CONTROLLER_BUTTON_B, 13);
        btn(SDL_CONTROLLER_BUTTON_A, 14);
        btn(SDL_CONTROLLER_BUTTON_X, 15);
        if (SDL_GameControllerGetAxis(gamepad, SDL_CONTROLLER_AXIS_TRIGGERLEFT) > 12000) press(8);
        if (SDL_GameControllerGetAxis(gamepad, SDL_CONTROLLER_AXIS_TRIGGERRIGHT) > 12000) press(9);
        int lx = SDL_GameControllerGetAxis(gamepad, SDL_CONTROLLER_AXIS_LEFTX);
        int ly = SDL_GameControllerGetAxis(gamepad, SDL_CONTROLLER_AXIS_LEFTY);
        if (lx < -12000) press(7);
        if (lx > 12000) press(5);
        if (ly < -12000) press(4);
        if (ly > 12000) press(6);
    }
    for (SDL_Joystick* joystick : joysticks) {
        if (launcher_menu || menu_return_blocked) break;
        port = player_port(SDL_JoystickInstanceID(joystick));
        if (port < 0) continue;
        // generic layout: 0 X/Cross, 1 Circle, 2 Square, 3 Triangle, 4 L1, 5 R1, 6 L2, 7 R2, 8 Select, 9 Start
        static const int map[10] = {14, 13, 15, 12, 10, 11, 8, 9, 0, 3};
        int nb = std::min(SDL_JoystickNumButtons(joystick), 10);
        for (int i = 0; i < nb; i++) if (SDL_JoystickGetButton(joystick, i)) press(map[i]);
        if (SDL_JoystickNumHats(joystick) > 0) {
            Uint8 h = SDL_JoystickGetHat(joystick, 0);
            if (h & SDL_HAT_UP) press(4);
            if (h & SDL_HAT_RIGHT) press(5);
            if (h & SDL_HAT_DOWN) press(6);
            if (h & SDL_HAT_LEFT) press(7);
        }
        if (SDL_JoystickNumAxes(joystick) >= 2) {
            int x = SDL_JoystickGetAxis(joystick, 0), y = SDL_JoystickGetAxis(joystick, 1);
            if (x < -12000) press(7);
            if (x > 12000) press(5);
            if (y < -12000) press(4);
            if (y > 12000) press(6);
        }
    }
    for (const KeyEvent& e : key_script)
        if (frame_counter >= e.frame && frame_counter < e.until) buttons[0] &= ~e.mask;
    for (int i = 0; i < 2; ++i) {
        if (buttons[i] != g_pads[i].buttons)
            LOGD("pad %d: %04x", i + 1, (uint16_t)~buttons[i]);
        g_pads[i].buttons = buttons[i];
        g_pads[i].connected = i == 0 || player_devices[i] >= 0;
    }
}

static bool device_open(SDL_JoystickID id) {
    for (SDL_GameController* g : gamepads)
        if (SDL_JoystickInstanceID(SDL_GameControllerGetJoystick(g)) == id) return true;
    for (SDL_Joystick* j : joysticks)
        if (SDL_JoystickInstanceID(j) == id) return true;
    return false;
}

static void open_device(int index) {
    if (device_open(SDL_JoystickGetDeviceInstanceID(index))) return;
    char guid[64];
    SDL_JoystickGetGUIDString(SDL_JoystickGetDeviceGUID(index), guid, sizeof guid);
    if (SDL_IsGameController(index)) {
        if (SDL_GameController* g = SDL_GameControllerOpen(index)) {
            gamepads.push_back(g);
            assign_device(SDL_JoystickInstanceID(SDL_GameControllerGetJoystick(g)));
            LOGI("controller connected: '%s' (standard layout, guid %s)", SDL_GameControllerName(g), guid);
        }
        return;
    }
    if (SDL_Joystick* j = SDL_JoystickOpen(index)) {
        joysticks.push_back(j);
        assign_device(SDL_JoystickInstanceID(j));
        LOGI("joystick connected: '%s' (generic layout: %d buttons, %d axes, %d hats, guid %s)", SDL_JoystickName(j),
             SDL_JoystickNumButtons(j), SDL_JoystickNumAxes(j), SDL_JoystickNumHats(j), guid);
    }
}

static void close_device(SDL_JoystickID id) {
    int port = player_port(id);
    if (port >= 0) player_devices[port] = -1;
    for (size_t i = 0; i < gamepads.size(); i++)
        if (SDL_JoystickInstanceID(SDL_GameControllerGetJoystick(gamepads[i])) == id) {
            LOGI("controller disconnected: '%s'", SDL_GameControllerName(gamepads[i]));
            SDL_GameControllerClose(gamepads[i]);
            gamepads.erase(gamepads.begin() + i);
            return;
        }
    for (size_t i = 0; i < joysticks.size(); i++)
        if (SDL_JoystickInstanceID(joysticks[i]) == id) {
            LOGI("joystick disconnected: '%s'", SDL_JoystickName(joysticks[i]));
            SDL_JoystickClose(joysticks[i]);
            joysticks.erase(joysticks.begin() + i);
            return;
        }
}

// Fast-forward cannot run faster than the display while presentation waits for VSync, so the
// game would only go silent (fast-forward drops audio). Release VSync while fast-forwarding.
static void update_presentation_vsync() {
    if (!presentation_vsync || !renderer) return;
    SDL_RenderSetVSync(renderer, (fast_forward || overlay_turbo) ? 0 : 1);
}

#ifdef _WIN32
static void SDLCALL launcher_command(void*, void*, unsigned int message, Uint64 command, Sint64 value) {
    if (!launcher_host || message != WM_APP + 42) return;
    switch (command) {
    case 1: paused = !paused; LOGI("launcher: pause %s", paused ? "on" : "off"); break;
    case 2:
        overlay_turbo = !overlay_turbo;
        next_frame_time = 0;
        update_presentation_vsync();
        LOGI("launcher: fast-forward %s (game audio is %s)", overlay_turbo ? "on" : "off", overlay_turbo ? "muted" : "back");
        break;
    case 3: state_request_save(state_slot); paused = false; break;
    case 4: state_request_load(state_slot); paused = false; break;
    case 5: state_slot = state_slot >= 9 ? 1 : state_slot + 1; break;
    case 6: user_scale = user_scale >= kMaxUserScale ? 1 : user_scale * 2; break;
    case 7: aspect_mode = next_aspect_mode(); forced_aspect = 0; break;
    case 8: g_pgxp = !g_pgxp; break;
    case 9: gpu_set_dither(!gpu_dither()); break;
    case 10: scanlines = !scanlines; break;
    case 11:
        output_filter = output_filter == OutputFilter::Nearest ? OutputFilter::Linear
            : output_filter == OutputFilter::Linear ? OutputFilter::Adaptive : OutputFilter::Nearest;
        break;
    case 12: integer_scale = !integer_scale; break;
    case 13:
        audio_volume = (int)std::clamp<Sint64>(value, 0, 100);
        if (audio_dev) SDL_ClearQueuedAudio(audio_dev);
        LOGI("launcher: volume %d%%", audio_volume);
        break;
    case 14: aspect_mode = 0; forced_aspect = 0; break;
    case 15: crop_overscan = !crop_overscan; break;
    case 16: if (g_data_dir == "practice") simulation_credits_enabled = value != 0; break;
    case 17: if (g_data_dir == "practice") arcade_manufacturers_enabled = value != 0; break;
    case 18:
        if (launcher_menu && value == 0) menu_return_blocked = true;
        launcher_menu = value != 0;
        LOGI("launcher: menu %s", launcher_menu ? "open" : "closed");
        break;
    // the launcher's settings over a running game: pause, and the state the game resumes from
    // when it is opened again with the new settings (slot 99, kept out of the launcher's list)
    case 19: state_request_save(99); paused = false; LOGI("launcher: saving the state to resume from"); break;
    case 20: paused = value != 0; LOGI("launcher: pause %s", paused ? "on" : "off"); break;
    default: break;
    }
}
#endif

// FPS font and bezel images; loaded at start and again after the video device is reset
static void load_overlay_textures() {
    if (!fps_font_path.empty()) {
        if (SDL_Surface* image = SDL_LoadBMP(fps_font_path.c_str())) {
            fps_cell_w = image->w / 16;
            fps_cell_h = image->h;
            fps_font = SDL_CreateTextureFromSurface(renderer, image);
            SDL_FreeSurface(image);
        }
        LOGI("fps font %s: %s", fps_font_path.c_str(), fps_font ? "loaded" : SDL_GetError());
    }
    if (!bezel_path.empty()) {
        if (SDL_Surface* image = SDL_LoadBMP(bezel_path.c_str())) {
            bezel_texture = SDL_CreateTextureFromSurface(renderer, image);
            SDL_FreeSurface(image);
            if (bezel_texture) SDL_SetTextureScaleMode(bezel_texture, SDL_ScaleModeLinear);
        }
        LOGI("bezel %s: %s", bezel_path.c_str(), bezel_texture ? "loaded" : SDL_GetError());
    }
}

// After a video driver reset (driver update, GPU timeout recovery) every texture is lost: the
// picture, anti-aliasing and overlay textures are recreated instead of drawing nothing.
// Alvo intermediário dos efeitos, recriado quando o tamanho muda (ou depois de um reset do vídeo).
static SDL_Texture* fx_target(FxTarget& t, int w, int h) {
    if (t.tex && t.w == w && t.h == h) return t.tex;
    if (t.tex) SDL_DestroyTexture(t.tex);
    t.tex = SDL_CreateTexture(renderer, SDL_PIXELFORMAT_ARGB8888, SDL_TEXTUREACCESS_TARGET, w, h);
    t.w = w;
    t.h = h;
    if (t.tex) {
        SDL_SetTextureBlendMode(t.tex, SDL_BLENDMODE_NONE);  // os passes gravam o alfa (pesos do SMAA)
        SDL_SetTextureScaleMode(t.tex, SDL_ScaleModeLinear);
    }
    return t.tex;
}

// Uma passada: desenha "src" inteiro em "dst" com o shader indicado; "input" é a textura extra
// que o shader lê (pesos do SMAA ou o brilho das luzes).
static bool fx_pass(SDL_Texture* src, SDL_Texture* dst, const char* shader, SDL_Texture* input = nullptr) {
    if (!src || !dst || SDL_SetRenderTarget(renderer, dst) != 0) return false;
    SDL_SetRenderDrawColor(renderer, 0, 0, 0, 0);
    SDL_RenderClear(renderer);
#ifdef _WIN32
    GT_SDL_SetPostInput(input);
#endif
    SDL_SetHint("GT_GPU_POST_ACTIVE", shader);
    SDL_RenderCopy(renderer, src, nullptr, nullptr);
    SDL_RenderFlush(renderer);
    SDL_SetHint("GT_GPU_POST_ACTIVE", "");
#ifdef _WIN32
    GT_SDL_SetPostInput(nullptr);
#endif
    post_hint_cleared = true;
    SDL_SetRenderTarget(renderer, nullptr);
    return true;
}

// Filtros de cor prontos. Cada um recebe a cor (0..1) e devolve a nova.
static void lut_color(const std::string& name, float c[3]) {
    auto luma = [&]() { return 0.2126f * c[0] + 0.7152f * c[1] + 0.0722f * c[2]; };
    auto saturate = [&](float k) {
        const float l = luma();
        for (int i = 0; i < 3; ++i) c[i] = l + (c[i] - l) * k;
    };
    if (name == "tv") {
        // TV de tubo: pretos levemente erguidos, tom quente e um pouco mais de cor
        for (int i = 0; i < 3; ++i) c[i] = 0.025f + 0.975f * std::pow(std::max(c[i], 0.0f), 0.95f);
        c[0] *= 1.03f;
        c[2] *= 0.95f;
        saturate(1.06f);
    } else if (name == "modern") {
        // Moderno: contraste em S, cor mais viva, sombras frias e luzes quentes
        for (int i = 0; i < 3; ++i) {
            const float x = std::clamp(c[i], 0.0f, 1.0f);
            c[i] = x + (x * x * (3.0f - 2.0f * x) - x) * 0.35f;
        }
        saturate(1.12f);
        const float l = luma();
        c[0] += 0.02f * l;
        c[2] += 0.015f * (1.0f - l);
    } else if (name == "golden") {
        // Tarde dourada: luzes alaranjadas, sombras azuladas
        const float l = luma();
        const float warm[3] = {1.08f, 1.0f, 0.84f}, cool[3] = {0.95f, 0.98f, 1.04f};
        for (int i = 0; i < 3; ++i) c[i] *= cool[i] + (warm[i] - cool[i]) * l;
        for (int i = 0; i < 3; ++i) c[i] = 0.5f + (c[i] - 0.5f) * 1.06f;
        saturate(1.05f);
    }
    for (int i = 0; i < 3; ++i) c[i] = std::clamp(c[i], 0.0f, 1.0f);
}

// Monta a LUT 32×32×32 em tira 1024×32 RGBA (azul escolhe o bloco de 32 colunas).
static bool build_color_lut(std::vector<unsigned char>& out) {
    out.assign(1024 * 32 * 4, 255);
    if (lut_requested != "tv" && lut_requested != "modern" && lut_requested != "golden") return false;
    for (int b = 0; b < 32; ++b)
        for (int g = 0; g < 32; ++g)
            for (int r = 0; r < 32; ++r) {
                float c[3] = {r / 31.0f, g / 31.0f, b / 31.0f};
                lut_color(lut_requested, c);
                unsigned char* px = &out[((size_t)g * 1024 + b * 32 + r) * 4];
                for (int i = 0; i < 3; ++i) px[i] = (unsigned char)std::lround(c[i] * 255.0f);
            }
    return true;
}

static void recreate_video_textures() {
    for (FxTarget* t : {&fx_edges, &fx_weights, &fx_bloom_a, &fx_bloom_b, &fx_grade}) {
        if (t->tex) SDL_DestroyTexture(t->tex);
        *t = FxTarget();
    }
    for (SDL_Texture** t : {&texture, &aa_target, &fps_font, &bezel_texture}) {
        if (*t) SDL_DestroyTexture(*t);
        *t = nullptr;
    }
    tex_w = tex_h = aa_w = aa_h = 0;
    load_overlay_textures();
}

static void recover_video_device(bool force_processor = false) {
    const bool was_gpu = gpu_hw_active();
    gpu_hw_device_reset(renderer, force_processor);
#if defined(__i386__) || defined(__arm__)
    if (was_gpu && !gpu_hw_active()) user_scale = std::min(user_scale, 2);
#endif
    recreate_video_textures();
}

// The mouse pointer hides while a controller is played and comes back when the mouse moves
// (in the game's own fullscreen it stays hidden).
static void pointer_follow_input(const SDL_Event& e) {
    static bool hidden = false;
    static int moved = 0;
    const bool pad = e.type == SDL_CONTROLLERBUTTONDOWN || e.type == SDL_JOYBUTTONDOWN || e.type == SDL_JOYHATMOTION
        || (e.type == SDL_CONTROLLERAXISMOTION && std::abs(e.caxis.value) > 12000);
    if (pad && !hidden) {
        SDL_ShowCursor(SDL_DISABLE);
        hidden = true;
        moved = 0;
    } else if (e.type == SDL_MOUSEMOTION && hidden && !start_fullscreen) {
        moved += std::abs(e.motion.xrel) + std::abs(e.motion.yrel);
        if (moved > 24) {
            SDL_ShowCursor(SDL_ENABLE);
            hidden = false;
        }
    }
}

void frontend_poll_input() {
    SDL_Event e;
    while (SDL_PollEvent(&e)) {
        pointer_follow_input(e);
        switch (e.type) {
        case SDL_QUIT: g_quit = true; break;
        case SDL_RENDER_DEVICE_RESET:
            LOGW("video device reset: recreating the textures");
            recover_video_device();
            break;
        case SDL_AUDIODEVICEADDED:
        case SDL_AUDIODEVICEREMOVED:
            if (!e.adevice.iscapture)
                LOGI("audio device %s (index/id %u)", e.type == SDL_AUDIODEVICEADDED ? "added" : "removed", e.adevice.which);
            break;
        case SDL_WINDOWEVENT:
            if (e.window.event == SDL_WINDOWEVENT_FOCUS_LOST) LOGI("window lost focus");
            else if (e.window.event == SDL_WINDOWEVENT_FOCUS_GAINED) LOGI("window gained focus");
            break;
        case SDL_JOYDEVICEADDED: open_device(e.jdevice.which); break;
        case SDL_JOYDEVICEREMOVED: close_device(e.jdevice.which); break;
#ifdef _WIN32
        // Controllers without a standard mapping (generic layout: 0 Cross, 1 Circle, 8 Select, 9 Start,
        // hat or first axes for directions) open and drive the launcher's menu the same way.
        case SDL_JOYBUTTONDOWN:
        case SDL_JOYHATMOTION:
        case SDL_JOYAXISMOTION: {
            if (!launcher_host) break;
            SDL_Joystick* generic = nullptr;
            const SDL_JoystickID id = e.type == SDL_JOYBUTTONDOWN ? e.jbutton.which
                : e.type == SDL_JOYHATMOTION ? e.jhat.which : e.jaxis.which;
            for (SDL_Joystick* j : joysticks)
                if (SDL_JoystickInstanceID(j) == id) generic = j;
            if (!generic) break;  // standard controllers arrive as SDL_CONTROLLER* events
            const HWND root = GetAncestor(launcher_host, GA_ROOT);
            if (e.type == SDL_JOYBUTTONDOWN) {
                const int b = e.jbutton.button;
                if (!launcher_menu && !menu_return_blocked) {
                    if ((b == 8 || b == 9) && SDL_JoystickGetButton(generic, 8) && SDL_JoystickGetButton(generic, 9) &&
                        SDL_GetTicks() - menu_back_at > 600) {
                        menu_return_blocked = true;
                        PostMessageW(root, WM_APP + 25, 0, 0);
                    }
                } else if (!launcher_menu) break;
                else if (b == 0) PostMessageW(root, WM_APP + 26, 3, 0);
                else if (b == 1 || b == 8 || b == 9) {  // 2nd button, Select, Start
                    PostMessageW(root, WM_APP + 26, 4, 0);
                    menu_back_at = SDL_GetTicks();
                }
            } else if (launcher_menu && e.type == SDL_JOYHATMOTION && e.jhat.hat == 0) {
                if (e.jhat.value & SDL_HAT_UP) PostMessageW(root, WM_APP + 26, 1, 0);
                else if (e.jhat.value & SDL_HAT_DOWN) PostMessageW(root, WM_APP + 26, 2, 0);
            } else if (launcher_menu && e.type == SDL_JOYAXISMOTION && e.jaxis.axis == 1) {
                static int stick = 0;
                const int dir = e.jaxis.value < -20000 ? -1 : e.jaxis.value > 20000 ? 1
                    : std::abs((int)e.jaxis.value) < 8000 ? 0 : stick;
                if (dir != stick && dir != 0) PostMessageW(root, WM_APP + 26, dir < 0 ? 1 : 2, 0);
                stick = dir;
            }
            break;
        }
        case SDL_CONTROLLERAXISMOTION:
            // left stick up/down also moves through the launcher's menu
            if (launcher_host && launcher_menu && e.caxis.axis == SDL_CONTROLLER_AXIS_LEFTY) {
                static int stick = 0;
                const int dir = e.caxis.value < -20000 ? -1 : e.caxis.value > 20000 ? 1
                    : std::abs((int)e.caxis.value) < 8000 ? 0 : stick;
                if (dir != stick && dir != 0)
                    PostMessageW(GetAncestor(launcher_host, GA_ROOT), WM_APP + 26, dir < 0 ? 1 : 2, 0);
                stick = dir;
            }
            break;
#endif
        case SDL_CONTROLLERBUTTONDOWN:
#ifdef _WIN32
            if (launcher_host && launcher_menu) {
                // menu navigation: 1 up, 2 down, 3 confirm (A / cross), 4 back (B / circle, Back / Share, Start)
                int code = 0;
                switch (e.cbutton.button) {
                case SDL_CONTROLLER_BUTTON_DPAD_UP: code = 1; break;
                case SDL_CONTROLLER_BUTTON_DPAD_DOWN: code = 2; break;
                case SDL_CONTROLLER_BUTTON_A: code = 3; break;
                case SDL_CONTROLLER_BUTTON_B:
                case SDL_CONTROLLER_BUTTON_BACK:
                case SDL_CONTROLLER_BUTTON_START: code = 4; break;
                default: break;
                }
                if (code == 4) menu_back_at = SDL_GetTicks();
                if (code) PostMessageW(GetAncestor(launcher_host, GA_ROOT), WM_APP + 26, code, 0);
                break;
            }
#endif
            if (menu_return_blocked) break;
            // L3 cycles the presentation modes.
            if (e.cbutton.button == SDL_CONTROLLER_BUTTON_LEFTSTICK) {
                forced_aspect = 0;
                aspect_mode = next_aspect_mode();
                save_settings();
            } else if ((start_fullscreen || external_capture || launcher_host_set()) &&
                       (e.cbutton.button == SDL_CONTROLLER_BUTTON_BACK || e.cbutton.button == SDL_CONTROLLER_BUTTON_START)) {
                // Select + Start together: inside the launcher they act like Esc (leave fullscreen or open
                // the session menu); in a standalone fullscreen game they return to the launcher
                SDL_GameController* pad = SDL_GameControllerFromInstanceID(e.cbutton.which);
                if (pad && SDL_GameControllerGetButton(pad, SDL_CONTROLLER_BUTTON_BACK) &&
                    SDL_GameControllerGetButton(pad, SDL_CONTROLLER_BUTTON_START) && SDL_GetTicks() - menu_back_at > 600) {
#ifdef _WIN32
                    if (launcher_host) {  // open the launcher's session menu
                        menu_return_blocked = true;
                        PostMessageW(GetAncestor(launcher_host, GA_ROOT), WM_APP + 25, 0, 0);
                        break;
                    }
#endif
                    LOGI("Select+Start: returning to the launcher");
                    g_quit = true;
                }
            }
            break;
        case SDL_KEYDOWN:
            if ((start_fullscreen || external_capture) && !launcher_host_set() && !e.key.repeat && e.key.keysym.scancode == SDL_SCANCODE_ESCAPE) {
                LOGI("Esc: returning to the launcher");
                g_quit = true;
                break;
            }
#ifdef _WIN32
            if (launcher_host && !e.key.repeat && e.key.keysym.scancode == SDL_SCANCODE_ESCAPE) {
                PostMessageW(GetAncestor(launcher_host, GA_ROOT), WM_APP + 23, 0, 0);
                break;
            }
#endif
            LOGD("key down: scancode %d (%s)", e.key.keysym.scancode, SDL_GetScancodeName(e.key.keysym.scancode));
            if (e.key.keysym.scancode == SDL_SCANCODE_F11 ||
                (e.key.keysym.scancode == SDL_SCANCODE_RETURN && (e.key.keysym.mod & KMOD_ALT))) {
#ifdef _WIN32
                if (launcher_host) {
                    if (!e.key.repeat) PostMessageW(GetAncestor(launcher_host, GA_ROOT), WM_APP + 22, 0, 0);
                    break;
                }
#endif
                bool fs = SDL_GetWindowFlags(window) & SDL_WINDOW_FULLSCREEN_DESKTOP;
                SDL_SetWindowFullscreen(window, fs ? 0 : SDL_WINDOW_FULLSCREEN_DESKTOP);
            }
            if (e.key.keysym.scancode == SDL_SCANCODE_F9) {
                forced_aspect = 0;
                aspect_mode = next_aspect_mode();
                save_settings();
            }
            if (e.key.keysym.scancode == SDL_SCANCODE_F5) state_request_save(state_slot);
            if (e.key.keysym.scancode == SDL_SCANCODE_F6) state_request_load(state_slot);
            if (e.key.keysym.scancode == SDL_SCANCODE_F2) state_slot = state_slot > 1 ? state_slot - 1 : 9;
            if (e.key.keysym.scancode == SDL_SCANCODE_F3) state_slot = state_slot < 9 ? state_slot + 1 : 1;
            if (e.key.keysym.scancode == SDL_SCANCODE_TAB && !fast_forward) { fast_forward = true; update_presentation_vsync(); }
            if (e.key.keysym.scancode == SDL_SCANCODE_PAUSE) paused = !paused;
            break;
        case SDL_KEYUP:
            if (e.key.keysym.scancode == SDL_SCANCODE_TAB && fast_forward) { fast_forward = false; update_presentation_vsync(); }
            break;
        default: break;
        }
    }
    update_pad();
}

extern uint64_t g_gpu_stalls, g_gpu_stall_why[4], g_gpu_copies;
extern double g_gpu_wait_s, g_gpu_full_s;
static bool profile = getenv("GT_PROFILE") != nullptr;  // or --profile
static double g_prof_max_frame = 0;          // longest frame (profiling)
static constexpr uint32_t kNoAudioQueueSample = 1u << 30;
static uint32_t g_prof_min_queue = kNoAudioQueueSample; // lowest queued audio, bytes (profiling)
static int g_prof_underruns = 0;              // audio cushion refills (profiling)

// Runs fn(y0, y1) over horizontal bands of the image on up to 8 threads. The output filters
// run inside the vblank, so a single-threaded pass over a 4x frame can exceed the frame time.
template <typename Fn>
static void run_row_bands(int height, Fn fn) {
    static const int workers = (int)std::clamp(std::thread::hardware_concurrency(), 1u, 8u);
    const int parts = std::max(1, std::min(workers, height / 64));
    if (parts == 1) {
        fn(0, height);
        return;
    }
    std::vector<std::thread> pool;
    pool.reserve(parts - 1);
    for (int i = 1; i < parts; ++i)
        pool.emplace_back(fn, height * i / parts, height * (i + 1) / parts);
    fn(0, height / parts);
    for (auto& t : pool) t.join();
}

static void sharpen_output(uint32_t* output, const uint32_t* input, int width, int height) {
    run_row_bands(height, [=](int y0, int y1) {
        const auto luma = [](uint32_t pixel) {
            return (int)(((pixel >> 16) & 255) + 2 * ((pixel >> 8) & 255) + (pixel & 255));
        };
        for (int y = y0; y < y1; ++y) {
            const int up = std::max(0, y - 1) * width;
            const int down = std::min(height - 1, y + 1) * width;
            const int row = y * width;
            for (int x = 0; x < width; ++x) {
                const uint32_t c = input[row + x];
                const int difference = 4 * luma(c) - luma(input[up + x]) - luma(input[down + x])
                    - luma(input[row + std::max(0, x - 1)]) - luma(input[row + std::min(width - 1, x + 1)]);
                const int gain = std::clamp(difference / 32, -20, 20);
                const auto adjust = [gain](uint32_t channel) { return (uint32_t)std::clamp((int)channel + gain, 0, 255); };
                output[row + x] = 0xff000000u | adjust((c >> 16) & 255) << 16
                    | adjust((c >> 8) & 255) << 8 | adjust(c & 255);
            }
        }
    });
}

// CPU port of the no-scaling, green-weight FidelityFX CAS kernel (AMD, MIT).
// See LICENSE-FidelityFX-CAS.txt for the original notice.
// The adaptive weight depends only on the 8-bit min/max green of the cross neighbourhood, so it
// is precomputed into a 256x256 table, and the rows are split across worker threads: running
// the kernel per pixel on one thread inside the vblank took longer than a frame at 4x and the
// game stalled ("VSync: timeout").
static void cas_rows(uint32_t* output, const uint32_t* input, int width, int height, int y0, int y1,
                     const float* weights) {
    const auto green = [](uint32_t p) { return int((p >> 8) & 255); };
    for (int y = y0; y < y1; ++y) {
        const auto* row = input + (size_t)y * width;
        const auto* up = input + (size_t)std::max(0, y - 1) * width;
        const auto* down = input + (size_t)std::min(height - 1, y + 1) * width;
        auto* out = output + (size_t)y * width;
        for (int x = 0; x < width; ++x) {
            const uint32_t c = row[x], a = up[x], b = down[x];
            const uint32_t l = row[x > 0 ? x - 1 : 0], r = row[x + 1 < width ? x + 1 : width - 1];
            const int gc = green(c), ga = green(a), gb = green(b), gl = green(l), gr = green(r);
            const int low = std::min({gc, ga, gb, gl, gr});
            const int high = std::max({gc, ga, gb, gl, gr});
            const float weight = weights[(low << 8) | high];
            const float norm = 1.0f / (1.0f + 4.0f * weight);
            const auto channel = [&](int shift) {
                const unsigned sum = ((a >> shift) & 255) + ((b >> shift) & 255)
                    + ((l >> shift) & 255) + ((r >> shift) & 255);
                const int v = int((((c >> shift) & 255) + weight * sum) * norm + .5f);
                return (uint32_t)(v < 0 ? 0 : v > 255 ? 255 : v);
            };
            out[x] = 0xff000000u | channel(16) << 16 | channel(8) << 8 | channel(0);
        }
    }
}

static void cas_sharpen(uint32_t* output, const uint32_t* input, int width, int height) {
    static std::vector<float> weights;
    static int weights_strength = -1;
    if (weights_strength != cas_strength) {
        const float peak = -1.0f / (8.0f - 3.0f * (cas_strength / 100.0f));
        weights.assign(256 * 256, 0.0f);
        for (int low = 0; low < 256; ++low)
            for (int high = low; high < 256; ++high)
                weights[(low << 8) | high] = high ? peak * std::sqrt(float(std::min(low, 255 - high)) / high) : 0.0f;
        weights_strength = cas_strength;
    }
    static const int workers = (int)std::clamp(std::thread::hardware_concurrency(), 1u, 8u);
    const int parts = std::max(1, std::min(workers, height / 64));
    if (parts == 1) {
        cas_rows(output, input, width, height, 0, height, weights.data());
        return;
    }
    std::vector<std::thread> pool;
    pool.reserve(parts - 1);
    for (int i = 1; i < parts; ++i)
        pool.emplace_back(cas_rows, output, input, width, height, height * i / parts, height * (i + 1) / parts,
                          weights.data());
    cas_rows(output, input, width, height, 0, height / parts, weights.data());
    for (auto& t : pool) t.join();
}

static void reduce_frame(std::vector<uint32_t>& reduced, const uint32_t* input, int pitch,
                         SDL_Rect src, int w, int h) {
    reduced.resize((size_t)w * h);
    uint32_t* const out = reduced.data();
    // box-averages a 4x frame (millions of pixels) inside the vblank: split across threads
    run_row_bands(h, [=](int y0, int y1) {
        for (int y = y0; y < y1; ++y) {
            const int first_y = src.y + y * src.h / h;
            const int last_y = src.y + (y + 1) * src.h / h;
            for (int x = 0; x < w; ++x) {
                const int first_x = src.x + x * src.w / w;
                const int last_x = src.x + (x + 1) * src.w / w;
                unsigned red = 0, green = 0, blue = 0;
                for (int sy = first_y; sy < last_y; ++sy) {
                    for (int sx = first_x; sx < last_x; ++sx) {
                        uint32_t pixel = input[(size_t)sy * pitch + sx];
                        red += (pixel >> 16) & 255;
                        green += (pixel >> 8) & 255;
                        blue += pixel & 255;
                    }
                }
                const unsigned count = (last_x - first_x) * (last_y - first_y);
                out[(size_t)y * w + x] = 0xff000000u | (red / count) << 16 | (green / count) << 8 | blue / count;
            }
        }
    });
}

static bool launcher_host_set() {
#ifdef _WIN32
    return launcher_host != nullptr;
#else
    return false;
#endif
}

// The same badge the launcher shows over the embedded game: "60.0 FPS", white on the launcher's
// dark surface, 12 px inside a corner of the game picture (scaled from 1080p), in a 3x5 pixel font.
static void draw_fps_overlay(const SDL_Rect& game) {
    if (fps_font) {
        // same badge as the launcher: 91 x 27, 12 px inside the picture's corner, text centered
        char text[16];
        snprintf(text, sizeof text, "%.1f FPS", g_display_fps);
        if (fps_comma) for (char* c = text; *c; c++) if (*c == '.') *c = ',';
        const int n = (int)strlen(text), text_w = n * fps_cell_w;
        const int plate_w = std::max(91, text_w + 6), plate_h = std::max(27, fps_cell_h + 4), margin = 12;
        int x = game.x + margin, y = game.y + margin;
        if (fps_corner == 1) x = game.x + game.w - plate_w - margin;
        else if (fps_corner == 2) { x = game.x + (game.w - plate_w) / 2; y = game.y + game.h - plate_h - margin; }
        SDL_RenderFlush(renderer);
        if (gpu_post_shader) { SDL_SetHint("GT_GPU_POST_ACTIVE", ""); post_hint_cleared = true; }
        SDL_SetRenderDrawColor(renderer, 23, 27, 34, 255);
        SDL_Rect plate{x, y, plate_w, plate_h};
        SDL_RenderFillRect(renderer, &plate);
        static const char order[] = "0123456789.,FPS ";
        const int tx = x + (plate_w - text_w) / 2, ty = y + (plate_h - fps_cell_h) / 2;
        for (int i = 0; i < n; i++) {
            const char* at = strchr(order, text[i]);
            const int index = at ? (int)(at - order) : 15;
            SDL_Rect from{index * fps_cell_w, 0, fps_cell_w, fps_cell_h};
            SDL_Rect to{tx + i * fps_cell_w, ty, fps_cell_w, fps_cell_h};
            SDL_RenderCopy(renderer, fps_font, &from, &to);
        }
        return;
    }
    static const char* glyphs[] = {
        "111101101101111", "010110010010111", "111001111100111", "111001111001111", "101101111001001",
        "111100111001111", "111100111101111", "111001001001001", "111101111101111", "111101111001111",
        "111100110100100", "111101111100100", "111100111001111", "000000000000000", "000000000000010"};  // F P S space .
    char text[16];
    snprintf(text, sizeof text, "%.1f FPS", g_display_fps);
    int ow = 0, oh = 0;
    SDL_GetRendererOutputSize(renderer, &ow, &oh);
    const double k = std::max(0.5, oh / 1080.0);
    const int px = std::max(2, (int)std::lround(3 * k)), gap = px, n = (int)strlen(text);
    const int text_w = n * (3 * px + gap) - gap, text_h = 5 * px;
    const int plate_w = std::max((int)std::lround(91 * k), text_w + 4 * px), plate_h = std::max((int)std::lround(27 * k), text_h + 4 * px);
    const int margin = (int)std::lround(12 * k);
    int x = game.x + margin, y = game.y + margin;
    if (fps_corner == 1) x = game.x + game.w - plate_w - margin;
    else if (fps_corner == 2) { x = game.x + (game.w - plate_w) / 2; y = game.y + game.h - plate_h - margin; }
    SDL_SetRenderDrawColor(renderer, 23, 27, 34, 255);
    SDL_Rect plate{x, y, plate_w, plate_h};
    SDL_RenderFillRect(renderer, &plate);
    SDL_SetRenderDrawColor(renderer, 255, 255, 255, 255);
    const int tx = x + (plate_w - text_w) / 2, ty = y + (plate_h - text_h) / 2;
    for (int i = 0; i < n; i++) {
        const char c = text[i];
        const int g = c >= '0' && c <= '9' ? c - '0' : c == 'F' ? 10 : c == 'P' ? 11 : c == 'S' ? 12 : c == '.' ? 14 : 13;
        for (int j = 0; j < 15; j++)
            if (glyphs[g][j] == '1') {
                SDL_Rect r{tx + i * (3 * px + gap) + (j % 3) * px, ty + (j / 3) * px, px, px};
                SDL_RenderFillRect(renderer, &r);
            }
    }
}

void frontend_vblank() {
    frame_counter++;
#ifdef GT_ACHIEVEMENTS
    ra_frame();
#endif
    // follow display mode changes (a resample only happens when the scale actually changes)
    const DisplayInfo display = gpu_display();
    const bool movie = display.rgb24;
    int want = effective_scale(display);
    if (want != gpu_scale()) {
        const int previous_scale = gpu_scale();
        gpu_set_scale(want);
        if (gpu_scale() != previous_scale)
            LOGI("internal resolution %dx for a %d-line display", gpu_scale(), display.h);
    }
    if (save_at_frame && frame_counter == save_at_frame) state_request_save(save_at_slot);
    // test of the graphics card recovery: GT_TEST_DEVICE_RESET=frame (or frame:cpu)
    static const char* reset_test = SDL_getenv("GT_TEST_DEVICE_RESET");
    if (reset_test && frame_counter == strtoull(reset_test, nullptr, 10)) {
        recover_video_device(strstr(reset_test, "cpu") != nullptr);
    }
    if (load_at_frame && frame_counter == load_at_frame) state_request_load(load_at_slot);
    static double p_last = 0, p_sync = 0, p_conv = 0, p_present = 0, p_pacing = 0;
    double t0 = now_seconds();
    gpu_sync();
    gpu_hw_release();
    double t1 = now_seconds();
    display_size(frame_w, frame_h);
    SDL_Rect src = {0, 0, frame_w, frame_h};
    int ww, wh;
    SDL_GetRendererOutputSize(renderer, &ww, &wh);
    // the game's picture is drawn for a 4:3 screen; a wider aspect renders a wider field of
    // view into the same picture (runtime/gte.cpp), shown stretched to that aspect
    const double gameplay_aspect = target_aspect(ww, wh);
    if (gameplay_aspect != aspect()) set_aspect(gameplay_aspect);
    const double a = movie && fmv_original_aspect ? 4.0 / 3.0 : gameplay_aspect;
    int dw = ww, dh = (int)(ww / a + 0.5);
    if (dh > wh) { dh = wh; dw = (int)(wh * a + 0.5); }
    if (crop_overscan && !movie) {
        const int x = frame_w / 40;
        const int y = frame_h / 40;
        src = {x, y, frame_w - x * 2, frame_h - y * 2};
    }
    if (integer_scale) {
        const int native_height = std::max(1, src.h / (movie ? 1 : gpu_scale()));
        const int multiple = dh / native_height;
        if (multiple >= 1) {
            dh = multiple * native_height;
            dw = std::min(ww, (int)(dh * a + 0.5));
        }
    }
    SDL_Rect dst = {(ww - dw) / 2, (wh - dh) / 2, dw, dh};
    // a GPU filter receives the full picture and does its own scaling
    const bool gpu_filter_selected = output_filter == OutputFilter::Cas || output_filter == OutputFilter::Fsr
        || output_filter == OutputFilter::Crt;
    // FMVs are 320x240 MDEC pictures: with bilinear FMV scaling they also go through FSR/CAS/CRT,
    // which enlarges them much more cleanly; "nearest" FMV scaling keeps the raw pixels.
    const char* gpu_post = !gpu_filter_selected || (movie && !fmv_linear_filter) ? nullptr : gpu_post_shader;
    const bool box = !gpu_post && downsample_output && !movie && display.h <= VBLANK_START_LINE + 16 && dw > 0 && dh > 0
        && (src.w > dw || src.h > dh);
    const int upload_w = box ? std::min(src.w, dw) : frame_w;
    const int upload_h = box ? std::min(src.h, dh) : frame_h;
    const bool cas = !movie && !gpu_post && output_filter == OutputFilter::Cas;
    const bool sharpen = !movie && output_filter == OutputFilter::Sharp;
    const bool shot_now = (shot_frame && frame_counter == shot_frame) || (shot_every && frame_counter % shot_every == 0);
    static const bool gpu_edge = SDL_getenv("GT_GPU_EDGE_FILTER") != nullptr;
    // GPU shaders read the texture size, so the texture must match the picture exactly
    const bool exact_texture = gpu_edge || gpu_post_shader || gpu_aa || bloom_level || lut_on || gpu_hw_active();
    if (!texture || upload_w > tex_w || upload_h > tex_h ||
        (exact_texture && (upload_w != tex_w || upload_h != tex_h))) {
        if (texture) SDL_DestroyTexture(texture);
        tex_w = exact_texture ? upload_w : std::max(upload_w, 1024);
        tex_h = exact_texture ? upload_h : std::max(upload_h, 512);
        // drawn on the graphics card, the picture is written into the texture there
        texture = SDL_CreateTexture(renderer, SDL_PIXELFORMAT_ARGB8888,
                                    gpu_hw_active() ? SDL_TEXTUREACCESS_TARGET : SDL_TEXTUREACCESS_STREAMING, tex_w, tex_h);
    }
    SDL_Rect upload{0, 0, upload_w, upload_h};
    void* pixels;
    int pitch;
    if (gpu_hw_active() && !shot_now && !sharpen && !cas && !box && texture && gpu_hw_present(texture)) {
        // the graphics card drew the picture straight into the texture
    } else if (!shot_now && !sharpen && !cas && !box && texture && SDL_LockTexture(texture, &upload, &pixels, &pitch) == 0) {
        convert_display((uint32_t*)pixels, pitch / 4, frame_w, frame_h);
        SDL_UnlockTexture(texture);
    } else {
        frame.resize((size_t)frame_w * frame_h);
        convert_display(frame.data(), frame_w, frame_w, frame_h);
        static std::vector<uint32_t> reduced, filtered;
        const uint32_t* image = frame.data();
        if (box) {
            reduce_frame(reduced, image, frame_w, src, upload_w, upload_h);
            image = reduced.data();
            src = upload;
        }
        if (sharpen || cas) {
            filtered.resize((size_t)upload_w * upload_h);
            if (cas) cas_sharpen(filtered.data(), image, upload_w, upload_h);
            else sharpen_output(filtered.data(), image, upload_w, upload_h);
            image = filtered.data();
            if (shot_now && !box) {
                frame.swap(filtered);
                image = frame.data();
            }
        }
        if (texture) SDL_UpdateTexture(texture, &upload, image, upload_w * 4);
    }
    // GPU anti-aliasing: the picture is first redrawn through FXAA into a texture of its own size,
    // and that texture then goes through the chosen filter (FSR, CAS, CRT or plain scaling)
    SDL_Texture* picture = texture;
    const bool fx_frame = texture && !movie && !box;
    if (fx_frame && (aa_smaa || bloom_level || lut_on)) SDL_SetTextureBlendMode(texture, SDL_BLENDMODE_NONE);
    if (fx_frame && gpu_aa && aa_smaa) {
        // SMAA: bordas → pesos (com as tabelas do SMAA) → mistura com a imagem original
        SDL_Texture* edges = fx_target(fx_edges, tex_w, tex_h);
        SDL_Texture* weights = fx_target(fx_weights, tex_w, tex_h);
        if (!aa_target || aa_w != tex_w || aa_h != tex_h) {
            if (aa_target) SDL_DestroyTexture(aa_target);
            aa_target = SDL_CreateTexture(renderer, SDL_PIXELFORMAT_ARGB8888, SDL_TEXTUREACCESS_TARGET, tex_w, tex_h);
            aa_w = tex_w;
            aa_h = tex_h;
            if (aa_target) SDL_SetTextureBlendMode(aa_target, SDL_BLENDMODE_NONE);
        }
        if (edges && weights && aa_target && fx_pass(texture, edges, "smaa_e") && fx_pass(edges, weights, "smaa_w")
            && fx_pass(texture, aa_target, "smaa_b", weights))
            picture = aa_target;
    } else if (gpu_aa && texture && !movie && !box) {
        if (!aa_target || aa_w != tex_w || aa_h != tex_h) {
            if (aa_target) SDL_DestroyTexture(aa_target);
            aa_target = SDL_CreateTexture(renderer, SDL_PIXELFORMAT_ARGB8888, SDL_TEXTUREACCESS_TARGET, tex_w, tex_h);
            aa_w = tex_w;
            aa_h = tex_h;
            if (!aa_target) {
                LOGW("GPU anti-aliasing disabled: %s", SDL_GetError());
                gpu_aa = false;
            }
        }
        if (aa_target && SDL_SetRenderTarget(renderer, aa_target) == 0) {
            SDL_SetHint("GT_GPU_POST_ACTIVE", "aa");
            SDL_RenderCopy(renderer, texture, nullptr, nullptr);
            SDL_RenderFlush(renderer);
            SDL_SetHint("GT_GPU_POST_ACTIVE", "");
            post_hint_cleared = true;
            SDL_SetRenderTarget(renderer, nullptr);
            picture = aa_target;
        }
    }
    if (fx_frame && (bloom_level || lut_on)) {
        SDL_Texture* glow = nullptr;
        if (bloom_level) {
            // brilho das luzes em 1/4 da resolução: realce das áreas claras e desfoque nos dois sentidos
            const int qw = std::max(1, tex_w / 4), qh = std::max(1, tex_h / 4);
            SDL_Texture* a = fx_target(fx_bloom_a, qw, qh);
            SDL_Texture* b = fx_target(fx_bloom_b, qw, qh);
            if (a && b && fx_pass(picture, a, bloom_level == 1 ? "bloom_d1" : "bloom_d2") && fx_pass(a, b, "bloom_h")
                && fx_pass(b, a, "bloom_v"))
                glow = a;
        }
        const char* grade = glow && lut_on ? "grade_bl" : glow ? "grade_b" : lut_on ? "grade_l" : nullptr;
        SDL_Texture* graded = grade ? fx_target(fx_grade, tex_w, tex_h) : nullptr;
        if (graded && fx_pass(picture, graded, grade, glow)) picture = graded;
    }
    double t2 = now_seconds();
    SDL_SetRenderDrawColor(renderer, 0, 0, 0, 255);
    SDL_RenderClear(renderer);
    const bool show_bezel = bezel_texture && aspect_mode == 0 && !integer_scale;
    if (show_bezel) {
        // drawn without the GPU filter, then the filter is chosen again for the game picture
        if (gpu_post_shader) { SDL_SetHint("GT_GPU_POST_ACTIVE", ""); post_hint_cleared = true; }
        SDL_RenderCopy(renderer, bezel_texture, nullptr, nullptr);
        SDL_RenderFlush(renderer);
    }
    if (texture) {
        const bool linear = movie ? fmv_linear_filter
            : output_filter == OutputFilter::Linear || output_filter == OutputFilter::Sharp || output_filter == OutputFilter::Cas || box
                || gpu_post
                || (output_filter == OutputFilter::Adaptive && display.h > VBLANK_START_LINE + 16);
        const auto desired_filter = linear ? SDL_ScaleModeLinear : SDL_ScaleModeNearest;
        SDL_ScaleMode current_filter;
        if (SDL_GetTextureScaleMode(picture, &current_filter) == 0 && current_filter != desired_filter)
            SDL_SetTextureScaleMode(picture, desired_filter);
        if (gpu_post_shader) {
            static const char* active = "";
            const char* want = gpu_post ? gpu_post : "";
            if (post_hint_cleared || strcmp(active, want) != 0) {
                post_hint_cleared = false;
                active = want;
                SDL_SetHint("GT_GPU_POST_ACTIVE", want);
            }
        }
        if (gpu_edge) {
            static bool edge_active = false;
            if (edge_active == movie) {
                edge_active = !movie;
                SDL_SetHint("GT_GPU_EDGE_ACTIVE", edge_active ? "1" : "0");
                if (edge_active) {
                    static bool logged = false;
                    if (!logged) { LOGI("GPU edge post-processing active"); logged = true; }
                }
            }
        }
        SDL_RenderCopy(renderer, picture, &src, &dst);
    }
    if (scanlines && dw > 0 && dh > 0) {
        static std::vector<SDL_Rect> lines;
        lines.clear();
        for (int y = dst.y + 2; y < dst.y + dh; y += 3)
            lines.push_back({dst.x, y, dst.w, 1});
        SDL_SetRenderDrawBlendMode(renderer, SDL_BLENDMODE_BLEND);
        SDL_SetRenderDrawColor(renderer, 0, 0, 0, 58);
        if (!lines.empty()) SDL_RenderFillRects(renderer, lines.data(), (int)lines.size());
        SDL_SetRenderDrawBlendMode(renderer, SDL_BLENDMODE_NONE);
    }
    if (fps_corner >= 0) draw_fps_overlay(dst);
    SDL_RenderPresent(renderer);
    if (profile) {
        double t3 = now_seconds();
        p_sync += t1 - t0; p_conv += t2 - t1; p_present += t3 - t2;
        static double prev_t3 = 0;
        static std::vector<double> frame_times;
        if (prev_t3) {
            g_prof_max_frame = std::max(g_prof_max_frame, t3 - prev_t3);
            frame_times.push_back(t3 - prev_t3);
        }
        prev_t3 = t3;
        if (frame_counter % 300 == 0) {
            // the first 300 frames (boot) are not reported: the counters start there
            const bool warmup = p_last == 0;
            // typical frame (median), the slow ones (99th percentile) and the worst
            std::vector<double> sorted = frame_times;
            std::sort(sorted.begin(), sorted.end());
            const double median = sorted.empty() ? 0 : sorted[sorted.size() / 2];
            const double p99 = sorted.empty() ? 0 : sorted[std::min(sorted.size() - 1, sorted.size() * 99 / 100)];
            frame_times.clear();
            char audio_queue[32] = "no sample";
            if (g_prof_min_queue != kNoAudioQueueSample)
                snprintf(audio_queue, sizeof audio_queue, "%.1f ms", g_prof_min_queue / 4.0 / 44.1);
            if (!warmup) LOGI("profile: frame median %.2f ms, 99%% %.2f ms, worst %.1f ms, lowest audio queue %s, audio refills %d",
                 median * 1000, p99 * 1000, g_prof_max_frame * 1000, audio_queue, g_prof_underruns);
            g_prof_underruns = 0;
            g_prof_max_frame = 0;
            g_prof_min_queue = kNoAudioQueueSample;
            double total = t3 - p_last;
            if (!warmup) LOGI("profile: frame pacing %.2f ms/frame, other work %.2f ms/frame",
                 p_pacing * 1000 / 300, (total - p_sync - p_conv - p_present - p_pacing) * 1000 / 300);
            if (!warmup) LOGI("profile: %.2f ms/frame: emu %.2f, gpu wait %.2f, convert %.2f, present %.2f, stalls %.1f/frame (tex %llu upload %llu download %llu)",
                 total * 1000 / 300, (total - p_sync - p_conv - p_present) * 1000 / 300, p_sync * 1000 / 300,
                 p_conv * 1000 / 300, p_present * 1000 / 300, g_gpu_stalls / 300.0, (unsigned long long)g_gpu_stall_why[1],
                 (unsigned long long)g_gpu_stall_why[2], (unsigned long long)g_gpu_stall_why[3]);
            memset(g_gpu_stall_why, 0, sizeof g_gpu_stall_why);
            if (!warmup) LOGI("profile: gpu sync wait %.2f ms/frame (incl. vblank), queue full %.2f ms/frame, vram copies %.1f/frame",
                 g_gpu_wait_s * 1000 / 300, g_gpu_full_s * 1000 / 300, g_gpu_copies / 300.0);
            g_gpu_wait_s = g_gpu_full_s = 0;
            g_gpu_copies = 0;
            if (gpu_hw_active()) {
                static uint64_t last[4];
                uint64_t now[4];
                gpu_hw_stats(now);
                if (!warmup) LOGI("profile: graphics card %.1f draws, %.1f batches, %.2f texture copies, %.2f read-backs per frame",
                     (now[0] - last[0]) / 300.0, (now[1] - last[1]) / 300.0, (now[2] - last[2]) / 300.0, (now[3] - last[3]) / 300.0);
                memcpy(last, now, sizeof last);
            }
            p_last = t3; p_sync = p_conv = p_present = p_pacing = 0; g_gpu_stalls = 0;
        }
    }
    if (shot_frame && frame_counter == shot_frame) save_screenshot(shot_path);
    if (shot_every && frame_counter % shot_every == 0) {
        char name[64];
        snprintf(name, sizeof name, "/shot_%06llu.bmp", (unsigned long long)frame_counter);
        save_screenshot(shot_dir + name);
    }
    if (exit_after_frames && frame_counter >= exit_after_frames) g_quit = true;

    do {
        frontend_poll_input();
        if (g_quit) {
#ifdef GT_ACHIEVEMENTS
            ra_finish();
#endif
            bool saved = bios_flush_cards();
            SDL_Quit();
            fflush(stderr);
            fflush(stdout);
            _Exit(saved ? 0 : 74);
        }
        if (paused) SDL_Delay(16);
    } while (paused);

    const double period = video_lines_per_frame() * cycles_per_video_line() / CPU_HZ;
    const double refresh_ratio = pal_disc ? 1.0 / (60.0 * period) : 1.0;
    double t = now_seconds();
    if (next_frame_time == 0 || t - next_frame_time > 0.25) next_frame_time = t;
    next_frame_time += period;
    if (!fast_forward && !overlay_turbo) {
        const double pace_start = now_seconds();
        double wait = next_frame_time - pace_start;
        if (wait > 0.002) std::this_thread::sleep_for(std::chrono::duration<double>(wait - 0.001));
        while (now_seconds() < next_frame_time) {}
        if (profile && wait > 0) p_pacing += now_seconds() - pace_start;
    }

    static double fps_t = 0;
    static uint64_t fps_n = 0;
    static double fps = 0;
    g_display_fps = fps;
    static std::string last_title;
    if (fps_t == 0) fps_t = t;
    if (t - fps_t >= 1.0) {
        fps = (frame_counter - fps_n) / (t - fps_t);
        fps_t = t;
        fps_n = frame_counter;
        // 8x draws 64 times the native pixel count on the CPU. If this computer cannot keep the
        // game at full speed with it, step down to 4x instead of letting the race slow down.
        static int slow_seconds = 0;
        if (!gpu_hw_active() && user_scale >= 8 && gpu_scale() >= 8 && !fast_forward && !overlay_turbo && !paused && fps < 52 * refresh_ratio) {
            if (++slow_seconds >= 2) {
                slow_seconds = 0;
                // far below full speed (under 40 fps): SMAA and bloom alone will not save 8x, so
                // go straight to 4x instead of stuttering through one more step
                if (perf_step == 0 && (aa_smaa || bloom_level) && fps >= 40 * refresh_ratio) {
                    LOGW("8x is too slow on this computer (%.0f fps): turning off SMAA and light bloom at 8x", fps);
                    aa_smaa = false;
                    bloom_level = 0;
                    perf_step = 1;
                } else {
                    LOGW("8x internal resolution is too slow on this computer (%.0f fps): switching to 4x", fps);
                    user_scale = 4;
                    perf_step = 2;
                }
                perf_save(perf_step);
            }
        } else {
            slow_seconds = 0;
        }
        // On the graphics card (an integrated one at a high scale, typically): when the game stays
        // below full speed for 4 seconds, SMAA and the light bloom go first, then the scale steps
        // down (8, 6, 4, 3, 2). Boot and 60 fps races (which have their own check) are left out.
        static int gpu_slow_seconds = 0;
        const bool race60 = gt60_enabled && gpu_display().h <= VBLANK_START_LINE + 16;
        if (gpu_hw_active() && frame_counter > 1200 && !race60 && !fast_forward && !overlay_turbo && !paused && fps < 50 * refresh_ratio) {
            if (++gpu_slow_seconds >= 4) {
                gpu_slow_seconds = 0;
                GpuPerf p = gpu_perf_load();
                if (p.adapter != gpu_hw_adapter()) p = GpuPerf{gpu_hw_adapter(), 0, false};
                if (aa_smaa || bloom_level) {
                    LOGW("the graphics card is too slow here at %dx (%.0f fps): turning off SMAA and light bloom", gpu_scale(), fps);
                    aa_smaa = false;
                    bloom_level = 0;
                    p.light = true;
                    p.scale = user_scale;
                    gpu_perf_save(p);
                } else if (user_scale > 2) {
                    // (not below 2x: any graphics card draws 2x easily; slower than that, the
                    // processor or the vertical sync holds the game back, and 1x would only blur it)
                    const int lower = user_scale >= 8 ? 6 : user_scale >= 6 ? 4 : user_scale - 1;
                    LOGW("the graphics card is too slow here at %dx (%.0f fps): switching to %dx", user_scale, fps, lower);
                    user_scale = lower;
                    p.scale = lower;
                    gpu_perf_save(p);
                }
            }
        } else {
            gpu_slow_seconds = 0;
        }
        // races at 60 fps draw twice as many pictures: if this computer cannot keep up, back to 30
        static int slow_race_seconds = 0;
        if (gt60_enabled && frame_counter > 1200 && gpu_display().h <= VBLANK_START_LINE + 16 &&
            !fast_forward && !overlay_turbo && !paused && fps < 52 * refresh_ratio) {
            if (++slow_race_seconds >= 3) {
                LOGW("60 fps races are too slow on this computer (%.0f fps): back to 30 fps", fps);
                gt60_off();
            }
        } else {
            slow_race_seconds = 0;
        }
        // full-scale menus (HD textures on a tall screen) step back to half scale if they are slow
        static int slow_menu_seconds = 0;
        const DisplayInfo shown = gpu_display();
        // (the first 20 seconds are left out: the boot logos and the first loads run slow anyway)
        if (hd_menus && !hd_menus_slow && frame_counter > 1200 && shown.h > VBLANK_START_LINE + 16 &&
            gpu_scale() > std::max(1, user_scale / 2) && !fast_forward && !overlay_turbo && !paused && fps < 52 * refresh_ratio) {
            if (++slow_menu_seconds >= 3) {
                LOGW("full-resolution menus are too slow on this computer (%.0f fps): back to %dx", fps, std::max(1, user_scale / 2));
                hd_menus_slow = true;
            }
        } else {
            slow_menu_seconds = 0;
        }
    }
    char title[512];
    const char* msg = state_message();
    snprintf(title, sizeof title, "Gran Turismo (static recomp) - %.1f fps - %s - %dx%s - slot %d%s%s%s%s%s%s",
             fps, aspect_names[aspect_mode],
             gpu_scale(), g_pgxp ? " PGXP" : "", state_slot,
             output_filter == OutputFilter::Fsr ? " - FSR" : output_filter == OutputFilter::Crt ? " - CRT" :
             output_filter == OutputFilter::Cas ? " - CAS" : output_filter == OutputFilter::Sharp ? " - Sharp" : output_filter == OutputFilter::Adaptive ? " - Adaptive"
                 : output_filter == OutputFilter::Linear ? " - Linear" : " - Nearest",
             scanlines ? " CRT" : "", integer_scale ? " Integer" : "",
             overlay_turbo ? " Turbo" : "", *msg ? " - " : "", msg);
#ifdef _WIN32
    if (launcher_host) {
        const bool on_gpu = gpu_hw_active();
        const char* reason = on_gpu ? (gpu_scale() < effective_scale(gpu_display()) ? "scale" : "") :
            started_with_gpu ? "reset" : gpu_start_failure.c_str();
        const size_t len = strlen(title);
        snprintf(title + len, sizeof title - len, " | GT-DRAW:%s|%s",
                 on_gpu ? gpu_hw_adapter() : "CPU", reason);
    }
#endif
    if (last_title != title) {
        SDL_SetWindowTitle(window, title);
        last_title = title;
    }
#ifdef __ANDROID__
    // no window title on a phone: log the status every 10 s, and messages as they come
    static std::string last_msg;
    if ((frame_counter % 600 == 0) || (*msg && last_msg != msg)) LOGI("%s", title + strlen("Gran Turismo (static recomp) - "));
    last_msg = msg;
#endif
}

// a save state was just loaded: drop audio from before it and restart frame pacing
void frontend_after_load() {
#ifdef GT_ACHIEVEMENTS
    ra_reset();
#endif
    if (audio_dev) SDL_ClearQueuedAudio(audio_dev);
    next_frame_time = 0;
}

void frontend_audio(const int16_t* stereo, int frames) {
    // Always-on audio health line every ~10 s, so a silent session can be diagnosed from gt.log.
    static uint64_t health_frames = 0;
    static int health_peak = 0;
    for (int i = 0; i < frames * 2; i++) health_peak = std::max(health_peak, std::abs((int)stereo[i]));
    health_frames += frames;
    if (health_frames >= 44100 * 10) {
        const uint32_t queued_bytes = audio_dev ? SDL_GetQueuedAudioSize(audio_dev) : 0;
        const SpuLevels spu = spu_take_levels();
        LOGI("audio health: game peak %d, device queue %u ms, volume %d%%, fast-forward %s, device %s"
             " | effects peak %d (voices %d), music/CD peak %d (CD audio %s, CD volume %d), master %d/%d%s",
             health_peak, queued_bytes / (44100 * 4 / 1000), audio_volume,
             (fast_forward || overlay_turbo) ? "on" : "off",
             !audio_dev ? "closed" : SDL_GetAudioDeviceStatus(audio_dev) == SDL_AUDIO_PLAYING ? "playing" : "paused",
             spu.voice_peak, spu.voices, spu.cd_peak, spu.cd_on ? "on" : "off", spu.cd_volume,
             spu.master_l, spu.master_r, spu.unmuted ? "" : ", SPU muted");
        health_frames = 0;
        health_peak = 0;
    }
    if (!audio_dev || fast_forward || overlay_turbo || audio_volume == 0) return;
    static uint64_t total = 0;
    static int peak = 0;
    for (int i = 0; i < frames * 2; i++) peak = std::max(peak, std::abs((int)stereo[i]));
    total += frames;
    if (profile && total >= 44100 * 5) {
        LOGI("audio: %llu frames queued in the last 5 s, peak %d", (unsigned long long)total, peak);
        total = 0;
        peak = 0;
    }
    uint32_t queued = SDL_GetQueuedAudioSize(audio_dev);
    g_prof_min_queue = std::min(g_prof_min_queue, queued);
    if (queued > 44100 * 4 / 5) return;  // > 200 ms behind: drop
    // Keep a cushion of queued audio so a slow frame doesn't run the device dry. Without one
    // the queue level is whatever happened at startup, often ~0: every frame over 16.7 ms is
    // then an audible gap. Below ~12 ms, pad back up to 50 ms with silence (one short gap).
    const uint32_t low = 44100 * 4 * 12 / 1000, target = 44100 * 4 * 50 / 1000;
    if (queued < low) {
        static std::vector<int16_t> silence;
        silence.assign((target - queued) / 2 & ~1u, 0);
        SDL_QueueAudio(audio_dev, silence.data(), (uint32_t)silence.size() * 2);
        if (queued) g_prof_underruns++;
    }
    if (audio_volume == 100) {
        SDL_QueueAudio(audio_dev, stereo, frames * 4);
    } else {
        static std::vector<int16_t> adjusted;
        adjusted.resize(frames * 2);
        for (int i = 0; i < frames * 2; ++i)
            adjusted[i] = (int16_t)((int)stereo[i] * audio_volume / 100);
        SDL_QueueAudio(audio_dev, adjusted.data(), frames * 4);
    }
}

static std::string find_disc(int argc, char** argv) {
    if (argc > 1 && argv[1][0] != '-') return argv[1];
    const char* env = getenv("GT_DISC");
    if (env) return env;
    FILE* f = fopen("gt_disc.txt", "r");
    if (f) {
        char line[1024] = {};
        if (fgets(line, sizeof line, f)) {
            fclose(f);
            std::string s = line;
            while (!s.empty() && (s.back() == '\n' || s.back() == '\r')) s.pop_back();
            return s;
        }
        fclose(f);
    }
    // otherwise the first .cue (or .bin) in the working directory
    std::error_code ec;
    for (const char* ext : {".cue", ".bin"})
        for (const auto& e : std::filesystem::directory_iterator(".", ec)) {
            std::string ex = e.path().extension().string();
            for (char& ch : ex) ch = (char)tolower((unsigned char)ch);
            if (e.is_regular_file(ec) && ex == ext) return e.path().filename().string();
        }
    return "";
}

}  // namespace psx

using namespace psx;

int main(int argc, char** argv) {
#ifdef _WIN32
    OSVERSIONINFOEXW version{};
    version.dwOSVersionInfoSize = sizeof version;
    using GetWindowsVersion = LONG (WINAPI*)(OSVERSIONINFOEXW*);
    auto getVersion = reinterpret_cast<GetWindowsVersion>(GetProcAddress(GetModuleHandleW(L"ntdll.dll"), "RtlGetVersion"));
    if (!getVersion || getVersion(&version) != 0 || version.dwMajorVersion < 10 ||
        version.dwBuildNumber < 10240 || version.wProductType != VER_NT_WORKSTATION) {
        if (argc != 3 || strcmp(argv[1], "--identify-disc") != 0)
            MessageBoxW(nullptr, L"GT Recomp requires Windows 10 or Windows 11.", L"GT Recomp", MB_OK | MB_ICONINFORMATION);
        return 1;
    }
#endif
    if (argc == 3 && !strcmp(argv[1], "--identify-disc")) return identify_disc(argv[2]);
#ifdef _WIN32
    // GUI build: no console, so keep the log in a file next to the game
    if (_fileno(stderr) < 0) freopen("gt.log", "w", stderr);
#endif
#ifdef __ANDROID__
    // everything lives in the app's external files directory
    // (/sdcard/Android/data/<package>/files): disc image, gt.cfg, memory cards, states, gt.log
    if (const char* dir = SDL_AndroidGetExternalStoragePath()) {
        std::error_code ec;
        std::filesystem::current_path(dir, ec);
    }
    freopen("gt.log", "w", stderr);
    setvbuf(stderr, nullptr, _IOLBF, 0);
#endif
    if (argc == 2 && !strcmp(argv[1], "--list-controllers")) {
        if (SDL_Init(SDL_INIT_GAMECONTROLLER) != 0) return 1;
        for (int i = 0; i < SDL_NumJoysticks(); ++i) {
            const char* name = SDL_JoystickNameForIndex(i);
            if (name) printf("%s\n", name);
        }
        SDL_Quit();
        return 0;
    }
    std::string disc = find_disc(argc, argv);
    if (disc.empty()) {
        fprintf(stderr, "usage: %s <Gran Turismo (USA).cue|.bin>\n  (or put the path in gt_disc.txt)\n", argv[0]);
#ifdef __ANDROID__
        std::string msg = "Copy the Gran Turismo (USA) .cue and .bin into\n" + std::filesystem::current_path().string();
        SDL_ShowSimpleMessageBox(SDL_MESSAGEBOX_ERROR, "Disc image not found", msg.c_str(), nullptr);
#endif
        return 1;
    }
    // defaults: 4x internal resolution with sub-pixel vertices; on phones 2x, filling the
    // screen (gt.cfg and options override)
#ifdef __ANDROID__
    user_scale = 2;
    aspect_mode = 2;
#else
    user_scale = 4;
#endif
    g_pgxp = true;
    load_settings();
    for (int i = 1; i < argc; i++) {
        if (!strcmp(argv[i], "-v")) g_log_level = LOG_DEBUG;
#ifdef _WIN32
        else if (!strcmp(argv[i], "--launcher-host") && i + 1 < argc)
            launcher_host = reinterpret_cast<HWND>(static_cast<uintptr_t>(strtoull(argv[++i], nullptr, 10)));
#endif
        else if (!strcmp(argv[i], "--kmh")) g_hooks_on = 1;
        else if (!strcmp(argv[i], "--gt2-draw-distance")) gt2_draw_distance = true;
        else if (!strcmp(argv[i], "--gt60-rev1")) gt60_enabled = 1;
        else if (!strcmp(argv[i], "--arcade-timescale")) arcade_timescale_enabled = 1;
        else if (!strcmp(argv[i], "--arcade-manufacturers")) arcade_manufacturers_enabled = true;
        else if (!strcmp(argv[i], "--simulation-credits")) simulation_credits_enabled = true;
        else if (!strcmp(argv[i], "--practice")) g_data_dir = "practice";
        else if (!strcmp(argv[i], "--integer-scale")) integer_scale = true;
        else if (!strcmp(argv[i], "--disable-player-two")) second_player = false;
        else if (!strcmp(argv[i], "--scanlines")) scanlines = true;
        else if (!strcmp(argv[i], "--vsync")) presentation_vsync = true;
        else if (!strcmp(argv[i], "--pgxp-textures")) perspective_textures = true;
        else if (!strcmp(argv[i], "--pgxp-colors")) perspective_colors = true;
        else if (!strcmp(argv[i], "--bilinear-filter")) output_filter = OutputFilter::Linear;
        else if (!strcmp(argv[i], "--nearest-filter")) output_filter = OutputFilter::Nearest;
        else if (!strcmp(argv[i], "--sharp-filter")) output_filter = OutputFilter::Sharp;
        else if (!strcmp(argv[i], "--adaptive-filter")) output_filter = OutputFilter::Adaptive;
        else if (!strcmp(argv[i], "--cas")) output_filter = OutputFilter::Cas;
        else if (!strcmp(argv[i], "--fsr")) output_filter = OutputFilter::Fsr;
        else if (!strcmp(argv[i], "--crt-shader")) output_filter = OutputFilter::Crt;
        else if (!strcmp(argv[i], "--cas-strength") && i + 1 < argc) cas_strength = std::clamp(atoi(argv[++i]), 0, 100);
        else if (!strcmp(argv[i], "--downsample")) downsample_output = true;
        else if (!strcmp(argv[i], "--linear-polygons")) linear_polygon_textures = true;
        else if (!strcmp(argv[i], "--linear-sprites")) linear_sprite_textures = true;
        else if (!strcmp(argv[i], "--true-color")) gpu_set_true_color(true);
        else if (!strcmp(argv[i], "--gpu-aa")) gpu_aa_requested = true;
        else if (!strcmp(argv[i], "--aa-smaa")) aa_smaa_requested = true;
        else if (!strcmp(argv[i], "--bloom") && i + 1 < argc) bloom_requested = std::clamp(atoi(argv[++i]), 0, 2);
        else if (!strcmp(argv[i], "--color-lut") && i + 1 < argc) lut_requested = argv[++i];
        else if (!strcmp(argv[i], "--smooth-hud")) { gpu_set_smooth_sprites(true); smooth_hud = true; }
        else if (!strcmp(argv[i], "--hd-menu-images")) { gpu_enable_hd_menu_images(); hd_menus = true; }
        else if (!strcmp(argv[i], "--texture-lod")) { gpu_set_texture_lod(true); texture_lod_on = true; }
        else if (!strcmp(argv[i], "--texture-filter") && i + 1 < argc) {
            const char* mode = argv[++i];
            gpu_set_texture_filter(!strcmp(mode, "jinc2") ? 2 : 1);
            texture_filter_name = !strcmp(mode, "jinc2") ? "JINC2 (bilinear at 8x)" : "bilinear";
        }
        else if (!strcmp(argv[i], "--color-grade") && i + 1 < argc) {
            const char* mode = argv[++i];
            color_grade_name = !strcmp(mode, "vivid") ? "vivid" : !strcmp(mode, "cinema") ? "cinema" : "original";
            gpu_set_color_grade(!strcmp(mode, "vivid") ? 1 : !strcmp(mode, "cinema") ? 2 : 0);
        }
        else if (!strcmp(argv[i], "--nearest-fmv")) fmv_linear_filter = false;
        else if (!strcmp(argv[i], "--fmv-follow-aspect")) fmv_original_aspect = false;
        else if (!strcmp(argv[i], "--crop-overscan")) crop_overscan = true;
        else if (!strcmp(argv[i], "--video-driver") && i + 1 < argc) preferred_renderer = argv[++i];
        else if (!strcmp(argv[i], "--renderer") && i + 1 < argc) {
            const char* r = argv[++i];
            renderer_request = !strcmp(r, "gpu") ? 2 : !strcmp(r, "auto") ? 1 : 0;
        }
        else if (!strcmp(argv[i], "--widescreen")) aspect_mode = 1;
        else if (!strcmp(argv[i], "--no-widescreen")) aspect_mode = 0;
        else if (!strcmp(argv[i], "--aspect") && i + 1 < argc) {
            std::string a = argv[++i];
            int w = 0, h = 0;
            forced_aspect = 0;
            bool known = false;
            for (int k = 0; k < 4; k++) {
                if (a == aspect_names[k]) { aspect_mode = k; known = true; break; }
            }
            if (!known && sscanf(a.c_str(), "%d:%d", &w, &h) == 2 && w > 0 && h > 0) forced_aspect = (double)w / h;
        }
        else if (!strcmp(argv[i], "--scale") && i + 1 < argc) user_scale = atoi(argv[++i]);
        else if (!strcmp(argv[i], "--pgxp")) g_pgxp = true;
        else if (!strcmp(argv[i], "--no-pgxp")) g_pgxp = false;
        else if (!strcmp(argv[i], "--dither")) gpu_set_dither(true);
        else if (!strcmp(argv[i], "--no-dither")) gpu_set_dither(false);
        else if (!strcmp(argv[i], "--frames") && i + 1 < argc) exit_after_frames = strtoull(argv[++i], nullptr, 10);
        else if (!strcmp(argv[i], "--shot") && i + 2 < argc) {
            shot_frame = strtoull(argv[++i], nullptr, 10);
            shot_path = argv[++i];
        } else if (!strcmp(argv[i], "--shot-every") && i + 2 < argc) {
            shot_every = strtoull(argv[++i], nullptr, 10);
            shot_dir = argv[++i];
        } else if (!strcmp(argv[i], "--turbo")) fast_forward = true;
        else if (!strcmp(argv[i], "--profile")) profile = true;
        else if (!strcmp(argv[i], "--display") && i + 1 < argc) display_index = atoi(argv[++i]);
        else if (!strcmp(argv[i], "--fullscreen")) start_fullscreen = true;
        else if (!strcmp(argv[i], "--external-capture")) external_capture = true;
        else if (!strcmp(argv[i], "--initial-volume") && i + 1 < argc)
            audio_volume = std::clamp(atoi(argv[++i]), 0, 100);
        else if (!strcmp(argv[i], "--bezel") && i + 1 < argc) bezel_path = argv[++i];
        else if (!strcmp(argv[i], "--fps-overlay") && i + 1 < argc) fps_corner = atoi(argv[++i]);
        else if (!strcmp(argv[i], "--fps-font") && i + 1 < argc) fps_font_path = argv[++i];
        else if (!strcmp(argv[i], "--fps-comma")) fps_comma = true;
        else if (!strcmp(argv[i], "--save-state-at") && i + 2 < argc) {
            save_at_frame = strtoull(argv[++i], nullptr, 10);
            save_at_slot = atoi(argv[++i]);
        } else if (!strcmp(argv[i], "--load-state-at") && i + 2 < argc) {
            load_at_frame = strtoull(argv[++i], nullptr, 10);
            load_at_slot = atoi(argv[++i]);
        } else if (!strcmp(argv[i], "--load-state") && i + 1 < argc) load_at_start = atoi(argv[++i]);
        else if (!strcmp(argv[i], "--interp")) g_pure_interp = true;
        else if (!strcmp(argv[i], "--gt2-disc")) gt2_boot = true;  // (also found from the disc below)
        else if (!strcmp(argv[i], "--verify")) g_verify = true;
        else if (!strcmp(argv[i], "--check-sregs")) g_check_sregs = true;
        else if (!strcmp(argv[i], "--prim-log")) g_prim_log = true;
        else if (!strcmp(argv[i], "--keys") && i + 1 < argc) parse_keys(argv[++i]);
        else if (!strcmp(argv[i], "--hash-log") && i + 1 < argc) g_hash_log = fopen(argv[++i], "w");
        else if (!strcmp(argv[i], "--break-cycles") && i + 1 < argc) g_break_cycles = strtoll(argv[++i], nullptr, 10);
        else if (!strcmp(argv[i], "--trace") && i + 3 < argc) {
            g_trace_start = strtoll(argv[++i], nullptr, 10);
            g_trace_end = strtoll(argv[++i], nullptr, 10);
            g_trace_file = fopen(argv[++i], "w");
        }
        else if (!strcmp(argv[i], "--dump-at") && i + 2 < argc) {
            g_dump_frame = strtoll(argv[++i], nullptr, 10);
            g_dump_path = argv[++i];
        }
        else if (!strcmp(argv[i], "--watch-value") && i + 1 < argc) g_watch_value = strtoul(argv[++i], nullptr, 16);
        else if (!strcmp(argv[i], "--watch-addr") && i + 1 < argc) g_watch_addr = strtoul(argv[++i], nullptr, 16) & 0x1FFFFC;
    }
    // the cheats keep their own Memory Cards; 60 fps races change nothing in the game, so they share the real ones
    if (simulation_credits_enabled || arcade_manufacturers_enabled || arcade_timescale_enabled)
        g_data_dir = "practice";
    if (g_data_dir == "practice") {
        std::error_code error;
        std::filesystem::create_directories(g_data_dir, error);
        if (error || !std::filesystem::is_directory(g_data_dir)) {
            LOGE("Cannot open practice Memory Card directory");
            return 1;
        }
        LOGI("Using separate practice Memory Cards");
    }
    if (!cd_open(disc)) {
        fprintf(stderr, "cannot open disc image %s\n", disc.c_str());
        return 1;
    }

    const std::string boot_serial = disc_boot_name();
    const int pal_code = pal_disc_code(boot_serial);
    pal_disc = pal_code != 0;
    if (pal_disc) {
        gt2_boot = pal_code != 20;
        g_hooks_on = 0;
        gt60_enabled = 0;
        arcade_timescale_enabled = 0;
        arcade_manufacturers_enabled = false;
        simulation_credits_enabled = false;
        g_clock_multiplier = 1;
        LOGI("PAL disc: 50 Hz, regional patches disabled");
    }

    // controllers keep working when the window is not focused
    SDL_SetHint(SDL_HINT_JOYSTICK_ALLOW_BACKGROUND_EVENTS, "1");
    // phones: don't expose the accelerometer as a joystick (tilting would press the D-pad)
    SDL_SetHint(SDL_HINT_ACCELEROMETER_AS_JOYSTICK, "0");
    if (SDL_Init(SDL_INIT_VIDEO | SDL_INIT_AUDIO | SDL_INIT_GAMECONTROLLER) != 0) {
        fprintf(stderr, "SDL_Init: %s\n", SDL_GetError());
        return 1;
    }
    int ndisp = SDL_GetNumVideoDisplays();
    for (int d = 0; d < ndisp; d++) {
        SDL_Rect r;
        SDL_GetDisplayBounds(d, &r);
        LOGI("display %d: %dx%d at %d,%d%s", d, r.w, r.h, r.x, r.y, d == display_index ? " (used)" : "");
    }
    int disp = display_index >= 0 && display_index < ndisp ? display_index : 0;
#ifdef __ANDROID__
    SDL_SetHint(SDL_HINT_ORIENTATIONS, "LandscapeLeft LandscapeRight");
    window = SDL_CreateWindow("Gran Turismo (static recomp)", SDL_WINDOWPOS_CENTERED, SDL_WINDOWPOS_CENTERED, 1280, 960,
                              SDL_WINDOW_FULLSCREEN | SDL_WINDOW_ALLOW_HIGHDPI);
#else
    window = SDL_CreateWindow("Gran Turismo (static recomp)", SDL_WINDOWPOS_CENTERED_DISPLAY(disp),
                              SDL_WINDOWPOS_CENTERED_DISPLAY(disp), 1280, 960, SDL_WINDOW_RESIZABLE | SDL_WINDOW_ALLOW_HIGHDPI
                              | (start_fullscreen ? SDL_WINDOW_FULLSCREEN_DESKTOP : 0)
                              #ifdef _WIN32
                              | (launcher_host ? SDL_WINDOW_HIDDEN : 0)
#endif
                              );
#endif
    if (!window) return 1;
    if (start_fullscreen) SDL_ShowCursor(SDL_DISABLE);
    // the GPU filters are compiled by the renderer when it is created
    const bool want_post = output_filter == OutputFilter::Cas || output_filter == OutputFilter::Fsr || output_filter == OutputFilter::Crt;
    if (want_post || gpu_aa_requested || bloom_requested || !lut_requested.empty())
        SDL_setenv("GT_GPU_POST", "1", 1);
    if (preferred_renderer) {
        for (int i = 0; i < SDL_GetNumRenderDrivers(); ++i) {
            SDL_RendererInfo candidate{};
            if (SDL_GetRenderDriverInfo(i, &candidate) == 0 && !strcmp(candidate.name, preferred_renderer)) {
                renderer = SDL_CreateRenderer(window, i, 0);
                break;
            }
        }
        if (!renderer && SDL_getenv("GT_REQUIRE_VIDEO_BACKEND")) {
            LOGE("requested video driver %s failed: %s", preferred_renderer, SDL_GetError());
            return 1;
        }
        if (!renderer) LOGW("requested video driver %s unavailable; trying automatic selection", preferred_renderer);
    }
    if (!renderer) renderer = SDL_CreateRenderer(window, -1, SDL_RENDERER_ACCELERATED);
    if (!renderer) renderer = SDL_CreateRenderer(window, -1, SDL_RENDERER_SOFTWARE);
    if (!renderer) {
        LOGE("cannot create a video renderer: %s", SDL_GetError());
        return 1;
    }
    if (presentation_vsync) {
        if (SDL_RenderSetVSync(renderer, 1) < 0) LOGW("VSync unavailable: %s", SDL_GetError());
        else LOGI("Presentation VSync enabled");
    }
    if (SDL_getenv("GT_GPU_POST")) {
        const char* ready = SDL_GetHint("GT_GPU_POST_READY");
        const char* error = SDL_GetHint("GT_GPU_POST_ERROR");
        const std::string available = ready ? std::string(",") + ready + "," : std::string();
        const auto has = [&](const char* name) { return available.find(std::string(",") + name + ",") != std::string::npos; };
        const char* wanted = output_filter == OutputFilter::Fsr ? "fsr"
            : output_filter == OutputFilter::Crt ? "crt"
            : cas_strength <= 20 ? "cas15" : cas_strength <= 32 ? "cas25" : "cas40";
        if (want_post && has(wanted)) gpu_post_shader = wanted;
        SDL_RendererInfo info{};
        SDL_GetRendererInfo(renderer, &info);
        if (gpu_aa_requested && aa_smaa_requested) {
            aa_smaa = has("smaa_e") && has("smaa_w") && has("smaa_b");
            if (aa_smaa) LOGI("GPU anti-aliasing: SMAA 1x (high) on %s", info.name);
            else LOGW("SMAA unavailable on %s%s%s; using FXAA", info.name, error ? ": " : "", error ? error : "");
        }
        if (bloom_requested) {
            bloom_level = has("bloom_d1") && has("bloom_d2") && has("bloom_h") && has("bloom_v") && has("grade_b") ? bloom_requested : 0;
            if (bloom_level) LOGI("light bloom: %s", bloom_level == 1 ? "light" : "medium");
            else LOGW("light bloom unavailable on %s", info.name);
        }
        if (!lut_requested.empty()) {
            std::vector<unsigned char> lut;
            if (has("grade_l") && has("grade_bl") && build_color_lut(lut)) {
#ifdef _WIN32
                GT_SDL_SetColorLut(lut.data());
                lut_on = true;
#endif
            }
            if (lut_on) LOGI("color LUT: %s", lut_requested.c_str());
            else LOGW("color LUT %s unavailable", lut_requested.c_str());
        }
        // (a slow 8x remembered from the processor does not apply when the graphics card may draw)
        if (user_scale >= 8 && !renderer_request && (perf_step = perf_load()) > 0) {
            if (perf_step == 2) {
                user_scale = 4;
                LOGI("8x was too slow here before: starting at 4x (delete perf-8x.txt to try 8x again)");
            } else if (aa_smaa || bloom_level) {
                aa_smaa = false;
                bloom_level = 0;
                LOGI("8x was too slow here with SMAA/light bloom: starting 8x with FXAA and no bloom");
            }
        }
        if (gpu_aa_requested) {
            gpu_aa = has("aa");
            if (gpu_aa && aa_smaa) {}
            else if (gpu_aa) LOGI("GPU anti-aliasing: FXAA on %s", info.name);
            else LOGW("GPU anti-aliasing unavailable on %s%s%s", info.name, error ? ": " : "", error ? error : "");
        }
        if (!want_post) {}
        else if (gpu_post_shader) LOGI("GPU filter: %s on %s", gpu_post_shader, info.name);
        else {
            LOGW("GPU filter %s unavailable on %s%s%s; %s", wanted, info.name, error ? ": " : "", error ? error : "",
                 output_filter == OutputFilter::Cas ? "using the CPU CAS" : "using bilinear");
            if (output_filter != OutputFilter::Cas) output_filter = OutputFilter::Linear;
        }
    }
    LOGI("PGXP perspective: textures %s, colors %s", perspective_textures ? "on" : "off",
        perspective_colors ? "on" : "off");
    load_overlay_textures();
    SDL_RendererInfo driver{};
    if (SDL_GetRendererInfo(renderer, &driver) == 0)
        LOGI("video presentation: %s", SDL_getenv("GT_DXVK_D3D11") ? "Vulkan via DXVK" : driver.name);
    LOGI("video filters: CAS %s (%d), downsample %s, polygons %s, sprites %s",
         output_filter == OutputFilter::Cas ? "on" : "off", cas_strength, downsample_output ? "on" : "off",
         linear_polygon_textures ? texture_filter_name : "nearest", linear_sprite_textures ? texture_filter_name : "nearest");
    LOGI("color: %s, grading %s", gpu_true_color() ? "24-bit true color" : "15-bit", color_grade_name);
    LOGI("2d smoothing %s, texture levels %s", smooth_hud ? "on" : "off", texture_lod_on ? "on" : "off");
    // SDL may recreate its native window while selecting a video driver.
#ifdef _WIN32
    if (launcher_host) {
        if (!attach_to_launcher()) return 1;
        SDL_SetWindowsMessageHook(launcher_command, nullptr);
        SDL_ShowWindow(window);
    } else
#endif
    if (!exit_after_frames) {  // scripted test runs leave the keyboard focus alone
        SDL_RaiseWindow(window);
        SDL_SetWindowInputFocus(window);
    }


    SDL_AudioSpec want{}, have{};
    want.freq = 44100;
    want.format = AUDIO_S16SYS;
    want.channels = 2;
    want.samples = 1024;
    audio_dev = SDL_OpenAudioDevice(nullptr, 0, &want, &have, 0);
    if (audio_dev) {
        SDL_PauseAudioDevice(audio_dev, 0);
        LOGI("audio: default device via %s, %d Hz", SDL_GetCurrentAudioDriver(), have.freq);
    } else {
        LOGW("audio: cannot open device: %s", SDL_GetError());
    }
    for (int i = 0; i < SDL_NumJoysticks(); i++) open_device(i);

    hw_init();
    cpu_init();
    gpu_init();
#if defined(__i386__) || defined(__arm__)
    if (user_scale > 4 && !renderer_request) user_scale = 4;  // 32-bit: 8x needs more memory than the address space allows
#endif
    bool drawing_noted = false;
    std::string avoid_adapter;
    {
        const std::string card = gpu_video_adapter(renderer);
        if (!card.empty()) LOGI("graphics card: %s", card.c_str());
    }
    if (renderer_request == 1) {
        // the launcher's "automatic" leaves alone the graphics card that crashed the game before,
        // at that scale or above (another card, or a lower scale, is still tried)
        if (FILE* f = fopen("gpu-failed.txt", "r")) {
            char line[256];
            std::string card;
            int failed_scale = 0;
            while (fgets(line, sizeof line, f)) {
                std::string text(line);
                while (!text.empty() && (text.back() == '\n' || text.back() == '\r')) text.pop_back();
                if (!text.compare(0, 8, "adapter=")) card = text.substr(8);
                else if (!text.compare(0, 6, "scale=")) failed_scale = atoi(text.c_str() + 6);
            }
            fclose(f);
            if (card.empty()) {  // written by an older version: no details
                renderer_request = 0;
                drawing_noted = true;
                gpu_start_failure = "blocked";
                LOGW("drawing: processor (the graphics card failed in an earlier session: gpu-failed.txt)");
            } else if (user_scale >= failed_scale) {
                avoid_adapter = card;
            }
        }
    }
    if (renderer_request) {
        std::string why;
        if (gpu_hw_start(renderer, renderer_request, avoid_adapter, why)) {
            started_with_gpu = true;
            LOGI("drawing: graphics card (%s)", gpu_hw_adapter());
            // what the speed check settled on for this card in an earlier session
            const GpuPerf p = gpu_perf_load();
            if (p.adapter == gpu_hw_adapter()) {
                if (p.scale > 0 && p.scale < user_scale) {
                    LOGI("this graphics card was too slow at %dx before: starting at %dx (perf-gpu.txt)", user_scale, p.scale);
                    user_scale = p.scale;
                }
                if (p.light && (aa_smaa || bloom_level)) {
                    LOGI("this graphics card was too slow with SMAA and light bloom before: starting without them");
                    aa_smaa = false;
                    bloom_level = 0;
                }
            }
        } else {
            // (the launcher shows "blocked" as: the card was turned off after an earlier failure)
            gpu_start_failure = why.find("gpu-failed.txt") != std::string::npos ? "blocked" : why;
            LOGW("drawing on the graphics card unavailable: %s; the processor draws", why.c_str());
#if defined(__i386__) || defined(__arm__)
            if (user_scale > 4) user_scale = 4;
#endif
        }
    } else if (!drawing_noted) {
        LOGI("drawing: processor");
    }
    gpu_set_scale(user_scale);
    spu_init();
    cd_init();
    sio_init();
    mdec_init();
    bios_init();
    // one engine for GT1 and both GT2 discs: a disc that is not the recompiled GT1 runs on the
    // interpreter, and the GT1-only changes (km/h, 60 fps races, arcade tweaks) stay off for it
    if (!pal_disc && !gt2_boot && !disc_is_recompiled()) gt2_boot = true;
    if (gt2_boot) {
        // the recompiled GT2 code is switched on at boot when the disc matches (bios.cpp);
        // otherwise everything runs on the interpreter
        // km/h and 60 fps races come from the GT2 codes (gt2_patches.cpp); the GT1 hooks stay off.
        // gt60_enabled stays on for GT2 too: it doubles the CPU clock and drives the speed check.
        gt2_kmh = g_hooks_on != 0;
        gt2_sixty = gt60_enabled != 0;
        // GT2's races need more than GT1's 2x to draw every one of the 60 frames
        g_clock_multiplier = pal_disc ? 1 : 3;
        if (const char* clock = getenv("GT_CLOCK")) g_clock_multiplier = std::max(1, atoi(clock));
        g_hooks_on = 0;
        arcade_timescale_enabled = 0;
        arcade_manufacturers_enabled = false;
        simulation_credits_enabled = false;
        LOGI("game: Gran Turismo 2");
        gt2_patches_start(boot_serial);
    }
#ifdef GT_ACHIEVEMENTS
    ra_init();
#endif
    bios_flush_cards();
#ifdef _WIN32
    char exe_path[MAX_PATH];
    GetModuleFileNameA(nullptr, exe_path, sizeof exe_path);
    state_init(exe_path);
#else
    state_init(nullptr);
#endif
    if (load_at_start) state_request_load(load_at_start);  // handled at the first vblank
    // the game runs on a fixed-address stack so save states can capture it (state.cpp)
    state_run([] { bios_boot(&g_cpu); });
    bool saved = bios_flush_cards();
    SDL_Quit();
    return saved ? 0 : 74;
}
