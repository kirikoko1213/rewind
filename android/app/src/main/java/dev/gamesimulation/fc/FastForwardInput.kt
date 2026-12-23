package dev.gamesimulation.fc

import java.util.concurrent.atomic.AtomicReference

internal val FastForwardFrameRange = 2..8
internal const val DefaultFastForwardFrames = 3

internal class FastForwardInput {
    private enum class State { Idle, Pressed, Held, Tap }

    private val state = AtomicReference(State.Idle)

    fun press() = state.set(State.Pressed)

    fun release() {
        state.updateAndGet {
            when (it) {
                // The press and release both arrived between emulation ticks.
                State.Pressed -> State.Tap
                State.Held -> State.Idle
                else -> it
            }
        }
    }

    fun cancel() = state.set(State.Idle)

    fun consume(): Boolean = state.getAndUpdate {
        when (it) {
            State.Pressed -> State.Held
            State.Tap -> State.Idle
            else -> it
        }
    } != State.Idle
}
