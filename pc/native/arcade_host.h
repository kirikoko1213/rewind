#ifndef ARCADE_HOST_H
#define ARCADE_HOST_H

#include "libretro.h"
#include <wchar.h>

enum { ARCADE_MAX_SIDE = 1024, ARCADE_AUDIO_CAPACITY = 16384 };

bool arcade_open(const wchar_t *library, const char *rom, const char *system, const char *saves,
    struct retro_system_av_info *av);
void arcade_close(void);
void arcade_set_netplay(bool enabled);
const char *arcade_error(void);
bool arcade_shutdown_requested(void);
size_t arcade_frame(uint16_t player1, uint16_t player2, uint32_t *bgra, int16_t *audio,
    unsigned *width, unsigned *height, unsigned *rotation);
size_t arcade_state_size(void);
bool arcade_state_read(void *data, size_t size);
bool arcade_state_write(const void *data, size_t size);
void *arcade_memory_data(unsigned id);
size_t arcade_memory_size(unsigned id);

#endif
