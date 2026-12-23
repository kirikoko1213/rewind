package dev.gamesimulation.fc

import kotlin.math.max
import kotlin.math.min

internal const val DisplayModePreference = "display_mode"

internal enum class DisplayMode(val label: String, val description: String) {
    Adaptive("自适应", "保持画面比例铺满屏幕，超出部分会被裁切"),
    Stretch("拉伸", "把画面拉伸铺满屏幕，比例可能发生变化"),
    Fit("完整显示", "保持画面比例完整显示，可能留有黑边");

    companion object {
        val Default = Adaptive

        fun fromStorage(value: String?): DisplayMode =
            entries.firstOrNull { it.name == value } ?: Default
    }
}

internal data class GameSurfaceSize(val width: Float, val height: Float)

internal fun gameSurfaceSize(
    viewportWidth: Float, viewportHeight: Float, aspectRatio: Float, mode: DisplayMode,
): GameSurfaceSize {
    val width = viewportWidth.coerceAtLeast(0f)
    val height = viewportHeight.coerceAtLeast(0f)
    if (width == 0f || height == 0f) return GameSurfaceSize(0f, 0f)
    val aspect = aspectRatio.takeIf { it.isFinite() && it > 0f } ?: (4f / 3f)
    return when (mode) {
        DisplayMode.Stretch -> GameSurfaceSize(width, height)
        DisplayMode.Fit -> {
            val fitWidth = min(width, height * aspect)
            GameSurfaceSize(fitWidth, fitWidth / aspect)
        }
        DisplayMode.Adaptive -> {
            val coverWidth = max(width, height * aspect)
            GameSurfaceSize(coverWidth, coverWidth / aspect)
        }
    }
}
