#include "arcade_host.h"
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdarg.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>

static HMODULE library;
static struct {
    unsigned (*api_version)(void);
    void (*init)(void);
    void (*deinit)(void);
    void (*set_environment)(retro_environment_t);
    void (*set_video_refresh)(retro_video_refresh_t);
    void (*set_audio_sample)(retro_audio_sample_t);
    void (*set_audio_sample_batch)(retro_audio_sample_batch_t);
    void (*set_input_poll)(retro_input_poll_t);
    void (*set_input_state)(retro_input_state_t);
    void (*set_controller_port_device)(unsigned, unsigned);
    void (*get_system_av_info)(struct retro_system_av_info *);
    bool (*load_game)(const struct retro_game_info *);
    void (*unload_game)(void);
    void (*run)(void);
    size_t (*serialize_size)(void);
    bool (*serialize)(void *, size_t);
    bool (*unserialize)(const void *, size_t);
    void *(*get_memory_data)(unsigned);
    size_t (*get_memory_size)(unsigned);
} core;

static bool initialized, loaded, shutdown_requested, netplay;
static char *rom_path, *system_path, *save_path;
static enum retro_pixel_format pixel_format;
static unsigned rotation;
static uint16_t inputs[2];
static uint32_t *frame;
static unsigned frame_width, frame_height;
static int16_t *sound;
static size_t sound_count;
static char startup_error[2048];

static void log_message(enum retro_log_level level, const char *format, ...) {
    if (level != RETRO_LOG_ERROR || loaded) return;
    size_t length = strlen(startup_error);
    if (length == sizeof(startup_error) - 1) return;
    va_list args;
    va_start(args, format);
    vsnprintf(startup_error + length, sizeof(startup_error) - length, format, args);
    va_end(args);
}

const char *arcade_error(void) {
    return startup_error;
}

bool arcade_shutdown_requested(void) {
    return shutdown_requested;
}

static char *copy_path(const char *path) {
    /* FBNeo copies directory strings into fixed-size path buffers. */
    const size_t capacity = 32768;
    size_t length = strlen(path);
    if (length >= capacity) return NULL;
    char *copy = calloc(capacity, 1);
    if (copy) memcpy(copy, path, length);
    return copy;
}

struct option {
    char *key;
    char *value;
    struct option *next;
};
static struct option *options;

static void clear_options(void) {
    while (options) {
        struct option *current = options;
        options = current->next;
        free(current->key);
        free(current->value);
        free(current);
    }
}

static bool set_option(const char *key, const char *value) {
    struct option *current = malloc(sizeof(*current));
    if (!current) return false;
    current->key = _strdup(key);
    current->value = _strdup(value);
    if (!current->key || !current->value) {
        free(current->key);
        free(current->value);
        free(current);
        return false;
    }
    current->next = options;
    options = current;
    return true;
}

static bool environment(unsigned command, void *data) {
    switch (command) {
        case RETRO_ENVIRONMENT_SET_PIXEL_FORMAT: {
            enum retro_pixel_format format = *(const enum retro_pixel_format *)data;
            if (format != RETRO_PIXEL_FORMAT_XRGB8888 && format != RETRO_PIXEL_FORMAT_RGB565 &&
                format != RETRO_PIXEL_FORMAT_0RGB1555) return false;
            pixel_format = format;
            return true;
        }
        case RETRO_ENVIRONMENT_GET_SYSTEM_DIRECTORY:
            *(const char **)data = system_path;
            return true;
        case RETRO_ENVIRONMENT_GET_SAVE_DIRECTORY:
            *(const char **)data = save_path;
            return true;
        case RETRO_ENVIRONMENT_GET_LOG_INTERFACE:
            ((struct retro_log_callback *)data)->log = log_message;
            return true;
        case RETRO_ENVIRONMENT_SHUTDOWN:
            shutdown_requested = true;
            return true;
        case RETRO_ENVIRONMENT_SET_ROTATION:
            rotation = *(const unsigned *)data & 3u;
            return true;
        case RETRO_ENVIRONMENT_GET_CAN_DUPE:
            *(bool *)data = true;
            return true;
        case RETRO_ENVIRONMENT_GET_INPUT_MAX_USERS:
            *(unsigned *)data = 2;
            return true;
        case RETRO_ENVIRONMENT_GET_INPUT_BITMASKS:
        case RETRO_ENVIRONMENT_SET_INPUT_DESCRIPTORS:
        case RETRO_ENVIRONMENT_SET_CONTROLLER_INFO:
        case RETRO_ENVIRONMENT_SET_GEOMETRY:
            return true;
        case RETRO_ENVIRONMENT_GET_CORE_OPTIONS_VERSION:
            *(unsigned *)data = 1;
            return true;
        case RETRO_ENVIRONMENT_SET_CORE_OPTIONS:
        case RETRO_ENVIRONMENT_SET_CORE_OPTIONS_INTL: {
            const struct retro_core_option_definition *definition =
                command == RETRO_ENVIRONMENT_SET_CORE_OPTIONS ? data :
                ((const struct retro_core_options_intl *)data)->us;
            if (!definition) return false;
            clear_options();
            for (; definition->key; ++definition) {
                const char *value = definition->default_value;
                if (!value) value = definition->values[0].value;
                if (value && !set_option(definition->key, value)) return false;
            }
            return true;
        }
        case RETRO_ENVIRONMENT_GET_VARIABLE: {
            struct retro_variable *variable = data;
            variable->value = NULL;
            for (const struct option *option = options; option; option = option->next) {
                if (strcmp(variable->key, option->key) == 0) {
                    variable->value = option->value;
                    return true;
                }
            }
            return false;
        }
        case RETRO_ENVIRONMENT_GET_VARIABLE_UPDATE:
            *(bool *)data = false;
            return true;
        case RETRO_ENVIRONMENT_GET_SAVESTATE_CONTEXT:
            if (data)
                *(int *)data = netplay ? RETRO_SAVESTATE_CONTEXT_ROLLBACK_NETPLAY
                                       : RETRO_SAVESTATE_CONTEXT_NORMAL;
            return true;
        default:
            return false;
    }
}

void arcade_set_netplay(bool enabled) {
    netplay = enabled;
}

/*
 * FBNeo seeds its RNG and emulated RTC from the host clock during
 * BurnDrvInit(). Its libretro deterministic mode only kicks in once the
 * frontend starts serializing, which is too late for the frame-0 state
 * comparison. Freeze the CRT clock the core sees for the whole netplay
 * session so both peers initialize identical RTC and RNG state.
 */
static const long long NetplayEpoch = 1527811200LL; /* 2018-06-01 00:00:00 UTC */

static long long netplay_time64(long long *result) {
    if (result) *result = NetplayEpoch;
    return NetplayEpoch;
}

static struct tm *netplay_localtime64(const long long *source) {
    static struct tm value;
    (void)source;
    memset(&value, 0, sizeof(value));
    value.tm_sec = 0;
    value.tm_min = 0;
    value.tm_hour = 0;
    value.tm_mday = 1;
    value.tm_mon = 5;
    value.tm_year = 118;
    value.tm_wday = 5;
    value.tm_yday = 151;
    value.tm_isdst = 0;
    return &value;
}

static void hook_import(HMODULE module, const char *import_name, void *replacement) {
    BYTE *base = (BYTE *)module;
    IMAGE_DOS_HEADER *dos = (IMAGE_DOS_HEADER *)base;
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return;
    IMAGE_NT_HEADERS *nt = (IMAGE_NT_HEADERS *)(base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE) return;
    IMAGE_DATA_DIRECTORY directory = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (!directory.VirtualAddress) return;
    IMAGE_IMPORT_DESCRIPTOR *descriptor = (IMAGE_IMPORT_DESCRIPTOR *)(base + directory.VirtualAddress);
    for (; descriptor->Name; ++descriptor) {
        IMAGE_THUNK_DATA *lookup = descriptor->OriginalFirstThunk
            ? (IMAGE_THUNK_DATA *)(base + descriptor->OriginalFirstThunk) : NULL;
        IMAGE_THUNK_DATA *thunk = (IMAGE_THUNK_DATA *)(base + descriptor->FirstThunk);
        for (; lookup && lookup->u1.AddressOfData; ++lookup, ++thunk) {
            if (IMAGE_SNAP_BY_ORDINAL(lookup->u1.Ordinal)) continue;
            IMAGE_IMPORT_BY_NAME *name = (IMAGE_IMPORT_BY_NAME *)(base + lookup->u1.AddressOfData);
            if (strcmp((const char *)name->Name, import_name) != 0) continue;
            void *current = (void *)thunk->u1.Function;
            if (current == replacement) continue;
            DWORD protection;
            if (VirtualProtect(&thunk->u1.Function, sizeof(void *), PAGE_READWRITE, &protection)) {
                thunk->u1.Function = (ULONG_PTR)replacement;
                VirtualProtect(&thunk->u1.Function, sizeof(void *), protection, &protection);
            }
        }
    }
}

static void install_netplay_clock(HMODULE module) {
    hook_import(module, "_time64", (void *)netplay_time64);
    hook_import(module, "time", (void *)netplay_time64);
    hook_import(module, "_localtime64", (void *)netplay_localtime64);
    hook_import(module, "localtime", (void *)netplay_localtime64);
}

static void video(const void *data, unsigned width, unsigned height, size_t pitch) {
    if (!data || !width || !height || width > ARCADE_MAX_SIDE || height > ARCADE_MAX_SIDE)
        return;
    frame_width = width;
    frame_height = height;
    for (unsigned y = 0; y < height; ++y) {
        const uint8_t *row = (const uint8_t *)data + pitch * y;
        uint32_t *output = frame + width * y;
        for (unsigned x = 0; x < width; ++x) {
            if (pixel_format == RETRO_PIXEL_FORMAT_XRGB8888) {
                output[x] = ((const uint32_t *)row)[x] | 0xff000000u;
            } else {
                uint16_t color = ((const uint16_t *)row)[x];
                bool rgb565 = pixel_format == RETRO_PIXEL_FORMAT_RGB565;
                uint32_t r = ((color >> (rgb565 ? 11 : 10)) & 31u) * 255u / 31u;
                uint32_t g = ((color >> 5) & (rgb565 ? 63u : 31u)) * 255u / (rgb565 ? 63u : 31u);
                uint32_t b = (color & 31u) * 255u / 31u;
                output[x] = 0xff000000u | (r << 16) | (g << 8) | b;
            }
        }
    }
}

static size_t audio_batch(const int16_t *data, size_t frames) {
    size_t available = (ARCADE_AUDIO_CAPACITY - sound_count) / 2;
    size_t accepted = frames < available ? frames : available;
    if (sound && accepted) {
        memcpy(sound + sound_count, data, accepted * 2 * sizeof(*data));
        sound_count += accepted * 2;
    }
    return frames;
}

static void audio_sample(int16_t left, int16_t right) {
    const int16_t stereo[] = { left, right };
    audio_batch(stereo, 1);
}

static void input_poll(void) {}

static int16_t input_state(unsigned port, unsigned device, unsigned index, unsigned id) {
    if (port >= 2 || index || device != RETRO_DEVICE_JOYPAD) return 0;
    if (id == RETRO_DEVICE_ID_JOYPAD_MASK) return (int16_t)inputs[port];
    return id < 16 && (inputs[port] & (1u << id)) != 0;
}

bool arcade_open(const wchar_t *dll, const char *rom, const char *system, const char *saves,
    struct retro_system_av_info *av) {
    if (library) return false;
    startup_error[0] = '\0';
    library = LoadLibraryExW(dll, NULL, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
    if (!library) {
        snprintf(startup_error, sizeof(startup_error), "LoadLibraryExW: Windows error %lu.", GetLastError());
        return false;
    }
    if (netplay)
        install_netplay_clock(library);

#define LOAD(name) do { \
        core.name = (__typeof__(core.name))GetProcAddress(library, "retro_" #name); \
        if (!core.name) { \
            snprintf(startup_error, sizeof(startup_error), "Missing Libretro entry point retro_%s.", #name); \
            goto failed; \
        } \
    } while (0)
    LOAD(api_version);
    LOAD(init);
    LOAD(deinit);
    LOAD(set_environment);
    LOAD(set_video_refresh);
    LOAD(set_audio_sample);
    LOAD(set_audio_sample_batch);
    LOAD(set_input_poll);
    LOAD(set_input_state);
    LOAD(set_controller_port_device);
    LOAD(get_system_av_info);
    LOAD(load_game);
    LOAD(unload_game);
    LOAD(run);
    LOAD(serialize_size);
    LOAD(serialize);
    LOAD(unserialize);
    LOAD(get_memory_data);
    LOAD(get_memory_size);
#undef LOAD
    if (core.api_version() != RETRO_API_VERSION) goto failed;

    rom_path = copy_path(rom);
    system_path = copy_path(system);
    save_path = copy_path(saves);
    frame = calloc(ARCADE_MAX_SIDE * ARCADE_MAX_SIDE, sizeof(*frame));
    if (!rom_path || !system_path || !save_path || !frame) goto failed;

    pixel_format = RETRO_PIXEL_FORMAT_0RGB1555;
    core.set_environment(environment);
    core.set_video_refresh(video);
    core.set_audio_sample(audio_sample);
    core.set_audio_sample_batch(audio_batch);
    core.set_input_poll(input_poll);
    core.set_input_state(input_state);
    core.init();
    initialized = true;

    const struct retro_game_info content = {.path = rom_path};
    if (!core.load_game(&content)) goto failed;
    loaded = true;
    if (startup_error[0] && !core.serialize_size()) goto failed;
    core.set_controller_port_device(0, RETRO_DEVICE_JOYPAD);
    core.set_controller_port_device(1, RETRO_DEVICE_JOYPAD);
    core.get_system_av_info(av);
    return true;

failed:
    arcade_close();
    return false;
}

void arcade_close(void) {
    if (loaded) core.unload_game();
    if (initialized) core.deinit();
    if (library) FreeLibrary(library);
    library = NULL;
    loaded = initialized = shutdown_requested = false;
    clear_options();
    free(rom_path);
    free(system_path);
    free(save_path);
    free(frame);
    rom_path = system_path = save_path = NULL;
    frame = NULL;
    frame_width = frame_height = rotation = 0;
    inputs[0] = inputs[1] = 0;
}

size_t arcade_frame(uint16_t player1, uint16_t player2, uint32_t *bgra, int16_t *audio,
    unsigned *width, unsigned *height, unsigned *turns) {
    inputs[0] = player1;
    inputs[1] = player2;
    sound = audio;
    sound_count = 0;
    core.run();
    sound = NULL;
    *width = frame_width;
    *height = frame_height;
    *turns = rotation;
    if (bgra) memcpy(bgra, frame, frame_width * frame_height * sizeof(*frame));
    return sound_count;
}

size_t arcade_state_size(void) {
    return core.serialize_size();
}

bool arcade_state_read(void *data, size_t size) {
    return core.serialize(data, size);
}

bool arcade_state_write(const void *data, size_t size) {
    return core.unserialize(data, size);
}

void *arcade_memory_data(unsigned id) {
    return core.get_memory_data ? core.get_memory_data(id) : NULL;
}

size_t arcade_memory_size(unsigned id) {
    return core.get_memory_size ? core.get_memory_size(id) : 0;
}
