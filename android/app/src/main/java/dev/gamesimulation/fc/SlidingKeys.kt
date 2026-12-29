package dev.gamesimulation.fc

import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import kotlin.math.abs

internal val SlidingKeys = listOf(TouchKey.Direction, TouchKey.B, TouchKey.A, TouchKey.BB, TouchKey.AA)

// START and SELECT only respond to direct touches, but can also be held by a combo.
internal class GameKeyInput {
    private var direct = 0
    private var sliding = 0

    fun slide(mask: Int): Int {
        sliding = mask
        return direct or sliding
    }

    fun direct(key: TouchKey, bits: Int): Int {
        direct = (direct and key.mask.inv()) or bits
        return direct or sliding
    }
}

internal data class SlidingKeyRegion(val key: TouchKey, val bounds: Rect, val mask: Int = key.mask)

internal fun resolveSlidingKeys(
    points: List<Offset>, regions: List<SlidingKeyRegion>,
    onCombo: (TouchKey) -> Unit = {},
): Int {
    var bits = 0
    var directionClaimed = false
    for (point in points) {
        // Use the topmost key when custom placements overlap.
        val region = regions.lastOrNull { point in it.bounds } ?: continue
        if (region.key == TouchKey.Direction) {
            if (directionClaimed) continue
            directionClaimed = true
            val x = (point.x - region.bounds.left) / region.bounds.width - .5f
            val y = (point.y - region.bounds.top) / region.bounds.height - .5f
            if (abs(x) > .13f) bits = bits or if (x < 0) Buttons.LEFT else Buttons.RIGHT
            if (abs(y) > .13f) bits = bits or if (y < 0) Buttons.UP else Buttons.DOWN
        } else {
            if (region.key in ComboSlots) onCombo(region.key)
            bits = bits or region.mask
        }
    }
    return bits
}
