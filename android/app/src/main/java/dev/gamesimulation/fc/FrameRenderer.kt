package dev.gamesimulation.fc

import android.graphics.Bitmap

internal const val FrameWidth = 256
internal const val FrameHeight = 240

// The producer can keep running while the GL thread processes the newest frame.
internal class FrameRenderer {
    private val frames = List(3) {
        Bitmap.createBitmap(FrameWidth, FrameHeight, Bitmap.Config.ARGB_8888).apply { density = Bitmap.DENSITY_NONE }
    }
    private var latest: Bitmap? = null
    private var drawing: Bitmap? = null
    private var view: GameVideoView? = null

    fun initialFrame(): Bitmap = frames.first()

    fun present(frame: Bitmap): Bitmap {
        val target: GameVideoView?
        val next = synchronized(this) {
            latest = frame
            target = view
            frames.first { it !== frame && it !== drawing }
        }
        target?.requestRender()
        return next
    }

    @Synchronized fun lastFrame(): Bitmap? = latest

    @Synchronized fun attach(target: GameVideoView) { view = target }

    @Synchronized fun detach(target: GameVideoView) {
        if (view === target) view = null
    }

    @Synchronized fun clear() { latest = null }

    @Synchronized fun close() {
        view = null
        latest = null
    }

    fun draw(target: GameVideoView, render: (Bitmap) -> Unit) {
        val frame = synchronized(this) {
            if (target !== view || drawing != null) return
            latest?.also { drawing = it } ?: return
        }
        try {
            render(frame)
        } finally {
            synchronized(this) { drawing = null }
        }
    }
}
