package dev.gamesimulation.fc

import android.graphics.Bitmap
import android.graphics.Color
import android.graphics.Paint
import android.graphics.Rect
import android.media.AudioAttributes
import android.media.AudioFormat
import android.media.AudioTrack
import android.os.Handler
import android.os.HandlerThread
import android.os.Looper
import android.os.SystemClock
import android.view.SurfaceHolder
import java.io.ByteArrayOutputStream
import java.util.concurrent.atomic.AtomicInteger

internal object NativeCore {
    init { System.loadLibrary("game_simulation") }
    external fun open(rom: ByteArray): DoubleArray?
    external fun close()
    external fun frame(buttons: Int, bitmap: Bitmap, audio: ShortArray): Int
    external fun readSave(state: Boolean): ByteArray?
    external fun writeSave(state: Boolean, bytes: ByteArray): Boolean
    external fun setCheats(writes: IntArray): Boolean
}

internal object Buttons {
    const val B = 1 shl 0
    const val SELECT = 1 shl 2
    const val START = 1 shl 3
    const val UP = 1 shl 4
    const val DOWN = 1 shl 5
    const val LEFT = 1 shl 6
    const val RIGHT = 1 shl 7
    const val A = 1 shl 8
    const val TURBO_A = 1 shl 16
    const val TURBO_B = 1 shl 17
}

private const val AutoSavePeriod = 60_000L

internal class Emulator(
    private val store: GameStore,
    private val report: (String) -> Unit,
) {
    private val thread = HandlerThread("FC emulation").apply { start() }
    private val worker = Handler(thread.looper)
    private val main = Handler(Looper.getMainLooper())
    private val inputs = AtomicInteger()
    val fastForward = FastForwardInput()
    private val bitmap = Bitmap.createBitmap(256, 240, Bitmap.Config.ARGB_8888)
    private val audioData = ShortArray(4096)
    private val imagePaint = Paint()
    private val imageRect = Rect()

    @Volatile var surface: SurfaceHolder? = null
    @Volatile var turboHz: Int = 12
    @Volatile var fastForwardFrames = DefaultFastForwardFrames

    private var game: Game? = null
    private var cheats: List<Cheat> = emptyList()
    private var track: AudioTrack? = null
    private var playing = false
    private var shouldPlay = false
    private var fastForwarding = false
    private var fps = 60.0
    private var videoAspectRatio = 4.0 / 3.0
    private var frameNumber = 0L
    private var previousMask = 0
    private var turboAStart = 0L
    private var turboBStart = 0L
    private var nextFrame = 0.0
    private var nextAutoSave = 0L
    private var lastAutoFrame = -1L
    private var lastSram: ByteArray? = null
    private val tick = Runnable { advance() }

    fun input(buttonGroup: Int, active: Int) {
        inputs.updateAndGet { (it and buttonGroup.inv()) or active }
    }

    private fun clearInput() {
        inputs.set(0)
        fastForward.cancel()
    }

    fun redrawPausedSurface(holder: SurfaceHolder) {
        worker.post {
            if (surface === holder && !playing && game != null && frameNumber > 0) draw()
        }
    }

    fun open(selected: Game, resume: Boolean, onReady: (Boolean) -> Unit) {
        worker.post {
            val opened = runCatching {
                closeCore()
                val timing = checkNotNull(NativeCore.open(selected.rom.readBytes())) { "无法运行此 FC 卡带" }
                game = selected
                fps = timing[0].takeIf { it in 45.0..75.0 } ?: 60.0
                videoAspectRatio = timing[2].takeIf { it in 1.0..2.0 } ?: (4.0 / 3.0)
                lastSram = null
                runCatching {
                    store.read(selected, CartridgeSlot)?.let {
                        check(NativeCore.writeSave(false, it.bytes)) { "卡带存档与 ROM 不兼容" }
                        lastSram = it.bytes
                    }
                }.onFailure { notify(it.message ?: "读取卡带存档失败") }
                if (resume) restoreAutosave(selected)
                runCatching {
                    val saved = store.readCheats(selected)
                    // Keep imported entries available for editing even if their active addresses fail.
                    cheats = saved
                    check(NativeCore.setCheats(enabledWrites(saved))) { "已启用的金手指超出卡带 RAM 范围" }
                }.onFailure { notify(it.message ?: "读取金手指失败") }
                track = createAudio(timing[1].toInt())
                store.markPlayed(selected)
                frameNumber = 0
                lastAutoFrame = -1
                previousMask = 0
                nextAutoSave = SystemClock.uptimeMillis() + AutoSavePeriod
                resumeCore()
            }.onFailure {
                closeCore()
                notify(it.message ?: "启动游戏失败")
            }.isSuccess
            main.post { onReady(opened) }
        }
    }

    fun setPlaying(enabled: Boolean, saveOnPause: Boolean = false) {
        if (!enabled) clearInput()
        worker.post {
            shouldPlay = enabled
            if (enabled) resumeCore() else {
                pauseCore()
                if (saveOnPause && frameNumber > 0) saveAuto()
            }
        }
    }

    fun getCheats(onReady: (List<Cheat>) -> Unit) {
        worker.post {
            val current = cheats
            main.post { onReady(current) }
        }
    }

    fun updateCheats(selected: Game, entries: List<Cheat>, onDone: (Result<Unit>) -> Unit) {
        worker.post {
            val result = runCatching {
                check(game?.id == selected.id) { "当前运行的游戏已更换" }
                check(NativeCore.setCheats(enabledWrites(entries))) { "该条目的地址超出此卡带可写 RAM 范围" }
                try {
                    store.writeCheats(selected, entries)
                    cheats = entries
                } catch (failure: Exception) {
                    NativeCore.setCheats(enabledWrites(cheats))
                    throw failure
                }
            }
            main.post { onDone(result) }
        }
    }

    private fun enabledWrites(entries: List<Cheat>): IntArray {
        val writes = linkedMapOf<Int, Int>()
        for (entry in entries) if (entry.enabled) {
            entry.writes.forEach { writes[it.offset] = it.packed }
        }
        return writes.values.toIntArray()
    }

    fun save(slot: String, onDone: (Boolean) -> Unit) {
        worker.post {
            val saved = runCatching {
                val active = checkNotNull(game)
                val state = checkNotNull(NativeCore.readSave(true)) { "核心未能创建即时存档" }
                val preview = ByteArrayOutputStream().use {
                    if (bitmap.compress(Bitmap.CompressFormat.PNG, 100, it)) it.toByteArray() else null
                }
                store.write(active, slot, state, preview)
                saveSram(active)
            }.onFailure { notify(it.message ?: "存档失败") }.isSuccess
            main.post { onDone(saved) }
        }
    }

    fun load(slot: String, onDone: (Boolean) -> Unit) {
        worker.post {
            val loaded = runCatching {
                val active = checkNotNull(game)
                val record = checkNotNull(store.read(active, slot)) { "该槽位没有存档" }
                applyState(record)
            }.onFailure { notify(it.message ?: "读档失败") }.isSuccess
            main.post { onDone(loaded) }
        }
    }

    fun leave() {
        clearInput()
        worker.post {
            pauseCore()
            if (frameNumber > 0) saveAuto()
            closeCore()
        }
    }

    fun dispose(onDisposed: () -> Unit) {
        leave()
        worker.post {
            thread.quitSafely()
            main.post(onDisposed)
        }
    }

    private fun applyState(record: SaveRecord) {
        check(record.info.isState && record.info.coreRevision == BuildConfig.CORE_COMMIT) {
            "该即时档需要另一个模拟器核心版本"
        }
        val previous = NativeCore.readSave(true)
        if (!NativeCore.writeSave(true, record.bytes)) {
            previous?.let { NativeCore.writeSave(true, it) }
            error("核心无法恢复该存档")
        }
        lastAutoFrame = -1
    }

    private fun restoreAutosave(active: Game) {
        val preferred = store.preferredAutoRevision(active)
        val available = autoSlots.mapNotNull { slot ->
            runCatching { store.read(active, slot) }.getOrElse {
                notify("自动档读取失败")
                null
            }
        }.sortedWith(compareByDescending<SaveRecord> { it.info.id == preferred }
            .thenByDescending { it.info.createdAt })
        if (available.isNotEmpty() && available.none { runCatching { applyState(it) }.isSuccess }) {
            notify("无法恢复自动档，已从游戏开头启动")
        }
    }

    private fun saveAuto() {
        val active = game ?: return
        if (lastAutoFrame == frameNumber) return
        runCatching {
            saveSram(active)
            val slot = autoSlots.minByOrNull { store.info(active, it)?.createdAt ?: Long.MIN_VALUE }!!
            NativeCore.readSave(true)?.let { store.write(active, slot, it) }
            lastAutoFrame = frameNumber
        }.onFailure { notify(it.message ?: "自动存档失败") }
    }

    private fun saveSram(active: Game) {
        val current = NativeCore.readSave(false) ?: return
        if (!current.contentEquals(lastSram)) {
            store.write(active, CartridgeSlot, current)
            lastSram = current
        }
    }

    private fun resumeCore() {
        if (playing || !shouldPlay || game == null) return
        playing = true
        track?.play()
        nextFrame = SystemClock.uptimeMillis().toDouble()
        worker.post(tick)
    }

    private fun pauseCore() {
        playing = false
        fastForwarding = false
        worker.removeCallbacks(tick)
        track?.let { it.pause(); it.flush() }
    }

    private fun closeCore() {
        pauseCore()
        track?.release()
        track = null
        NativeCore.close()
        game = null
        cheats = emptyList()
        frameNumber = 0
    }

    private fun advance() {
        if (!playing) return
        val accelerate = fastForward.consume()
        if (accelerate != fastForwarding) {
            fastForwarding = accelerate
            track?.let {
                if (accelerate) {
                    it.pause()
                    it.flush()
                } else {
                    it.play()
                }
            }
        }
        repeat(if (accelerate) fastForwardFrames else 1) {
            emulateFrame(playAudio = !accelerate)
        }
        draw()
        val now = SystemClock.uptimeMillis()
        if (now >= nextAutoSave) {
            saveAuto()
            nextAutoSave = now + AutoSavePeriod
        }
        nextFrame += 1000 / fps
        val afterFrame = SystemClock.uptimeMillis()
        if (nextFrame < afterFrame - 50) nextFrame = afterFrame.toDouble()
        worker.postAtTime(tick, nextFrame.toLong())
    }

    private fun emulateFrame(playAudio: Boolean) {
        val mask = inputs.get()
        if (mask and Buttons.TURBO_A != 0 && previousMask and Buttons.TURBO_A == 0) turboAStart = frameNumber
        if (mask and Buttons.TURBO_B != 0 && previousMask and Buttons.TURBO_B == 0) turboBStart = frameNumber
        previousMask = mask
        val halfPeriod = (fps / (2 * turboHz)).coerceAtLeast(1.0)
        var buttons = mask and 0xffff
        if (mask and Buttons.TURBO_A != 0 && ((frameNumber - turboAStart) / halfPeriod).toLong() % 2 == 0L) {
            buttons = buttons or Buttons.A
        }
        if (mask and Buttons.TURBO_B != 0 && ((frameNumber - turboBStart) / halfPeriod).toLong() % 2 == 0L) {
            buttons = buttons or Buttons.B
        }
        val count = NativeCore.frame(buttons, bitmap, audioData)
        if (playAudio && count > 0) track?.write(audioData, 0, count, AudioTrack.WRITE_NON_BLOCKING)
        frameNumber++
    }

    private fun draw() {
        val holder = surface ?: return
        val canvas = try { holder.lockCanvas() } catch (_: IllegalArgumentException) { null } ?: return
        try {
            val width = minOf(canvas.width, (canvas.height * videoAspectRatio).toInt())
            val height = minOf(canvas.height, (width / videoAspectRatio).toInt())
            val left = (canvas.width - width) / 2
            val top = (canvas.height - height) / 2
            imageRect.set(left, top, left + width, top + height)
            canvas.drawColor(Color.BLACK)
            canvas.drawBitmap(bitmap, null, imageRect, imagePaint)
        } finally {
            holder.unlockCanvasAndPost(canvas)
        }
    }

    private fun createAudio(sampleRate: Int): AudioTrack? = runCatching {
        val channels = AudioFormat.CHANNEL_OUT_STEREO
        val encoding = AudioFormat.ENCODING_PCM_16BIT
        val minimum = AudioTrack.getMinBufferSize(sampleRate, channels, encoding)
        check(minimum > 0)
        AudioTrack.Builder()
            .setAudioAttributes(AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_GAME)
                .setContentType(AudioAttributes.CONTENT_TYPE_MUSIC).build())
            .setAudioFormat(AudioFormat.Builder().setSampleRate(sampleRate)
                .setChannelMask(channels).setEncoding(encoding).build())
            .setBufferSizeInBytes(maxOf(minimum, sampleRate * 4 / 20))
            .setTransferMode(AudioTrack.MODE_STREAM)
            .build()
    }.onFailure { notify("音频设备不可用") }.getOrNull()

    private fun notify(message: String) { main.post { report(message) } }
}
