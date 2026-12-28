#define COBJMACROS
#define INITGUID
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_3.h>
#include <d2d1.h>
#include <math.h>

#define CHECK(expr) do { HRESULT result = (expr); if (FAILED(result)) return result; } while (0)
#define RELEASE(obj) do { if (obj) { IUnknown_Release((IUnknown *)(obj)); (obj) = NULL; } } while (0)

#include "video_bridge.h"

struct Presenter {
    HWND window;
    ID3D11Device *device;
    IDXGIFactory2 *factory;
    IDXGISwapChain1 *chain;
    IDXGISwapChain2 *queue;
    HANDLE available;
    ID2D1Factory *drawing;
    ID2D1RenderTarget *target;
    ID2D1Bitmap *source;
    UINT width, height, source_width, source_height;
};

static void release_target(Presenter *p)
{
    RELEASE(p->source);
    RELEASE(p->target);
}

__declspec(dllexport) void presenter_close(Presenter *p)
{
    if (!p) return;
    release_target(p);
    RELEASE(p->drawing);
    if (p->available) CloseHandle(p->available);
    RELEASE(p->queue);
    RELEASE(p->chain);
    RELEASE(p->factory);
    RELEASE(p->device);
    free(p);
}

// The caller owns the partially initialized presenter even on failure.
__declspec(dllexport) HRESULT presenter_open(HWND window, Presenter **out)
{
    Presenter *p = *out = calloc(1, sizeof(Presenter));
    if (!p) return E_OUTOFMEMORY;
    p->window = window;
    CHECK(D3D11CreateDevice(NULL, D3D_DRIVER_TYPE_HARDWARE, NULL, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
        NULL, 0, D3D11_SDK_VERSION, &p->device, NULL, NULL));
    CHECK(CreateDXGIFactory1(&IID_IDXGIFactory2, (void **)&p->factory));
    DXGI_SWAP_CHAIN_DESC1 desc = {
        .Width = 1, .Height = 1, .Format = DXGI_FORMAT_B8G8R8A8_UNORM,
        .SampleDesc = {1, 0}, .BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT,
        .BufferCount = 2, .Scaling = DXGI_SCALING_STRETCH,
        .SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD, .AlphaMode = DXGI_ALPHA_MODE_IGNORE,
        .Flags = DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT
    };
    CHECK(IDXGIFactory2_CreateSwapChainForHwnd(p->factory, (IUnknown *)p->device,
        window, &desc, NULL, NULL, &p->chain));
    IDXGIFactory2_MakeWindowAssociation(p->factory, window, DXGI_MWA_NO_ALT_ENTER);
    CHECK(IDXGISwapChain1_QueryInterface(p->chain, &IID_IDXGISwapChain2, (void **)&p->queue));
    CHECK(IDXGISwapChain2_SetMaximumFrameLatency(p->queue, 1));
    p->available = IDXGISwapChain2_GetFrameLatencyWaitableObject(p->queue);
    if (!p->available) return E_FAIL;
    return D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED, &IID_ID2D1Factory, NULL, (void **)&p->drawing);
}

__declspec(dllexport) HRESULT presenter_wait(Presenter *p)
{
    DWORD result = WaitForSingleObject(p->available, 100);
    return result == WAIT_OBJECT_0 ? S_OK : result == WAIT_TIMEOUT ? S_FALSE : E_FAIL;
}

static const D2D1_PIXEL_FORMAT format = {DXGI_FORMAT_B8G8R8A8_UNORM, D2D1_ALPHA_MODE_IGNORE};

static HRESULT resize(Presenter *p, UINT width, UINT height)
{
    release_target(p);
    CHECK(IDXGISwapChain1_ResizeBuffers(p->chain, 0, width, height, DXGI_FORMAT_UNKNOWN,
        DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT));
    IDXGISurface *surface = NULL;
    CHECK(IDXGISwapChain1_GetBuffer(p->chain, 0, &IID_IDXGISurface, (void **)&surface));
    D2D1_RENDER_TARGET_PROPERTIES props = {.pixelFormat = format, .dpiX = 96, .dpiY = 96};
    HRESULT result = ID2D1Factory_CreateDxgiSurfaceRenderTarget(p->drawing, surface, &props, &p->target);
    RELEASE(surface);
    p->width = width;
    p->height = height;
    return result;
}

__declspec(dllexport) HRESULT presenter_draw(Presenter *p, const UINT *pixels, UINT w, UINT h,
    int rotation, double aspect, UINT *displayed)
{
    RECT rect;
    if (!GetClientRect(p->window, &rect)) return E_HANDLE;
    UINT width = max(1, rect.right), height = max(1, rect.bottom);
    if (width != p->width || height != p->height)
        CHECK(resize(p, width, height));
    if (!p->source || w != p->source_width || h != p->source_height) {
        RELEASE(p->source);
        D2D1_BITMAP_PROPERTIES props = {format, 96, 96};
        D2D1_SIZE_U size = {w, h};
        CHECK(ID2D1RenderTarget_CreateBitmap(p->target, size, NULL, 0, &props, &p->source));
        p->source_width = w;
        p->source_height = h;
    }
    CHECK(ID2D1Bitmap_CopyFromMemory(p->source, NULL, pixels, w * sizeof(UINT)));

    // Libretro rotation is counterclockwise. Fit before applying the quarter turn.
    float x = rotation & 1 ? height : width, y = rotation & 1 ? width : height;
    float dh = round(fmin(y, x / aspect)), dw = round(fmin(x, y * aspect));
    static const float cosine[] = {1, 0, -1, 0}, sine[] = {0, -1, 0, 1};
    float c = cosine[rotation & 3], s = sine[rotation & 3];
    D2D1_MATRIX_3X2_F transform = {.m11 = c, .m12 = s, .m21 = -s, .m22 = c,
        .dx = floorf((width - c * dw + s * dh) / 2), .dy = floorf((height - s * dw - c * dh) / 2)};
    D2D1_RECT_F dest = {0, 0, dw, dh};
    D2D1_COLOR_F black = {0, 0, 0, 1};
    ID2D1RenderTarget_BeginDraw(p->target);
    ID2D1RenderTarget_Clear(p->target, &black);
    ID2D1RenderTarget_SetTransform(p->target, &transform);
    ID2D1RenderTarget_DrawBitmap(p->target, p->source, &dest, 1,
        D2D1_BITMAP_INTERPOLATION_MODE_NEAREST_NEIGHBOR, NULL);
    CHECK(ID2D1RenderTarget_EndDraw(p->target, NULL, NULL));
    HRESULT result = IDXGISwapChain1_Present(p->chain, 1, 0);
    DXGI_FRAME_STATISTICS stats;
    *displayed = SUCCEEDED(IDXGISwapChain1_GetFrameStatistics(p->chain, &stats)) ? stats.PresentCount : 0;
    return result;
}
