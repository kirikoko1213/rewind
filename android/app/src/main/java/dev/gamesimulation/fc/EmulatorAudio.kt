package dev.gamesimulation.fc

import android.media.AudioAttributes
import android.media.AudioFormat
import android.media.AudioTrack
import android.os.Build

internal class PcmQueue(capacity: Int) {
    private val samples = ShortArray(capacity)
    private var start = 0
    private var end = 0

    fun append(source: ShortArray, count: Int) {
        if (end + count > samples.size) {
            // Compact any unplayed data. When full, keep the newest complete stereo frames.
            val kept = minOf(end - start, samples.size - count)
            samples.copyInto(samples, 0, end - kept, end)
            start = 0
            end = kept
        }
        source.copyInto(samples, end, 0, count)
        end += count
    }

    fun drain(write: (ShortArray, Int, Int) -> Int): Int {
        if (start == end) return 0
        val written = write(samples, start, end - start)
        if (written > 0) {
            start += written
            if (start == end) clear()
        }
        return written
    }

    fun clear() {
        start = 0
        end = 0
    }
}

internal class EmulatorAudio(sampleRate: Int) {
    private val prefillFrames = sampleRate / 20
    private val queue = PcmQueue(maxOf(4096 * 4, sampleRate * 2 / 10))
    private val track: AudioTrack
    private var primed = 0
    private var playing = false

    init {
        val channels = AudioFormat.CHANNEL_OUT_STEREO
        val encoding = AudioFormat.ENCODING_PCM_16BIT
        val minimum = AudioTrack.getMinBufferSize(sampleRate, channels, encoding)
        check(minimum > 0)
        track = AudioTrack.Builder()
            .setAudioAttributes(AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_GAME)
                .setContentType(AudioAttributes.CONTENT_TYPE_MUSIC).build())
            .setAudioFormat(AudioFormat.Builder().setSampleRate(sampleRate)
                .setChannelMask(channels).setEncoding(encoding).build())
            .setBufferSizeInBytes(maxOf(minimum, sampleRate * 4 / 10))
            .setTransferMode(AudioTrack.MODE_STREAM)
            .build()
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            track.setStartThresholdInFrames(prefillFrames)
        }
    }

    fun submit(samples: ShortArray, count: Int) {
        queue.append(samples, count)
        val written = queue.drain { data, offset, length ->
            track.write(data, offset, length, AudioTrack.WRITE_NON_BLOCKING)
        }
        if (!playing && written > 0) {
            primed += written
            if (primed >= prefillFrames * 2) {
                track.play()
                playing = true
            }
        }
    }

    fun reset() {
        if (playing) track.pause()
        track.flush()
        playing = false
        primed = 0
        queue.clear()
    }

    fun release() = track.release()
}
