#include "fc_host.h"
#include "arcade_host.h"
#include "video_bridge.h"

#define EXPORT __declspec(dllexport)

typedef struct {
    uint32_t width;
    uint32_t height;
    uint32_t audio_capacity;
    uint32_t pixel_capacity;
    double fps;
    double sample_rate;
    double aspect_ratio;
} rewind_video_info;

static enum { CORE_NONE, CORE_FC, CORE_ARCADE } active_core;

uint32_t rewind_pixel_capacity(void) {
    if (active_core == CORE_FC) return FC_WIDTH * FC_HEIGHT;
    if (active_core == CORE_ARCADE) return ARCADE_MAX_SIDE * ARCADE_MAX_SIDE;
    return 0;
}

EXPORT int rewind_open(const void *rom, size_t size, rewind_video_info *info) {
    struct retro_system_av_info av;
    if (active_core || !fc_open(rom, size, &av)) return 0;
    retro_set_controller_port_device(1, RETRO_DEVICE_JOYPAD);
    active_core = CORE_FC;
    *info = (rewind_video_info){
        FC_WIDTH, FC_HEIGHT, FC_AUDIO_CAPACITY, rewind_pixel_capacity(),
        av.timing.fps, av.timing.sample_rate, av.geometry.aspect_ratio,
    };
    return 1;
}

EXPORT int rewind_open_arcade(const wchar_t *library, const char *rom, const char *system,
    const char *saves, rewind_video_info *info) {
    struct retro_system_av_info av;
    if (active_core || !arcade_open(library, rom, system, saves, &av)) return 0;
    if (!av.geometry.base_width || av.geometry.base_width > ARCADE_MAX_SIDE ||
        !av.geometry.base_height || av.geometry.base_height > ARCADE_MAX_SIDE ||
        !(av.timing.fps > 0 && av.timing.fps <= 1000) ||
        !(av.timing.sample_rate > 0 && av.timing.sample_rate <= 192000)) {
        arcade_close();
        return 0;
    }
    active_core = CORE_ARCADE;
    *info = (rewind_video_info){
        av.geometry.base_width, av.geometry.base_height, ARCADE_AUDIO_CAPACITY,
        rewind_pixel_capacity(),
        av.timing.fps, av.timing.sample_rate, av.geometry.aspect_ratio,
    };
    return 1;
}

EXPORT void rewind_close(void) {
    if (active_core == CORE_ARCADE) arcade_close();
    if (active_core == CORE_FC) fc_close();
    active_core = CORE_NONE;
}

EXPORT void rewind_set_netplay(int enabled) {
    arcade_set_netplay(enabled != 0);
}

EXPORT const char *rewind_arcade_error(void) {
    return arcade_error();
}

EXPORT size_t rewind_frame(uint16_t player1, uint16_t player2, uint32_t *bgra, int16_t *audio,
    rewind_frame_info *info) {
    *info = (rewind_frame_info){0};
    if (active_core == CORE_ARCADE) {
        size_t samples = arcade_frame(player1, player2, bgra, audio, &info->width, &info->height, &info->rotation);
        info->shutdown_requested = arcade_shutdown_requested();
        return samples;
    }
    if (active_core != CORE_FC) return 0;
    *info = (rewind_frame_info){.width = FC_WIDTH, .height = FC_HEIGHT};
    size_t samples = fc_frame_players(player1, player2, bgra, FC_WIDTH, audio);
    if (bgra) {
        for (size_t i = 0; i < FC_WIDTH * FC_HEIGHT; ++i) {
            uint32_t rgba = bgra[i];
            bgra[i] = (rgba & 0xff00ff00u) | ((rgba & 0xffu) << 16) | ((rgba >> 16) & 0xffu);
        }
    }
    return samples;
}

EXPORT size_t rewind_storage_size(int state) {
    if (active_core == CORE_ARCADE) return state ? arcade_state_size() : 0;
    return fc_storage_size(state != 0);
}

EXPORT int rewind_storage_read(int state, void *data, size_t size) {
    if (active_core == CORE_ARCADE) return state && size && arcade_state_read(data, size);
    return fc_storage_read(state != 0, data, size);
}

EXPORT int rewind_storage_write(int state, const void *data, size_t size) {
    if (active_core == CORE_ARCADE) return state && size && arcade_state_write(data, size);
    return fc_storage_write(state != 0, data, size);
}

EXPORT unsigned char *rewind_arcade_memory(unsigned id, size_t *size) {
    if (active_core != CORE_ARCADE) {
        if (size) *size = 0;
        return NULL;
    }
    void *data = arcade_memory_data(id);
    size_t bytes = data ? arcade_memory_size(id) : 0;
    if (size) *size = bytes;
    return data;
}

EXPORT int rewind_arcade_memory_write(unsigned id, size_t offset, const void *data, size_t size) {
    if (active_core != CORE_ARCADE || !data || !size) return 0;
    unsigned char *memory = arcade_memory_data(id);
    size_t capacity = memory ? arcade_memory_size(id) : 0;
    if (!memory || offset > capacity || size > capacity - offset) return 0;
    memcpy(memory + offset, data, size);
    return 1;
}

EXPORT int rewind_fc_set_cheats(const int32_t *writes, size_t count) {
    if (active_core != CORE_FC) return 0;
    return fc_set_cheats(writes, count);
}
