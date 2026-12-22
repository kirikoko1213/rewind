package dev.gamesimulation.fc

import java.nio.ByteBuffer
import java.nio.charset.CharacterCodingException
import java.nio.charset.Charset

internal const val MaxCheatFileBytes = 128 * 1024
internal const val MaxCheatEntries = 256
internal const val MaxWritesPerCheat = 128
private const val WorkRamBytes = 0x800
private const val CartRamBytes = 0x2000
internal const val CheatRamBytes = WorkRamBytes + CartRamBytes

internal data class CheatWrite(val offset: Int, val value: Int) {
    val packed: Int get() = (offset shl 8) or value
    init { require(offset in 0 until CheatRamBytes && value in 0..255) }
}

internal data class Cheat(
    val group: String,
    val title: String,
    val writes: List<CheatWrite>,
    val enabled: Boolean = false,
) {
    init {
        require(group.isNotBlank() && group.length <= 100 && title.isNotBlank() && title.length <= 180)
        require(writes.size in 1..MaxWritesPerCheat)
    }

    fun sameCode(other: Cheat): Boolean = group == other.group && title == other.title && writes == other.writes
}

internal data class CheatImport(val gameName: String?, val cheats: List<Cheat>, val skipped: Int)

internal object EmuCheat {
    private val address = Regex("[0-9a-fA-F]{1,4}")
    private val byte = Regex("[0-9a-fA-F]{1,2}")

    fun parse(data: ByteArray): CheatImport {
        require(data.size in 1..MaxCheatFileBytes) { "金手指文件为空或超过大小限制" }
        var section: String? = null
        var name: String? = null
        var skipped = 0
        val entries = mutableListOf<Cheat>()
        decode(data).lineSequence().forEach { raw ->
            val line = raw.trim()
            if (line.isEmpty() || line.startsWith('#') || line.startsWith(';') || line.startsWith("//")) {
                return@forEach
            }
            if (line.startsWith('[') && line.endsWith(']')) {
                section = line.substring(1, line.lastIndex).trim().take(100).takeIf { it.isNotEmpty() }
                    ?.let { if (it == "$") "金钱" else it }
                return@forEach
            }
            val group = section ?: return@forEach
            val separator = line.indexOf('=')
            val label = if (separator >= 0) line.substring(0, separator).trim() else ""
            val value = if (separator >= 0) line.substring(separator + 1).trim() else line
            if (group.equals("GameInfo", true)) {
                if (label.equals("Name", true)) name = value.take(160).takeIf { it.isNotEmpty() }
                if (label.equals("System", true)) {
                    require(value.uppercase() in setOf("FC", "NES", "FAMICOM")) { "这份金手指不是 FC 文件" }
                }
                return@forEach
            }
            if (label.equals("OFF", true)) return@forEach

            val writes = parseWrites(value)
            if (writes == null || entries.size == MaxCheatEntries) {
                skipped++
                return@forEach
            }
            val title = if (label.isBlank() || label.equals("ON", true) || parseWrites(label) != null) {
                group
            } else {
                "$group · $label".take(180)
            }
            val entry = Cheat(group, title, writes)
            if (entries.none { it.sameCode(entry) }) entries += entry
        }
        require(entries.isNotEmpty()) { "没有可用的 EmuCheat FC 条目（跳过 $skipped 行）" }
        return CheatImport(name, entries, skipped)
    }

    private fun parseWrites(value: String): List<CheatWrite>? {
        val writes = linkedMapOf<Int, Int>()
        var count = 0
        val parts = value.split(';').dropLastWhile { it.isBlank() }
        if (parts.isEmpty()) return null
        for (part in parts) {
            val tokens = part.split(',').map { it.trim() }
            if (tokens.size < 2 || !address.matches(tokens.first())) return null
            val start = tokens.first().toInt(16)
            for (i in 1 until tokens.size) {
                if (++count > MaxWritesPerCheat || !byte.matches(tokens[i])) return null
                val location = start + i - 1
                val offset = when {
                    location in 0 until CheatRamBytes -> location
                    location in 0x6000..0x7fff -> WorkRamBytes + location - 0x6000
                    else -> return null
                }
                writes[offset] = tokens[i].toInt(16)
            }
        }
        return writes.map { CheatWrite(it.key, it.value) }
    }

    private fun decode(data: ByteArray): String {
        val first = data.getOrNull(0)?.toInt()?.and(255)
        val second = data.getOrNull(1)?.toInt()?.and(255)
        val charset = when {
            first == 255 && second == 254 -> Charsets.UTF_16LE
            first == 254 && second == 255 -> Charsets.UTF_16BE
            else -> null
        }
        val text = if (charset != null) {
            charset.newDecoder().decode(ByteBuffer.wrap(data, 2, data.size - 2)).toString()
        } else {
            try {
                Charsets.UTF_8.newDecoder().decode(ByteBuffer.wrap(data)).toString()
            } catch (_: CharacterCodingException) {
                Charset.forName("GB18030").newDecoder().decode(ByteBuffer.wrap(data)).toString()
            }
        }
        require('\u0000' !in text) { "金手指文件的编码不受支持" }
        return text.removePrefix("\uFEFF")
    }
}
