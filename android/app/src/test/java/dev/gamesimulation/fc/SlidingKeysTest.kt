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

    private val input = SlidingKeyInput(regions)

    @Test
    fun actionsHoldThroughGapsAndOnlySwitchOnAnotherAction() {
        input.down(1, Offset(150f, 80f))
        assertEquals(0, input.mask())
        input.move(1, b.bounds.center)
        input.move(1, Offset(180f, 80f))
        assertEquals(Buttons.B, input.mask())
        input.move(1, a.bounds.center)
        assertEquals(Buttons.A, input.mask())
        input.move(1, Offset(50f, 10f))
        assertEquals(Buttons.A, input.mask())
        input.up(1)
        assertEquals(0, input.mask())
    }

    @Test
    fun padTracksAllEightDirectionsOutsideAndStopsAtCenter() {
        input.down(1, Offset(50f, 10f))
        assertEquals(Buttons.UP, input.mask())
        val expected = listOf(
            Buttons.UP, Buttons.UP or Buttons.RIGHT, Buttons.RIGHT, Buttons.RIGHT or Buttons.DOWN,
            Buttons.DOWN, Buttons.DOWN or Buttons.LEFT, Buttons.LEFT, Buttons.LEFT or Buttons.UP,
        )
        val points = listOf(
            Offset(70f, -100f), Offset(200f, -100f), a.bounds.center, Offset(200f, 200f),
            Offset(50f, 200f), Offset(-100f, 200f), Offset(-100f, 50f), Offset(-100f, -100f),
        )
        assertEquals(expected, points.map { input.move(1, it); input.mask() })
        input.move(1, Offset(60f, 50f))
        assertEquals(0, input.mask())
        input.move(1, Offset(50f, -100f))
        assertEquals(Buttons.UP, input.mask())
        input.up(1)
        assertEquals(0, input.mask())
    }

    @Test
    fun smallDriftAcrossSectorBoundaryKeepsPreviousDirectionUntilRecentered() {
        input.down(1, Offset(50f, 10f))
        fun at(x: Float): Int {
            input.move(1, Offset(x, -50f))
            return input.mask()
        }
        assertEquals(Buttons.UP, at(108f)) // 30° from up
        assertEquals(Buttons.UP or Buttons.RIGHT, at(120f)) // 35°
        assertEquals(Buttons.UP or Buttons.RIGHT, at(95f)) // 24°
        assertEquals(Buttons.UP, at(85f)) // 19°
        input.move(1, direction.bounds.center)
        assertEquals(Buttons.UP or Buttons.RIGHT, at(108f))
    }

    @Test
    fun padRequiresDirectDownAndCannotBeStolen() {
        input.down(1, Offset(110f, 50f))
        input.move(1, Offset(20f, 50f))
        assertEquals(0, input.mask())
        input.down(2, Offset(20f, 50f))
        input.down(3, Offset(80f, 50f))
        assertEquals(Buttons.LEFT, input.mask())
        input.up(2)
        input.move(3, Offset(90f, 50f))
        assertEquals(0, input.mask())
    }

    @Test
    fun multiTouchPreservesSharedActionAndIndependentPad() {
        input.down(1, Offset(20f, 20f))
        input.down(2, a.bounds.center)
        input.down(3, b.bounds.center)
        val diagonal = Buttons.LEFT or Buttons.UP
        assertEquals(diagonal or Buttons.A or Buttons.B, input.mask())
        input.move(3, a.bounds.center)
        input.up(2)
        assertEquals(diagonal or Buttons.A, input.mask())
        input.up(1)
        assertEquals(Buttons.A, input.mask())
    }

    @Test
    fun topmostComboStaysHighlightedUntilSwitchingToTurbo() {
        val combo = b.copy(key = TouchKey.Combo1, mask = Buttons.A or Buttons.B)
        val turbo = SlidingKeyRegion(TouchKey.AA, a.bounds)
        val keys = SlidingKeyInput(regions + combo + turbo)
        keys.down(1, b.bounds.center)
        keys.move(1, Offset(150f, 100f))
        val held = mutableSetOf<TouchKey>()
        assertEquals(combo.mask, keys.mask { held.add(it) })
        assertEquals(setOf(TouchKey.Combo1), held)
        keys.move(1, a.bounds.center)
        keys.move(1, Offset(210f, 100f))
        assertEquals(Buttons.TURBO_A, keys.mask { error("Combo still held") })
    }
}
