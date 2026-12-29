package dev.gamesimulation.fc

import android.content.Context
import org.json.JSONObject

private const val PlaybackKeySize = 46f

internal enum class TouchKey(
    val label: String, val mask: Int, val heightRatio: Float = 1f, val fixedSize: Float? = null,
) {
    Direction("方向键", Buttons.UP or Buttons.DOWN or Buttons.LEFT or Buttons.RIGHT),
    B("B", Buttons.B),
    A("A", Buttons.A),
    BB("BB", Buttons.TURBO_B),
    AA("AA", Buttons.TURBO_A),
    Select("SELECT", Buttons.SELECT, .7f),
    Start("START", Buttons.START, .7f),
    Rewind("倒带", 0, fixedSize = PlaybackKeySize),
    FastForward("快进", 0, fixedSize = PlaybackKeySize),
    Combo1("C1", 0),
    Combo2("C2", 0),
    Combo3("C3", 0),
    Combo4("C4", 0);

    val sizePartner: TouchKey?
        get() = when (this) {
            A -> AA
            AA -> A
            B -> BB
            BB -> B
            else -> null
        }
}

internal val ComboSlots = listOf(TouchKey.Combo1, TouchKey.Combo2, TouchKey.Combo3, TouchKey.Combo4)
internal val ComboOptions = listOf(
    "A" to Buttons.A, "B" to Buttons.B, "AA" to Buttons.TURBO_A, "BB" to Buttons.TURBO_B,
    "上" to Buttons.UP, "下" to Buttons.DOWN, "左" to Buttons.LEFT, "右" to Buttons.RIGHT,
    "SELECT" to Buttons.SELECT, "START" to Buttons.START,
)
internal val GameKeyMask = ComboOptions.fold(0) { mask, option -> mask or option.second }

internal fun validCombo(mask: Int): Boolean =
    mask and GameKeyMask == mask && mask.countOneBits() >= 2

internal data class KeyPlacement(val x: Float, val y: Float, val size: Float) {
    fun bounded() = KeyPlacement(x.coerceIn(0f, 100f), y.coerceIn(0f, 100f), size.coerceIn(36f, 180f))
}

internal class ControlLayout private constructor(
    private val keys: Map<TouchKey, KeyPlacement>,
    val combos: Map<TouchKey, Int> = emptyMap(),
) {
    val visibleKeys = TouchKey.entries.filter { it in keys }

    fun configureCombo(key: TouchKey, mask: Int): ControlLayout {
        require(key in ComboSlots && validCombo(mask))
        val placement = keys[key] ?: KeyPlacement(65f - ComboSlots.indexOf(key) * 10f, 59f, 52f)
        return ControlLayout(keys + (key to placement), combos + (key to mask))
    }

    fun removeCombo(key: TouchKey): ControlLayout {
        require(key in ComboSlots)
        return ControlLayout(keys - key, combos - key)
    }

    operator fun get(key: TouchKey): KeyPlacement = keys.getValue(key)

    fun update(key: TouchKey, placement: KeyPlacement): ControlLayout {
        require(key in keys)
        val next = placement.copy(size = key.fixedSize ?: placement.size).bounded()
        val partner = key.sizePartner
        val updated = keys + (key to next)
        return ControlLayout(if (partner == null) updated else updated + (partner to get(partner).copy(size = next.size)), combos)
    }

    fun encode() = JSONObject().apply {
        for ((key, placement) in keys) {
            val item = JSONObject().put("x", placement.x).put("y", placement.y).put("size", placement.size)
            combos[key]?.let { item.put("mask", it) }
            put(key.name, item)
        }
    }.toString()

    companion object {
        val Default = ControlLayout(mapOf(
            TouchKey.Direction to KeyPlacement(14f, 78f, 116f),
            TouchKey.BB to KeyPlacement(77f, 59f, 60f),
            TouchKey.AA to KeyPlacement(88f, 59f, 60f),
            TouchKey.B to KeyPlacement(77f, 82f, 60f),
            TouchKey.A to KeyPlacement(88f, 82f, 60f),
            TouchKey.Select to KeyPlacement(44f, 87f, 65f),
            TouchKey.Start to KeyPlacement(56f, 87f, 65f),
            TouchKey.Rewind to KeyPlacement(82.5f, 35f, PlaybackKeySize),
            TouchKey.FastForward to KeyPlacement(14f, 47f, PlaybackKeySize),
        ))

        fun decode(json: String): ControlLayout {
            val data = JSONObject(json)
            return TouchKey.entries.fold(Default) { layout, key ->
                if (!data.has(key.name) && (key.fixedSize != null || key in ComboSlots)) return@fold layout
                val item = data.getJSONObject(key.name)
                fun number(name: String): Float = item.getDouble(name).toFloat().also { require(it.isFinite()) }
                val configured = if (key in ComboSlots) {
                    val mask = item.optInt("mask")
                    if (!validCombo(mask)) return@fold layout
                    layout.configureCombo(key, mask)
                } else layout
                configured.update(key, KeyPlacement(number("x"), number("y"), key.fixedSize ?: number("size")))
            }
        }
    }
}

internal class ControlLayoutStore(context: Context, scope: String) {
    private val preferences = context.getSharedPreferences("locked_controls_$scope", Context.MODE_PRIVATE)

    fun load(): ControlLayout = preferences.getString("layout", null)?.let { value ->
        runCatching { ControlLayout.decode(value) }.getOrDefault(ControlLayout.Default)
    } ?: ControlLayout.Default

    fun save(layout: ControlLayout): Boolean =
        preferences.edit().putString("layout", layout.encode()).commit()
}
