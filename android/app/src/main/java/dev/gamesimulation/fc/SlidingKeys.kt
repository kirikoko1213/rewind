package dev.gamesimulation.fc

import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import kotlin.math.abs

internal val SlidingKeys = listOf(TouchKey.Direction, TouchKey.B, TouchKey.A, TouchKey.BB, TouchKey.AA)
internal val SlidingKeyMask = SlidingKeys.fold(0) { bits, key -> bits or key.mask }

internal data class SlidingKeyRegion(val key: TouchKey, val bounds: Rect)

internal fun resolveSlidingKeys(points: List<Offset>, regions: List<SlidingKeyRegion>): Int {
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
            bits = bits or region.key.mask
        }
    }
    return bits
}
