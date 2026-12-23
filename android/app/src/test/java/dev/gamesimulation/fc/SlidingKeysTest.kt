package dev.gamesimulation.fc

import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import org.junit.Assert.assertEquals
import org.junit.Test

class SlidingKeysTest {
    private val direction = SlidingKeyRegion(TouchKey.Direction, Rect(0f, 0f, 100f, 100f))
    private val b = SlidingKeyRegion(TouchKey.B, Rect(120f, 0f, 180f, 60f))
    private val a = SlidingKeyRegion(TouchKey.A, Rect(180f, 0f, 240f, 60f))
    private val regions = listOf(direction, b, a)

    @Test
    fun movingAcrossKeysReplacesThePreviousInput() {
        val masks = listOf(Offset(150f, 80f), Offset(150f, 30f), Offset(210f, 30f), Offset(210f, 80f))
            .map { resolveSlidingKeys(listOf(it), regions) }

        assertEquals(listOf(0, Buttons.B, Buttons.A, 0), masks)
    }

    @Test
    fun diagonalAndActionCanBeHeldTogether() {
        val points = listOf(Offset(20f, 20f), Offset(210f, 30f), Offset(150f, 30f))
        assertEquals(Buttons.LEFT or Buttons.UP or Buttons.A or Buttons.B, resolveSlidingKeys(points, regions))
        assertEquals(Buttons.LEFT or Buttons.UP or Buttons.A, resolveSlidingKeys(points.take(2), regions))
    }

    @Test
    fun overlapUsesTopmostKey() {
        val overlap = listOf(b, a.copy(bounds = b.bounds))
        assertEquals(Buttons.A, resolveSlidingKeys(listOf(Offset(150f, 30f)), overlap))
    }

    @Test
    fun onlyOneFingerControlsTheDirectionPad() {
        val points = listOf(Offset(20f, 50f), Offset(80f, 50f))
        assertEquals(Buttons.LEFT, resolveSlidingKeys(points, regions))
    }
}
