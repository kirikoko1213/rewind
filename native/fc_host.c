#include "fc_host.h"
#include <string.h>

static bool loaded;
#ifdef __ANDROID__
static const char *region_option = "Auto";

void fc_set_region(int region) {
    region_option = region == 1 ? "NTSC" : region == 2 ? "PAL" : "Auto";
}
#endif
static struct retro_game_info_ext game_info;
static enum retro_pixel_format pixel_format;
static uint16_t input_masks[2];
static uint32_t frame[FC_WIDTH * FC_HEIGHT];
static int16_t *audio_output;
static size_t audio_count;
static int32_t cheat_writes[FC_MAX_CHEAT_WRITES];
static size_t cheat_count;

static bool environment(unsigned cmd, void *data) {
    switch (cmd) {
        case RETRO_ENVIRONMENT_GET_GAME_INFO_EXT:
            *(const struct retro_game_info_ext **)data = &game_info;
            return game_info.data != NULL;
        case RETRO_ENVIRONMENT_SET_PIXEL_FORMAT:
            pixel_format = *(const enum retro_pixel_format *)data;
            return pixel_format == RETRO_PIXEL_FORMAT_XRGB8888 ||
                pixel_format == RETRO_PIXEL_FORMAT_RGB565 ||
                pixel_format == RETRO_PIXEL_FORMAT_0RGB1555;
        case RETRO_ENVIRONMENT_GET_INPUT_BITMASKS:
        case RETRO_ENVIRONMENT_SET_INPUT_DESCRIPTORS:
        case RETRO_ENVIRONMENT_SET_CONTROLLER_INFO:
            return true;
#ifdef __ANDROID__
        case RETRO_ENVIRONMENT_GET_VARIABLE: {
            struct retro_variable *variable = data;
            if (strcmp(variable->key, "fceumm_region") == 0) {
                variable->value = region_option;
                return true;
            }
            // FCEUmm starts on its first preset unless the frontend requests its declared default.
            variable->value = strcmp(variable->key, "fceumm_palette") == 0 ? "default" : NULL;
            return variable->value != NULL;
        }
#else
        case RETRO_ENVIRONMENT_GET_VARIABLE: {
            struct retro_variable *variable = data;
            if (strcmp(variable->key, "fceumm_turbo_enable") == 0)
                variable->value = "Both";
            else if (strcmp(variable->key, "fceumm_turbo_delay") == 0)
                variable->value = "3";
            else
                variable->value = NULL;
            return variable->value != NULL;
        }
#endif
        case RETRO_ENVIRONMENT_GET_VARIABLE_UPDATE:
            *(bool *)data = false;
            return true;
        default:
            return false;
    }
}

static void video(const void *pixels, unsigned width, unsigned height, size_t pitch) {
    if (!pixels || width > FC_WIDTH || height > FC_HEIGHT) return;
    for (unsigned y = 0; y < height; ++y) {
        const uint8_t *row = (const uint8_t *)pixels + y * pitch;
        for (unsigned x = 0; x < width; ++x) {
            uint32_t r, g, b;
            if (pixel_format == RETRO_PIXEL_FORMAT_XRGB8888) {
                uint32_t color = ((const uint32_t *)row)[x];
                r = (color >> 16) & 255;
                g = (color >> 8) & 255;
                b = color & 255;
            } else {
                uint16_t color = ((const uint16_t *)row)[x];
                bool rgb565 = pixel_format == RETRO_PIXEL_FORMAT_RGB565;
                r = ((color >> (rgb565 ? 11 : 10)) & 31) * 255 / 31;
                g = ((color >> 5) & (rgb565 ? 63 : 31)) * 255 / (rgb565 ? 63 : 31);
                b = (color & 31) * 255 / 31;
            }
            frame[y * FC_WIDTH + x] = 0xff000000u | (b << 16) | (g << 8) | r;
        }
    }
}

static size_t audio_batch(const int16_t *data, size_t frames) {
    if (!audio_output) return frames;
    size_t available = (FC_AUDIO_CAPACITY - audio_count) / 2;
    size_t accepted = frames < available ? frames : available;
    memcpy(audio_output + audio_count, data, accepted * 2 * sizeof(*data));
    audio_count += accepted * 2;
    return frames;
}

static void audio_sample(int16_t left, int16_t right) {
    int16_t stereo[] = {left, right};
    audio_batch(stereo, 1);
}

static void poll_input(void) {}

static int16_t read_input(unsigned port, unsigned device, unsigned index, unsigned id) {
    if (port >= 2 || index || device != RETRO_DEVICE_JOYPAD) return 0;
    if (id == RETRO_DEVICE_ID_JOYPAD_MASK) return (int16_t)input_masks[port];
    return id < 16 && (input_masks[port] & (1u << id)) != 0;
}

bool fc_open(const void *rom, size_t size, struct retro_system_av_info *av) {
    if (loaded || size < 16 || memcmp(rom, "NES\x1a", 4) != 0) return false;
    struct retro_game_info info = {.path = "cartridge.nes", .data = rom, .size = size};
    game_info = (struct retro_game_info_ext){
        .full_path = info.path,
        .name = "cartridge",
        .ext = "nes",
        .data = rom,
        .size = size,
    };
    pixel_format = RETRO_PIXEL_FORMAT_0RGB1555;
    memset(frame, 0, sizeof(frame));
    retro_set_environment(environment);
    retro_set_video_refresh(video);
    retro_set_audio_sample(audio_sample);
    retro_set_audio_sample_batch(audio_batch);
    retro_set_input_poll(poll_input);
    retro_set_input_state(read_input);
    retro_init();
    bool success = retro_load_game(&info);
    game_info.data = NULL;
    game_info.size = 0;
    if (!success) {
        retro_deinit();
        return false;
    }
    retro_set_controller_port_device(0, RETRO_DEVICE_JOYPAD);
    retro_get_system_av_info(av);
    loaded = true;
    return true;
}

void fc_close(void) {
    if (!loaded) return;
    cheat_count = 0;
    retro_unload_game();
    retro_deinit();
    loaded = false;
}

bool fc_set_cheats(const int32_t *writes, size_t count) {
    if (!loaded || count > FC_MAX_CHEAT_WRITES || (count && !writes)) return false;
    size_t work_size = retro_get_memory_size(RETRO_MEMORY_SYSTEM_RAM);
    size_t cart_size = retro_get_memory_size(RETRO_MEMORY_SAVE_RAM);
    for (size_t i = 0; i < count; ++i) {
        if (writes[i] < 0 || (writes[i] >> 8) >= FC_MAX_CHEAT_WRITES) return false;
        size_t offset = (size_t)(writes[i] >> 8);
        if (offset < FC_WORK_RAM_BYTES ? offset >= work_size : offset - FC_WORK_RAM_BYTES >= cart_size)
            return false;
    }
    if (count) memcpy(cheat_writes, writes, count * sizeof(*writes));
    cheat_count = count;
    return true;
}

static void apply_cheats(void) {
    if (!cheat_count) return;
    uint8_t *work = retro_get_memory_data(RETRO_MEMORY_SYSTEM_RAM);
    uint8_t *cart = retro_get_memory_data(RETRO_MEMORY_SAVE_RAM);
    size_t work_size = retro_get_memory_size(RETRO_MEMORY_SYSTEM_RAM);
    size_t cart_size = retro_get_memory_size(RETRO_MEMORY_SAVE_RAM);
    for (size_t i = 0; i < cheat_count; ++i) {
        uint32_t packed = (uint32_t)cheat_writes[i];
        size_t offset = packed >> 8;
        if (offset < FC_WORK_RAM_BYTES) {
            if (work && offset < work_size) work[offset] = (uint8_t)packed;
        } else {
            offset -= FC_WORK_RAM_BYTES;
            if (cart && offset < cart_size) cart[offset] = (uint8_t)packed;
        }
    }
}

size_t fc_frame(uint16_t buttons, uint32_t *rgba, size_t stride, int16_t *audio) {
    return fc_frame_players(buttons, 0, rgba, stride, audio);
}

size_t fc_frame_players(uint16_t player1, uint16_t player2, uint32_t *rgba, size_t stride, int16_t *audio) {
    if (!loaded) return 0;
    input_masks[0] = player1;
    input_masks[1] = player2;
    audio_output = audio;
    audio_count = 0;
    apply_cheats();
    retro_run();
    audio_output = NULL;
    if (rgba) {
        for (unsigned y = 0; y < FC_HEIGHT; ++y)
            memcpy(rgba + y * stride, frame + y * FC_WIDTH, FC_WIDTH * sizeof(*rgba));
    }
    return audio_count;
}

size_t fc_storage_size(bool state) {
    if (!loaded) return 0;
    return state ? retro_serialize_size() : retro_get_memory_size(RETRO_MEMORY_SAVE_RAM);
}

bool fc_storage_read(bool state, void *data, size_t size) {
    if (!size || size != fc_storage_size(state)) return false;
    if (state) return retro_serialize(data, size);
    const void *memory = retro_get_memory_data(RETRO_MEMORY_SAVE_RAM);
    if (!memory) return false;
    memcpy(data, memory, size);
    return true;
}

bool fc_storage_write(bool state, const void *data, size_t size) {
    if (!loaded || !size) return false;
    if (state) return retro_unserialize(data, size);
    if (size != fc_storage_size(false)) return false;
    void *memory = retro_get_memory_data(RETRO_MEMORY_SAVE_RAM);
    if (!memory) return false;
    memcpy(memory, data, size);
    return true;
}
