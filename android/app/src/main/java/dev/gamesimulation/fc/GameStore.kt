package dev.gamesimulation.fc

import android.content.Context
import android.util.AtomicFile
import android.util.Base64
import android.util.JsonReader
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.io.InputStream
import java.security.MessageDigest
import java.util.UUID

internal const val MaxSaveBytes = 4 * 1024 * 1024
internal const val MaxSaveDocument = 6 * 1024 * 1024
internal const val MaxRomBytes = 32 * 1024 * 1024
private val hexId = Regex("[0-9a-f]{64}")
private val revisionId = Regex("[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}")
internal val manualSlots = (1..5).map { "manual-$it" }
internal val autoSlots = listOf("auto-1", "auto-2")
internal const val CartridgeSlot = "sram"

internal fun sha256(data: ByteArray): String =
    MessageDigest.getInstance("SHA-256").digest(data).joinToString("") { "%02x".format(it) }

internal fun InputStream.readLimited(limit: Int): ByteArray {
    val output = java.io.ByteArrayOutputStream()
    val buffer = ByteArray(8192)
    while (true) {
        val count = read(buffer)
        if (count < 0) break
        require(output.size() + count <= limit) { "文件超过大小限制" }
        output.write(buffer, 0, count)
    }
    return output.toByteArray()
}

internal data class Game(
    val id: String, val title: String, val rom: File, val lastPlayed: Long,
    val coverSha256: String = "",
)

internal fun decodeCheatEntries(saved: JSONArray): List<Cheat> {
    require(saved.length() <= MaxCheatEntries) { "金手指配置超出大小限制" }
    return List(saved.length()) { index ->
        val entry = saved.getJSONObject(index)
        val writes = entry.getJSONArray("writes")
        require(writes.length() in 1..MaxWritesPerCheat) { "金手指配置无效" }
        Cheat(entry.getString("group"), entry.getString("title"), List(writes.length()) {
            val packed = writes.getInt(it)
            CheatWrite(packed ushr 8, packed and 255)
        }, entry.optBoolean("enabled"))
    }
}

private fun encodeCheatEntries(entries: List<Cheat>): JSONArray = JSONArray().apply {
    for (entry in entries) {
        val writes = JSONArray()
        entry.writes.forEach { writes.put(it.packed) }
        put(JSONObject().put("group", entry.group).put("title", entry.title)
            .put("enabled", entry.enabled).put("writes", writes))
    }
}

private data class CheatSettings(
    val entries: List<Cheat> = emptyList(),
    val cloudRevision: String = "",
    val cloudOwned: List<Cheat> = emptyList(),
)

internal data class SaveInfo(
    val id: String,
    val romSha256: String,
    val slot: String,
    val createdAt: Long,
    val deviceId: String,
    val deviceName: String,
    val coreRevision: String,
    val format: String,
    val payloadSha256: String,
) {
    val isState: Boolean get() = slot != CartridgeSlot

    fun toJson() = JSONObject()
        .put("schema", 1).put("system", "fc").put("core", "fceumm")
        .put("id", id).put("romSha256", romSha256).put("slot", slot)
        .put("createdAt", createdAt).put("deviceId", deviceId).put("deviceName", deviceName)
        .put("coreRevision", coreRevision).put("format", format).put("payloadSha256", payloadSha256)

    companion object {
        fun parse(json: JSONObject): SaveInfo {
            require(json.getInt("schema") == 1 && json.getString("system") == "fc" &&
                json.getString("core") == "fceumm") { "不支持的存档协议" }
            return SaveInfo(json.getString("id"), json.getString("romSha256"), json.getString("slot"),
                json.getLong("createdAt"), json.getString("deviceId"), json.getString("deviceName"),
                json.getString("coreRevision"), json.getString("format"), json.getString("payloadSha256")).also {
                require(revisionId.matches(it.id) && hexId.matches(it.romSha256) &&
                    revisionId.matches(it.deviceId) && hexId.matches(it.payloadSha256) &&
                    it.coreRevision.matches(Regex("[0-9a-f]{40}")) &&
                    (it.slot in manualSlots || it.slot in autoSlots || it.slot == CartridgeSlot) &&
                    it.format == if (it.isState) "fceumm-libretro-state-v1" else "nes-sram-v1"
                ) { "存档元数据不合法" }
            }
        }
    }
}

internal data class SaveRecord(val info: SaveInfo, val bytes: ByteArray) {
    fun encode(): ByteArray = info.toJson().put("payload", Base64.encodeToString(bytes, Base64.NO_WRAP))
        .toString().toByteArray()

    companion object {
        fun decode(data: ByteArray): SaveRecord {
            val json = JSONObject(data.toString(Charsets.UTF_8))
            val info = SaveInfo.parse(json)
            val payload = Base64.decode(json.getString("payload"), Base64.DEFAULT)
            require(payload.size in 1..MaxSaveBytes && sha256(payload) == info.payloadSha256) { "存档校验失败" }
            return SaveRecord(info, payload)
        }
    }
}

internal enum class VideoRegion(val label: String, val coreValue: Int) {
    Auto("自动", 0), NTSC("NTSC", 1), PAL("PAL", 2)
}

internal class GameStore(private val context: Context, private val profile: CloudProfile) {
    private val regions = context.getSharedPreferences("fc_regions_${profile.scope}", Context.MODE_PRIVATE)

    fun region(game: Game): VideoRegion =
        VideoRegion.entries.firstOrNull { it.name == regions.getString(game.id, null) } ?: VideoRegion.Auto

    fun setRegion(game: Game, region: VideoRegion) {
        regions.edit().putString(game.id, region.name).apply()
    }

    private val usersDirectory = File(context.filesDir, "users")
    private val userDirectory = File(usersDirectory, profile.scope)
    private val root = File(userDirectory, "library").apply { mkdirs() }
    val deviceId: String
        get() = synchronized(deviceLock) {
            val preferences = context.getSharedPreferences("device", Context.MODE_PRIVATE)
            preferences.getString("id", null) ?: UUID.randomUUID().toString().also {
                check(preferences.edit().putString("id", it).commit())
            }
        }

    fun games(): List<Game> = root.listFiles().orEmpty().mapNotNull { folder ->
        if (!hexId.matches(folder.name)) return@mapNotNull null
        runCatching {
            val metadata = JSONObject(AtomicFile(File(folder, "game.json")).readFully().toString(Charsets.UTF_8))
            val rom = File(folder, "game.nes")
            check(rom.isFile)
            Game(folder.name, metadata.getString("title"), rom, metadata.optLong("lastPlayed"),
                metadata.optString("coverSha256"))
        }.getOrNull()
    }.sortedWith(compareByDescending<Game> { it.lastPlayed }.thenBy { it.title })

    fun cacheROM(entry: CatalogGame, bytes: ByteArray): Game {
        require(bytes.size == entry.size && bytes.size in 16..MaxRomBytes &&
            bytes.copyOfRange(0, 4).contentEquals(byteArrayOf(0x4e, 0x45, 0x53, 0x1a)) &&
            sha256(bytes) == entry.id) { "下载的游戏校验失败，请重试" }
        games().firstOrNull { it.id == entry.id }?.let { return updateMetadata(it, entry) }
        val directory = File(root, entry.id).apply { mkdirs() }
        val game = Game(entry.id, entry.title, File(directory, "game.nes"), 0, entry.coverSha256)
        atomicWrite(game.rom, bytes)
        writeGame(game)
        return game
    }

    fun refreshCatalog(entries: List<CatalogGame>): List<Game> = synchronized(fileLock) {
        val published = entries.associateBy { it.id }
        games().map { game -> published[game.id]?.let { updateMetadata(game, it) } ?: game }
    }

    fun deleteLocalGame(game: Game) = synchronized(fileLock) {
        require(hexId.matches(game.id))
        val folder = File(root, game.id)
        val coverHash = readCoverHash(folder).ifEmpty { game.coverSha256 }
        val queued = outbox().listFiles().orEmpty()
            .filter { it.name.substringAfter(".json", "-") in setOf("", ".bak", ".new") &&
                revisionId.matches(it.name.substringBefore(".json")) }
            .groupBy { it.name.substringBefore(".json") }
        for (files in queued.values) {
            if (files.any { queuedRom(it) == game.id }) {
                files.forEach { check(it.delete() || !it.exists()) { "无法清理待上传存档" } }
            }
        }
        if (hexId.matches(coverHash) && !coverUsedByAnotherGame(coverHash, folder)) {
            val cover = coverFile(coverHash)
            AtomicFile(cover).delete()
            check(!cover.exists() && !File(cover.path + ".bak").exists() && !File(cover.path + ".new").exists()) {
                "无法清理游戏封面"
            }
        }
        val rom = File(folder, "game.nes")
        val metadata = File(folder, "game.json")
        val error = "无法删除本地游戏文件，请重试"
        // Keep the list entry available if deleting the related files fails partway through.
        if (folder.exists()) {
            val related = checkNotNull(folder.listFiles()) { error }
            check(related.filter { it != rom && it != metadata }.all { it.deleteRecursively() }) { error }
            check(rom.delete() || !rom.exists()) { error }
            check(metadata.delete() || !metadata.exists()) { error }
            check(folder.delete()) { error }
        }
    }

    private fun queuedRom(file: File): String? = runCatching {
        JsonReader(file.bufferedReader()).use { reader ->
            reader.beginObject()
            while (reader.hasNext()) {
                if (reader.nextName() == "romSha256") return@use reader.nextString()
                reader.skipValue()
            }
            null
        }
    }.getOrNull()

    private fun readCoverHash(folder: File): String = runCatching {
        JSONObject(AtomicFile(File(folder, "game.json")).readFully().toString(Charsets.UTF_8))
            .optString("coverSha256")
    }.getOrDefault("")

    private fun coverUsedByAnotherGame(hash: String, excluded: File): Boolean =
        usersDirectory.listFiles().orEmpty().any { user ->
            File(user, "library").listFiles().orEmpty().any { folder ->
                folder != excluded && hexId.matches(folder.name) &&
                    File(folder, "game.nes").isFile && readCoverHash(folder) == hash
            }
        }

    private fun updateMetadata(game: Game, info: CatalogGame): Game {
        val updated = game.copy(title = info.title, coverSha256 = info.coverSha256)
        if (updated != game) writeGame(updated)
        return updated
    }

    fun cover(sha: String): ByteArray? = synchronized(fileLock) {
        if (!hexId.matches(sha)) return@synchronized null
        runCatching {
            AtomicFile(coverFile(sha)).openRead().use { it.readLimited(MaxCoverBytes) }
        }.getOrNull()
    }

    fun cacheCover(sha: String, bytes: ByteArray, downloaded: Game?) = synchronized(fileLock) {
        if (downloaded != null && !downloaded.rom.isFile) return@synchronized
        require(bytes.size in 1..MaxCoverBytes && sha256(bytes) == sha) { "封面校验失败" }
        atomicWrite(coverFile(sha), bytes)
    }

    private fun coverFile(sha: String) = File(File(context.cacheDir, "game-covers").apply { mkdirs() }, sha)

    fun readCheats(game: Game): List<Cheat> = synchronized(fileLock) {
        readCheatSettings(game).entries
    }

    fun cloudCheatRevision(game: Game): String = synchronized(fileLock) { readCheatSettings(game).cloudRevision }

    fun writeCheats(game: Game, cheats: List<Cheat>) = synchronized(fileLock) {
        val existing = runCatching { readCheatSettings(game) }.getOrDefault(CheatSettings())
        writeCheatSettings(game, existing.copy(entries = cheats))
    }

    fun syncCloudCheats(game: Game, pack: CloudCheats) = synchronized(fileLock) {
        val previous = readCheatSettings(game)
        if (previous.cloudRevision == pack.revision) return@synchronized
        val local = previous.entries.filterNot { old -> previous.cloudOwned.any { it.sameCode(old) } }
        val offered = pack.entries.filterNot { cloud -> local.any { it.sameCode(cloud) } }
        val effective = offered.map { incoming ->
            incoming.copy(enabled = previous.entries.firstOrNull { it.sameCode(incoming) }?.enabled ?: false)
        }
        val combined = local + effective
        writeCheatSettings(game, CheatSettings(combined, pack.revision, offered))
    }

    private fun readCheatSettings(game: Game): CheatSettings {
        val file = File(game.rom.parentFile, "cheats.json")
        if (!file.exists() && !File(file.path + ".bak").exists()) return CheatSettings()
        val data = AtomicFile(file).openRead().use { it.readLimited(1024 * 1024) }.toString(Charsets.UTF_8)
        if (data.trimStart().startsWith("[")) return CheatSettings(decodeCheatEntries(JSONArray(data)))
        val json = JSONObject(data)
        require(json.getInt("schema") == 1) { "金手指配置版本不受支持" }
        return CheatSettings(decodeCheatEntries(json.getJSONArray("entries")),
            json.getString("cloudRevision"), decodeCheatEntries(json.getJSONArray("cloudOwned")))
    }

    private fun writeCheatSettings(game: Game, settings: CheatSettings) {
        require(settings.entries.size <= MaxCheatEntries) { "金手指最多保存 $MaxCheatEntries 项" }
        val saved = JSONObject().put("schema", 1)
            .put("entries", encodeCheatEntries(settings.entries))
            .put("cloudRevision", settings.cloudRevision)
            .put("cloudOwned", encodeCheatEntries(settings.cloudOwned))
        atomicWrite(File(game.rom.parentFile, "cheats.json"), saved.toString().toByteArray())
    }

    fun markPlayed(game: Game) = writeGame(game.copy(lastPlayed = System.currentTimeMillis()))

    fun info(game: Game, slot: String): SaveInfo? = runCatching { read(game, slot)?.info }.getOrNull()

    fun read(game: Game, slot: String): SaveRecord? = synchronized(fileLock) {
        val file = slotFile(game, slot)
        if (!file.exists() && !File(file.path + ".bak").exists()) return@synchronized null
        val save = SaveRecord.decode(AtomicFile(file).openRead().use { it.readLimited(MaxSaveDocument) })
        require(save.info.romSha256 == game.id && save.info.slot == slot) { "存档与游戏或槽位不符" }
        save
    }

    fun write(game: Game, slot: String, bytes: ByteArray, preview: ByteArray? = null) {
        require(bytes.size in 1..MaxSaveBytes)
        val info = SaveInfo(UUID.randomUUID().toString(), game.id, slot, System.currentTimeMillis(),
            deviceId, android.os.Build.MODEL.take(128), BuildConfig.CORE_COMMIT,
            if (slot == CartridgeSlot) "nes-sram-v1" else "fceumm-libretro-state-v1", sha256(bytes))
        val record = SaveRecord(info, bytes)
        val data = record.encode()
        // A queued revision has its own immutable ID, even if the slot changes again.
        atomicWrite(slotFile(game, slot), data)
        if (preview != null) {
            runCatching {
                atomicWrite(previewFile(game, slot), JSONObject().put("id", info.id)
                    .put("png", Base64.encodeToString(preview, Base64.NO_WRAP)).toString().toByteArray())
            }
        }
        if (slot in autoSlots) autoOverride(game).delete()
        enqueue(record)
        if (CloudProfile.read(context)?.scope == profile.scope) CloudJob.schedule(context)
    }

    fun thumbnail(game: Game, info: SaveInfo): ByteArray? = runCatching {
        val data = JSONObject(AtomicFile(previewFile(game, info.slot)).readFully().toString(Charsets.UTF_8))
        if (data.getString("id") != info.id) null else Base64.decode(data.getString("png"), Base64.DEFAULT)
    }.getOrNull()

    fun preferredAutoRevision(game: Game): String? = runCatching {
        AtomicFile(autoOverride(game)).readFully().toString(Charsets.UTF_8)
    }.getOrNull()

    fun installCloud(game: Game, record: SaveRecord) {
        require(record.info.romSha256 == game.id) { "存档与当前 ROM 不符" }
        require(!record.info.isState || record.info.coreRevision == BuildConfig.CORE_COMMIT) {
            "该即时档需要另一个模拟器核心版本"
        }
        val file = slotFile(game, record.info.slot)
        // Keep the local slot's last revision when the user explicitly restores from cloud.
        read(game, record.info.slot)?.let { previous ->
            if (previous.info.id != record.info.id) {
                atomicWrite(File(file.parentFile, "${record.info.slot}.previous"), previous.encode())
                enqueue(previous)
            }
        }
        atomicWrite(file, record.encode())
        if (record.info.slot in autoSlots) atomicWrite(autoOverride(game), record.info.id.toByteArray())
        if (CloudProfile.read(context)?.scope == profile.scope) CloudJob.schedule(context)
    }

    private fun enqueue(record: SaveRecord) {
        atomicWrite(File(outbox(), "${record.info.id}.json"), record.encode())
    }

    fun outbox(): File = File(userDirectory, "cloud-outbox").apply { mkdirs() }

    fun readPendingSave(file: File): ByteArray? = synchronized(fileLock) {
        if (!file.isFile) return@synchronized null
        AtomicFile(file).openRead().use { it.readLimited(MaxSaveDocument) }
    }

    private fun writeGame(game: Game) = atomicWrite(File(game.rom.parentFile, "game.json"),
        JSONObject().put("title", game.title).put("lastPlayed", game.lastPlayed)
            .put("coverSha256", game.coverSha256).toString().toByteArray())

    private fun slotFile(game: Game, slot: String): File {
        require(slot in manualSlots || slot in autoSlots || slot == CartridgeSlot)
        return File(File(game.rom.parentFile, "saves").apply { mkdirs() }, "$slot.json")
    }

    private fun previewFile(game: Game, slot: String): File =
        File(slotFile(game, slot).parentFile, "$slot.preview")

    private fun autoOverride(game: Game): File = File(slotFile(game, autoSlots.first()).parentFile, "auto.preferred")

    companion object {
        private val deviceLock = Any()

        private fun atomicWrite(file: File, bytes: ByteArray) = synchronized(fileLock) {
            val target = AtomicFile(file)
            val stream = target.startWrite()
            try {
                stream.write(bytes)
                target.finishWrite(stream)
            } catch (failure: Throwable) {
                target.failWrite(stream)
                throw failure
            }
        }

        private val fileLock = Any()
    }
}
