package dev.gamesimulation.fc

import android.graphics.Bitmap
import android.os.Handler
import android.os.HandlerThread
import android.view.SurfaceHolder

internal const val FrameWidth = 256
internal const val FrameHeight = 240

internal class FrameRenderer {
    private val thread = HandlerThread("FC video").apply { start() }
    private val handler = Handler(thread.looper)
    private val frames = List(3) {
        Bitmap.createBitmap(FrameWidth, FrameHeight, Bitmap.Config.ARGB_8888).apply { density = Bitmap.DENSITY_NONE }
    }
    private val lock = Any()
    private val render = Runnable { drawLatest() }
    private var surface: SurfaceHolder? = null
    private var latest: Bitmap? = null
    private var drawing: Bitmap? = null
    private var scheduled = false
    private var redraw = false

    fun initialFrame(): Bitmap = frames.first()

    fun present(frame: Bitmap): Bitmap = synchronized(lock) {
        latest = frame
        requestDraw()
        // Only the producer can write. The newest and currently drawing buffers stay read-only.
        frames.first { it !== frame && it !== drawing }
    }

    // Called by the producer, which also owns subsequent bitmap writes.
    fun lastFrame(): Bitmap? = synchronized(lock) { latest }

    fun attach(holder: SurfaceHolder) = synchronized(lock) {
        surface = holder
        requestDraw()
    }

    fun detach(holder: SurfaceHolder) = synchronized(lock) {
        if (surface === holder) surface = null
    }

    fun clear() = synchronized(lock) { latest = null }

    fun close() {
        synchronized(lock) {
            surface = null
            latest = null
            handler.removeCallbacks(render)
        }
        thread.quitSafely()
    }

    private fun requestDraw() {
        redraw = true
        if (!scheduled && surface != null && latest != null) {
            scheduled = handler.post(render)
        }
    }

    private fun drawLatest() {
        val (holder, frame) = synchronized(lock) {
            val target = surface
            val ready = latest
            if (target == null || ready == null) {
                scheduled = false
                return
            }
            redraw = false
            drawing = ready
            target to ready
        }
        try {
            val canvas = holder.lockCanvas() ?: return
            try {
                canvas.drawBitmap(frame, 0f, 0f, null)
            } finally {
                holder.unlockCanvasAndPost(canvas)
            }
        } catch (_: IllegalArgumentException) {
            // The window can be resized or destroyed during submission.
        } catch (_: IllegalStateException) {
            // The surface may already have been abandoned.
        } finally {
            synchronized(lock) {
                drawing = null
                scheduled = false
                if (redraw) requestDraw()
            }
        }
    }
}
