#ifndef FC_HOST_H
#define FC_HOST_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>
#include "libretro.h"

enum {
    FC_WIDTH = 256, FC_HEIGHT = 240, FC_AUDIO_CAPACITY = 4096,
    FC_WORK_RAM_BYTES = 0x800, FC_CART_RAM_BYTES = 0x2000,
    FC_MAX_CHEAT_WRITES = FC_WORK_RAM_BYTES + FC_CART_RAM_BYTES,
};

#ifdef __cplusplus
extern "C" {
#endif

#ifdef __ANDROID__
void fc_set_region(int region);
#endif
bool fc_open(const void *rom, size_t size, struct retro_system_av_info *av);
void fc_close(void);
/* Each write packs the EmuCheat RAM offset in the upper bits and the byte in the low 8 bits. */
bool fc_set_cheats(const int32_t *writes, size_t count);
size_t fc_frame(uint16_t buttons, uint32_t *rgba, size_t stride, int16_t *audio);
size_t fc_frame_players(uint16_t player1, uint16_t player2, uint32_t *rgba, size_t stride, int16_t *audio);
size_t fc_storage_size(bool state);
bool fc_storage_read(bool state, void *data, size_t size);
bool fc_storage_write(bool state, const void *data, size_t size);

#ifdef __cplusplus
}
#endif

#endif
