package dev.gamesimulation.fc

import org.junit.Assert.assertEquals
import org.junit.Test

class EmulationTimingTest {
    @Test
    fun shortDelayRunsMissedFramesWithoutMovingTheCadence() {
        val clock = FramePacer()
        clock.reset(1000, 60.0)
        assertEquals(1, clock.framesDue(1000))
        assertEquals(1017L, clock.nextTick())

        assertEquals(3, clock.framesDue(1050))
        assertEquals(1067L, clock.nextTick())
    }

    @Test
    fun longPauseCannotQueueAnUnboundedBatch() {
        val clock = FramePacer()
        clock.reset(1000, 50.0)
        assertEquals(4, clock.framesDue(5000))
        assertEquals(5020L, clock.nextTick())
        assertEquals(1, clock.framesDue(5020))
        assertEquals(5040L, clock.nextTick())
    }

    @Test
    fun shortAndUnavailableWritesKeepTheUnplayedSamplesInOrder() {
        val queue = PcmQueue(8)
        queue.append(shortArrayOf(1, 2, 3, 4, 5, 6), 6)
        assertEquals(2, queue.drain { _, _, _ -> 2 })
        assertEquals(0, queue.drain { _, _, _ -> 0 })
        queue.append(shortArrayOf(7, 8, 9, 10), 4)
        assertEquals(8, queue.drain { data, start, count ->
            assertEquals(listOf<Short>(3, 4, 5, 6, 7, 8, 9, 10), data.slice(start until start + count))
            count
        })
        assertEquals(0, queue.drain { _, _, _ -> error("Empty queue should not write") })
    }

    @Test
    fun overflowKeepsTheNewestStereoFrames() {
        val queue = PcmQueue(4)
        queue.append(shortArrayOf(1, 2, 3, 4), 4)
        queue.append(shortArrayOf(5, 6), 2)
        queue.drain { data, start, count ->
            assertEquals(listOf<Short>(3, 4, 5, 6), data.slice(start until start + count))
            count
        }
        queue.clear()
        assertEquals(0, queue.drain { _, _, _ -> error("Cleared queue should not write") })
    }
}
