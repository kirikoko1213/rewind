package dev.gamesimulation.fc

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class FastForwardInputTest {
    private val input = FastForwardInput()

    @Test
    fun shortTapIsConsumedOnceEvenBetweenTicks() {
        input.press()
        input.release()

        assertTrue(input.consume())
        assertFalse(input.consume())
    }

    @Test
    fun holdContinuesUntilRelease() {
        input.press()

        assertTrue(input.consume())
        assertTrue(input.consume())
        input.release()
        assertFalse(input.consume())
    }

    @Test
    fun cancellationClearsPendingTapAndHeldInput() {
        input.press()
        input.release()
        input.cancel()
        assertFalse(input.consume())

        input.press()
        assertTrue(input.consume())
        input.cancel()
        input.release()
        assertFalse(input.consume())
    }
}
