#define NOMINMAX
#include "video_bridge.h"
#include "xbrz/xbrz.h"
#include <algorithm>
#include <atomic>
#include <memory>
#include <mutex>
#include <thread>

namespace {
struct Handle {
    HANDLE value;
    explicit Handle(HANDLE h) : value(h) {}
    ~Handle() { if (value) CloseHandle(value); }
    Handle(const Handle&) = delete;
    Handle& operator=(const Handle&) = delete;
};

double counter()
{
    LARGE_INTEGER now;
    QueryPerformanceCounter(&now);
    return static_cast<double>(now.QuadPart);
}

class FrameClock {
    Handle timer{CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS)};
    double interval;
    double deadline = 0;
public:
    double frequency;

    explicit FrameClock(double fps)
    {
        LARGE_INTEGER rate;
        QueryPerformanceFrequency(&rate);
        frequency = static_cast<double>(rate.QuadPart);
        interval = frequency / fps;
        if (!timer.value) timer.value = CreateWaitableTimerW(nullptr, FALSE, nullptr);
    }

    void restart() { deadline = counter() + interval; }

    bool wait(HANDLE stop)
    {
        HANDLE events[] = {stop, timer.value};
        while (WaitForSingleObject(stop, 0) == WAIT_TIMEOUT) {
            double now = counter();
            if (now >= deadline) {
                // Keep fractional ticks for non-integer refresh rates. Limit catch-up after stalls.
                deadline = (now - deadline > 4 * interval ? now : deadline) + interval;
                return true;
            }
            LARGE_INTEGER due;
            due.QuadPart = -std::max<LONGLONG>(1, static_cast<LONGLONG>((deadline - now) * 1e7 / frequency));
            if (timer.value && SetWaitableTimer(timer.value, &due, 0, nullptr, nullptr, FALSE)) {
                if (WaitForMultipleObjects(2, events, FALSE, INFINITE) != WAIT_OBJECT_0 + 1)
                    return false;
            } else {
                SwitchToThread();
            }
        }
        return false;
    }
};

struct Frame {
    std::unique_ptr<uint32_t[]> pixels;
    rewind_frame_info info{};
    double aspect = 0;
};

struct Statistics {
    double submitted = 0, displayed = -1, worst = 0;
    UINT dropped = 0, samples = 0;
    HRESULT error = S_OK;
    int presented = 0;
};

class Pipeline {
    FrameClock clock;
    const double aspect;
    bool syncFirst;
    Handle stop{CreateEventW(nullptr, TRUE, FALSE, nullptr)};
    Handle first{CreateEventW(nullptr, TRUE, FALSE, nullptr)};
    Handle available{CreateEventW(nullptr, TRUE, FALSE, nullptr)};
    std::thread worker;
    std::mutex gate;
    Statistics stats;
    // Producer and consumer exclusively own their slots. Only the pending slot is shared.
    Frame writing, pending, drawing;
    std::unique_ptr<uint32_t[]> scaled;
    size_t scaledCapacity = 0;
    bool ready = false;

    // Only the active consumer (render worker or WPF) touches this scratch buffer.
    const uint32_t *output(rewind_frame_info &info, int mode)
    {
        info = drawing.info;
        if (mode != 2) return drawing.pixels.get();
        constexpr UINT factor = 3;
        const size_t count = size_t(info.width) * info.height * factor * factor;
        if (count > scaledCapacity) {
            auto buffer = new (std::nothrow) uint32_t[count];
            if (!buffer) return drawing.pixels.get();
            scaled.reset(buffer);
            scaledCapacity = count;
        }
        xbrz::scale(factor, drawing.pixels.get(), scaled.get(), info.width, info.height,
                    xbrz::ColorFormat::ARGB_UNBUFFERED);
        info.width *= factor;
        info.height *= factor;
        return scaled.get();
    }

    bool take()
    {
        std::lock_guard lock(gate);
        if (!ready) return false;
        std::swap(drawing, pending);
        ready = false;
        ResetEvent(available.value);
        return true;
    }

    HRESULT render(Presenter *device)
    {
        HANDLE events[] = {stop.value, available.value};
        double start = 0, last = 0, worst = 0;
        UINT baseline = 0, count = 0;
        while (WaitForMultipleObjects(2, events, FALSE, INFINITE) == WAIT_OBJECT_0 + 1) {
            HRESULT hr;
            do {
                if (WaitForSingleObject(stop.value, 0) == WAIT_OBJECT_0) return S_OK;
                hr = presenter_wait(device);
            } while (hr == S_FALSE);
            if (FAILED(hr)) return hr;
            if (!take()) continue;
            rewind_frame_info f;
            const int mode = filter.load(std::memory_order_relaxed);
            const auto pixels = output(f, mode);
            UINT displayed = 0;
            hr = presenter_draw(device, pixels, f.width, f.height, f.rotation,
                drawing.aspect, mode != 0, &displayed);
            if (FAILED(hr)) return hr;
            if (!last) SetEvent(first.value);
            if (hr != S_OK) continue;

            double now = counter() * 1000.0 / clock.frequency;
            if (!last) {
                start = last = now;
                baseline = displayed;
                std::lock_guard lock(gate);
                stats.presented = 1;
                continue;
            }
            worst = std::max(worst, now - last);
            last = now;
            ++count;
            double elapsed = now - start;
            if (elapsed < 1000) continue;
            std::lock_guard lock(gate);
            stats.submitted = count * 1000.0 / elapsed;
            stats.displayed = baseline && displayed >= baseline ? (displayed - baseline) * 1000.0 / elapsed : -1;
            stats.worst = worst;
            ++stats.samples;
            baseline = displayed;
            start = now;
            count = 0;
            worst = 0;
        }
        return S_OK;
    }

    void fail(HRESULT hr)
    {
        std::lock_guard lock(gate);
        stats.error = hr;
        SetEvent(first.value);
    }

public:
    Pipeline(UINT capacity, double fps, double ratio, bool sync)
        : clock(fps), aspect(ratio), syncFirst(sync)
    {
        if (!stop.value || !first.value || !available.value) throw std::bad_alloc();
        for (auto slot : {&writing, &pending, &drawing})
            slot->pixels.reset(new uint32_t[capacity]);
    }

    std::atomic<int> filter{2}; // 0 nearest, 1 bilinear, 2 xBRZ 3x

    void start(HWND window)
    {
        if (worker.joinable()) return;
        try {
            worker = std::thread([this, window] {
                Presenter *device = nullptr;
                HRESULT hr = presenter_open(window, &device);
                if (SUCCEEDED(hr)) hr = render(device);
                presenter_close(device);
                if (FAILED(hr)) fail(hr);
            });
        } catch (...) { fail(E_OUTOFMEMORY); }
    }

    void cancel() { SetEvent(stop.value); }
    ~Pipeline()
    {
        cancel();
        if (worker.joinable()) worker.join();
    }

    void restart() { clock.restart(); }
    bool wait() { return clock.wait(stop.value); }

    int step(uint16_t p1, uint16_t p2, int16_t *sound, bool present)
    {
        auto &f = writing.info;
        auto count = rewind_frame(p1, p2, present ? writing.pixels.get() : nullptr, sound, &f);
        if (f.shutdown_requested) return -1;
        if (!present || !f.width || !f.height) return static_cast<int>(count);
        writing.aspect = aspect > 0 ? ((f.rotation & 1) ? 1 / aspect : aspect)
                                   : static_cast<double>(f.width) / f.height;
        {
            std::lock_guard lock(gate);
            if (ready) ++stats.dropped;
            std::swap(writing, pending);
            ready = true;
            SetEvent(available.value);
        }
        if (syncFirst) {
            HANDLE events[] = {stop.value, first.value};
            WaitForMultipleObjects(2, events, FALSE, 1000);
            syncFirst = false;
            clock.restart();
        }
        return static_cast<int>(count);
    }

    Statistics snapshot()
    {
        std::lock_guard lock(gate);
        return stats;
    }

    // Only the WPF fallback calls this, after the GPU consumer has stopped.
    const uint32_t *read(rewind_frame_info *info, double *ratio)
    {
        if (!take()) return nullptr;
        *ratio = drawing.aspect;
        return output(*info, filter.load(std::memory_order_relaxed));
    }
};
}

#define API extern "C" __declspec(dllexport)
API Pipeline *pipeline_create(double fps, double aspect, int syncFirst)
{
    const auto capacity = rewind_pixel_capacity();
    if (!capacity || !(fps > 0 && fps <= 1000)) return nullptr;
    try { return new Pipeline(capacity, fps, aspect, syncFirst != 0); }
    catch (...) { return nullptr; }
}
API void pipeline_start(Pipeline *p, HWND window) { p->start(window); }
API void pipeline_set_filter(Pipeline *p, int mode) { p->filter.store(mode, std::memory_order_relaxed); }
API void pipeline_stop(Pipeline *p) { p->cancel(); }
API void pipeline_destroy(Pipeline *p) { delete p; }
API void pipeline_restart(Pipeline *p) { p->restart(); }
API int pipeline_wait(Pipeline *p) { return p->wait(); }
API int pipeline_step(Pipeline *p, uint16_t p1, uint16_t p2, int16_t *sound, int present)
{
    return p->step(p1, p2, sound, present != 0);
}
API void pipeline_stats(Pipeline *p, Statistics *out) { *out = p->snapshot(); }
API const uint32_t *pipeline_read(Pipeline *p, rewind_frame_info *info, double *aspect)
{
    return p->read(info, aspect);
}
