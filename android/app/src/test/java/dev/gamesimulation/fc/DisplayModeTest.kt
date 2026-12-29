package dev.gamesimulation.fc

import org.junit.Assert.assertEquals
import org.junit.Test

class DisplayModeTest {
    private val fourByThree = 4f / 3f

    @Test
    fun adaptiveFillsWideScreenAndCropsTopAndBottom() {
        val size = gameSurfaceSize(2400f, 1080f, fourByThree, DisplayMode.Adaptive)

        assertEquals(2400f, size.width, 0.01f)
        assertEquals(1800f, size.height, 0.01f)
    }

    @Test
    fun adaptiveFillsTallScreenAndCropsSides() {
        val size = gameSurfaceSize(1000f, 1000f, fourByThree, DisplayMode.Adaptive)

        assertEquals(1333.33f, size.width, 0.01f)
        assertEquals(1000f, size.height, 0.01f)
    }

    @Test
    fun stretchAlwaysUsesTheWholeViewport() {
        val size = gameSurfaceSize(2400f, 1080f, fourByThree, DisplayMode.Stretch)

        assertEquals(2400f, size.width, 0.01f)
        assertEquals(1080f, size.height, 0.01f)
    }

    @Test
    fun fitKeepsTheWholeFrameInsideTheViewport() {
        val wide = gameSurfaceSize(2400f, 1080f, fourByThree, DisplayMode.Fit)
        assertEquals(1440f, wide.width, 0.01f)
        assertEquals(1080f, wide.height, 0.01f)

        val narrow = gameSurfaceSize(1000f, 1000f, fourByThree, DisplayMode.Fit)
        assertEquals(1000f, narrow.width, 0.01f)
        assertEquals(750f, narrow.height, 0.01f)
    }

    @Test
    fun missingOrUnknownPreferenceFallsBackToAdaptive() {
        assertEquals(DisplayMode.Adaptive, DisplayMode.fromStorage(null))
        assertEquals(DisplayMode.Adaptive, DisplayMode.fromStorage("unknown"))
        assertEquals(DisplayMode.Stretch, DisplayMode.fromStorage(DisplayMode.Stretch.name))
        assertEquals(DisplayMode.Fit, DisplayMode.fromStorage(DisplayMode.Fit.name))
    }

    @Test
    fun invalidAspectRatioFallsBackToFourByThree() {
        val expected = gameSurfaceSize(2000f, 1000f, fourByThree, DisplayMode.Adaptive)

        assertEquals(expected, gameSurfaceSize(2000f, 1000f, 0f, DisplayMode.Adaptive))
        assertEquals(expected, gameSurfaceSize(2000f, 1000f, Float.NaN, DisplayMode.Adaptive))
    }

    @Test
    fun integerScaleUsesWholeSourcePixelsAndFitsSmallWindows() {
        fun size(w: Float, h: Float) = gameSurfaceSize(w, h, fourByThree, DisplayMode.IntegerScale)
        assertEquals(GameSurfaceSize(1024f, 960f), size(2340f, 1080f))
        assertEquals(GameSurfaceSize(768f, 720f), size(1000f, 1080f))
        assertEquals(GameSurfaceSize(128f, 120f), size(128f, 160f))
    }

    @Test
    fun filtersRoundTripAndDefaultToOriginal() {
        assertEquals(VideoFilter.Original, VideoFilter.fromStorage(null))
        assertEquals(VideoFilter.Original, VideoFilter.fromStorage("unknown"))
        VideoFilter.entries.forEach { assertEquals(it, VideoFilter.fromStorage(it.name)) }
    }
}
