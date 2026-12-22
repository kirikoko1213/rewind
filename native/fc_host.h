#ifndef FC_HOST_H
#define FC_HOST_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>
#include "libretro.h"

enum { FC_WIDTH = 256, FC_HEIGHT = 240, FC_AUDIO_CAPACITY = 4096 };

#ifdef __cplusplus
extern "C" {
#endif

bool fc_open(const void *rom, size_t size, struct retro_system_av_info *av);
void fc_close(void);
size_t fc_frame(uint16_t buttons, uint32_t *rgba, size_t stride, int16_t *audio);
size_t fc_storage_size(bool state);
bool fc_storage_read(bool state, void *data, size_t size);
bool fc_storage_write(bool state, const void *data, size_t size);

#ifdef __cplusplus
}
#endif

#endif
