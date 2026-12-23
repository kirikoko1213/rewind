package dev.gamesimulation.fc

import kotlin.math.ceil

internal class FramePacer {
    private var framePeriod = 1000.0 / 60
    private var nextFrame = 0.0

    fun reset(now: Long, fps: Double) {
        framePeriod = 1000.0 / fps
        nextFrame = now.toDouble()
    }

    fun framesDue(now: Long): Int {
        val due = 1 + ((now - nextFrame) / framePeriod).toInt().coerceAtLeast(0)
        val frames = due.coerceAtMost(4)
        nextFrame = if (due > frames) now + framePeriod else nextFrame + frames * framePeriod
        return frames
    }

    fun nextTick(): Long = ceil(nextFrame).toLong()
}
