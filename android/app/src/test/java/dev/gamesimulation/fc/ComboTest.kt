package dev.gamesimulation.fc

import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import org.junit.Assert.*
import org.junit.Test

class ComboTest {
    private val ab = Buttons.A or Buttons.B

    @Test
    fun oldLayoutsStartEmptyAndFourIndependentSlotsRoundTrip() {
        val original = ControlLayout.decode(ControlLayout.Default.encode())
        assertTrue(original.combos.isEmpty())
        val full = ComboSlots.fold(original) { layout, key -> layout.configureCombo(key, ab) }
        val placement = KeyPlacement(42f, 73f, 96f)
        val changed = full.update(TouchKey.Combo2, placement)
            .configureCombo(TouchKey.Combo2, Buttons.LEFT or Buttons.TURBO_B)
        val loaded = ControlLayout.decode(changed.encode())
        assertEquals(4, loaded.combos.size)
        assertEquals(placement, loaded[TouchKey.Combo2])
        assertEquals(Buttons.LEFT or Buttons.TURBO_B, loaded.combos[TouchKey.Combo2])
        assertEquals(full[TouchKey.Combo1], loaded[TouchKey.Combo1])
        val removed = ControlLayout.decode(loaded.removeCombo(TouchKey.Combo1).encode())
        assertFalse(TouchKey.Combo1 in removed.visibleKeys)
        assertEquals(placement, removed[TouchKey.Combo2])
        assertEquals(4, removed.configureCombo(TouchKey.Combo1, ab).combos.size)
        assertThrows(IllegalArgumentException::class.java) { full.configureCombo(TouchKey.A, ab) }
        assertFalse(validCombo(Buttons.A))
        assertFalse(validCombo(ab or (1 shl 24)))
    }

    @Test
    fun releasingOneFingerPreservesSharedButtons() {
        val regions = listOf(
            SlidingKeyRegion(TouchKey.Combo1, Rect(0f, 0f, 50f, 50f), ab),
            SlidingKeyRegion(TouchKey.Combo2, Rect(50f, 0f, 100f, 50f), Buttons.B or Buttons.UP),
            SlidingKeyRegion(TouchKey.A, Rect(100f, 0f, 150f, 50f)),
        )
        val input = SlidingKeyInput(regions)
        input.down(1, Offset(25f, 25f))
        input.down(2, Offset(75f, 25f))
        input.down(3, Offset(125f, 25f))
        assertEquals(ab or Buttons.UP, input.mask())
        input.up(1)
        assertEquals(ab or Buttons.UP, input.mask())
        input.up(2)
        assertEquals(Buttons.A, input.mask())
        input.up(3)
        assertEquals(0, input.mask())
    }

    @Test
    fun directAndCombinedStartReleaseInEitherOrder() {
        val input = GameKeyInput()
        val combo = Buttons.START or Buttons.SELECT
        input.direct(TouchKey.Start, Buttons.START)
        assertEquals(combo, input.slide(combo))
        assertEquals(Buttons.START, input.slide(0))
        input.slide(combo)
        assertEquals(combo, input.direct(TouchKey.Start, 0))
        assertEquals(0, input.slide(0))
    }
}
