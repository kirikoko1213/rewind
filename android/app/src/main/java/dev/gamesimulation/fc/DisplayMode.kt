package dev.gamesimulation.fc

import kotlin.math.floor
import kotlin.math.max
import kotlin.math.min

internal const val DisplayModePreference = "display_mode"
internal const val VideoFilterPreference = "video_filter"

internal interface PictureOption {
    val label: String
    val description: String
}

internal enum class VideoFilter(override val label: String, override val description: String) : PictureOption {
    Original("原始", "由系统放大原始画面"),
    Pixel("像素清晰", "保留方形像素和锐利边缘"),
    Xbrz("xBRZ 4x", "放大四倍并平滑轮廓，耗电可能增加"),
    Crt("CRT 复古电视", "模拟扫描线和屏幕边缘暗角");

    companion object {
        fun fromStorage(value: String?) = entries.firstOrNull { it.name == value } ?: Original
    }
}

internal enum class DisplayMode(override val label: String, override val description: String) : PictureOption {
    Adaptive("自适应", "保持画面比例铺满屏幕，超出部分会被裁切"),
    Stretch("拉伸", "把画面拉伸铺满屏幕，比例可能发生变化"),
    Fit("完整显示", "保持画面比例完整显示，可能留有黑边"),
    IntegerScale("整数缩放", "按原始像素整倍放大，保留方形像素和黑边");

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
        DisplayMode.IntegerScale -> {
            val available = min(width / FrameWidth, height / FrameHeight)
            val scale = if (available < 1f) available else floor(available)
            GameSurfaceSize(FrameWidth * scale, FrameHeight * scale)
        }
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
