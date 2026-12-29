#pragma once
#include <stdint.h>
#include <stddef.h>
#include <windows.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef struct {
    uint32_t width, height, rotation, shutdown_requested;
} rewind_frame_info;

uint32_t rewind_pixel_capacity(void);
__declspec(dllexport) size_t rewind_frame(uint16_t player1, uint16_t player2,
    uint32_t *bgra, int16_t *audio, rewind_frame_info *info);

typedef struct Presenter Presenter;
HRESULT presenter_open(HWND window, Presenter **out);
HRESULT presenter_wait(Presenter *p);
HRESULT presenter_draw(Presenter *p, const UINT *pixels, UINT w, UINT h,
    int rotation, double aspect, int bilinear, UINT *displayed);
void presenter_close(Presenter *p);

#ifdef __cplusplus
}
#endif
