package dev.gamesimulation.fc

import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import kotlin.math.abs
import kotlin.math.atan2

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

// One instance per pointerInput scope. Only a down inside the pad can claim it.
internal class SlidingKeyInput(private val regions: List<SlidingKeyRegion>) {
    private var padOwner: Long? = null
    private val pad = regions.firstOrNull { it.key == TouchKey.Direction }
    private var direction = 0
    // A touch starting in empty space can still slide onto an action key.
    private val actions = mutableMapOf<Long, SlidingKeyRegion?>()

    private fun hit(point: Offset) = regions.lastOrNull { point in it.bounds }

    fun down(id: Long, point: Offset) {
        val region = hit(point)
        if (region?.key == TouchKey.Direction) {
            if (padOwner == null) {
                padOwner = id
                direction = resolveDirection(region.bounds, point, 0)
            }
        } else {
            actions[id] = region
        }
    }

    fun move(id: Long, point: Offset) {
        if (id == padOwner) {
            direction = resolveDirection(checkNotNull(pad).bounds, point, direction)
        } else if (id in actions) {
            val region = hit(point) ?: return
            if (region.key != TouchKey.Direction) actions[id] = region
        }
    }

    fun up(id: Long) {
        if (id == padOwner) {
            padOwner = null
            direction = 0
        }
        actions.remove(id)
    }

    fun mask(onCombo: (TouchKey) -> Unit = {}): Int {
        var bits = direction
        for (region in actions.values) {
            if (region == null) continue
            if (region.key in ComboSlots) onCombo(region.key)
            bits = bits or region.mask
        }
        return bits
    }
}

private const val CardinalHalfAngle = 27.0
private const val Hysteresis = 6.0

private fun resolveDirection(bounds: Rect, point: Offset, previous: Int): Int {
    val delta = point - bounds.center
    if (abs(delta.x) <= bounds.width * .13f && abs(delta.y) <= bounds.height * .13f) return 0

    // Fold the four quadrants onto 0° (horizontal) through 90° (vertical).
    val horizontal = if (delta.x < 0) Buttons.LEFT else Buttons.RIGHT
    val vertical = if (delta.y < 0) Buttons.UP else Buttons.DOWN
    val angle = Math.toDegrees(atan2(abs(delta.y.toDouble()), abs(delta.x.toDouble())))
    val diagonal = horizontal or vertical
    return when {
        previous == horizontal && angle <= CardinalHalfAngle + Hysteresis -> horizontal
        previous == vertical && angle >= 90 - CardinalHalfAngle - Hysteresis -> vertical
        previous == diagonal && angle in (CardinalHalfAngle - Hysteresis)..(90 - CardinalHalfAngle + Hysteresis) -> diagonal
        angle <= CardinalHalfAngle -> horizontal
        angle >= 90 - CardinalHalfAngle -> vertical
        else -> diagonal
    }
}
