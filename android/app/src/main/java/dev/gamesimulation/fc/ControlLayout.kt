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
    FastForward("快进", 0, fixedSize = PlaybackKeySize);

    val sizePartner: TouchKey?
        get() = when (this) {
            A -> AA
            AA -> A
            B -> BB
            BB -> B
            else -> null
        }
}

internal data class KeyPlacement(val x: Float, val y: Float, val size: Float) {
    fun bounded() = KeyPlacement(x.coerceIn(0f, 100f), y.coerceIn(0f, 100f), size.coerceIn(36f, 180f))
}

internal class ControlLayout(private val keys: Map<TouchKey, KeyPlacement>) {
    operator fun get(key: TouchKey): KeyPlacement = keys.getValue(key)

    fun update(key: TouchKey, placement: KeyPlacement): ControlLayout {
        val next = placement.copy(size = key.fixedSize ?: placement.size).bounded()
        val partner = key.sizePartner
        val updated = keys + (key to next)
        return ControlLayout(if (partner == null) updated else updated + (partner to get(partner).copy(size = next.size)))
    }

    fun encode() = JSONObject().apply {
        for ((key, placement) in keys) {
            put(key.name, JSONObject().put("x", placement.x).put("y", placement.y).put("size", placement.size))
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
                if ((key == TouchKey.FastForward || key == TouchKey.Rewind) && !data.has(key.name)) return@fold layout
                val item = data.getJSONObject(key.name)
                fun number(name: String): Float = item.getDouble(name).toFloat().also { require(it.isFinite()) }
                layout.update(key, KeyPlacement(number("x"), number("y"), key.fixedSize ?: number("size")))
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
