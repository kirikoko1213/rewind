package dev.gamesimulation.fc

import android.app.job.JobInfo
import android.app.job.JobParameters
import android.app.job.JobScheduler
import android.app.job.JobService
import android.content.ComponentName
import android.content.Context
import android.util.AtomicFile
import org.json.JSONObject
import java.net.HttpURLConnection
import java.net.URI
import java.util.concurrent.FutureTask

internal data class CloudProfile(val endpoint: String, val token: String) {
    val scope: String get() = sha256("$endpoint\n$token".toByteArray())

    fun write(context: Context) = context.getSharedPreferences("cloud", Context.MODE_PRIVATE).edit()
        .putString("url", endpoint).putString("token", token).commit()

    companion object {
        fun create(endpoint: String, token: String): CloudProfile {
            val uri = URI(endpoint.trim().trimEnd('/'))
            val debugLocal = BuildConfig.DEBUG && uri.scheme == "http" &&
                uri.host in setOf("localhost", "127.0.0.1", "10.0.2.2")
            require((uri.scheme == "https" || debugLocal) && uri.host != null &&
                uri.rawUserInfo == null && uri.rawQuery == null && uri.rawFragment == null) {
                "请输入有效的 HTTPS 服务地址"
            }
            val secret = token.trim()
            require(secret.matches(Regex("[A-Za-z0-9_-]{32,128}"))) { "访问令牌格式不正确" }
            return CloudProfile(uri.toASCIIString(), secret)
        }

        fun read(context: Context): CloudProfile? {
            val storage = context.getSharedPreferences("cloud", Context.MODE_PRIVATE)
            val endpoint = storage.getString("url", null) ?: return null
            val token = storage.getString("token", null) ?: return null
            return runCatching { create(endpoint, token) }.getOrNull()
        }

        fun disconnect(context: Context) {
            context.getSharedPreferences("cloud", Context.MODE_PRIVATE).edit().clear().commit()
            context.getSystemService(JobScheduler::class.java).cancel(CloudJob.Id)
        }
    }
}

internal data class CatalogGame(
    val id: String, val title: String, val size: Int,
    val gameId: String = "", val coverSha256: String = "", val cheatRevision: String = "",
)

internal data class CloudCheats(val revision: String, val entries: List<Cheat>)

internal const val MaxCoverBytes = 5 * 1024 * 1024

internal class CloudApi(private val profile: CloudProfile) {
    fun check() { request("/v1/account") }

    fun games(): List<CatalogGame> {
        val list = JSONObject(request("/v1/games").toString(Charsets.UTF_8)).getJSONArray("games")
        return (0 until list.length()).map { index ->
            val item = list.getJSONObject(index)
            val id = item.getString("id")
            val size = item.getInt("size")
            require(id.matches(Regex("[0-9a-f]{64}")) && size in 16..MaxRomBytes) { "云端游戏目录无效" }
            val gameId = item.optString("gameId")
            val cover = item.optString("coverSha256")
            val cheats = item.optString("cheatRevision")
            require(gameId.isEmpty() || gameId.matches(Regex("[0-9a-f]{32}"))) { "云端游戏 ID 无效" }
            require(listOf(cover, cheats).all { it.isEmpty() || it.matches(Regex("[0-9a-f]{64}")) }) {
                "云端游戏资源版本无效"
            }
            CatalogGame(id, item.getString("title"), size, gameId, cover, cheats)
        }.distinctBy { it.id }
    }

    fun rom(game: CatalogGame): ByteArray =
        request("/v1/games/${game.id}/rom", limit = game.size, accept = "application/octet-stream", asset = true)

    fun cover(game: CatalogGame): ByteArray =
        request("/v1/games/${game.id}/cover", limit = MaxCoverBytes, accept = "image/*", asset = true)

    fun cheats(game: CatalogGame): CloudCheats {
        if (game.cheatRevision.isEmpty()) return CloudCheats("", emptyList())
        val document = request("/v1/games/${game.id}/cheats", limit = 1024 * 1024)
        val json = JSONObject(document.toString(Charsets.UTF_8))
        val revision = json.getString("revision")
        require(revision == game.cheatRevision) { "金手指版本已更新，请刷新游戏库" }
        return CloudCheats(revision, decodeCheatEntries(json.getJSONArray("entries")).map { it.copy(enabled = false) })
    }

    fun list(game: Game, slot: String): List<SaveInfo> {
        val document = request("/v1/saves?romSha256=${game.id}&slot=$slot")
        val list = JSONObject(document.toString(Charsets.UTF_8)).getJSONArray("saves")
        return (0 until list.length()).map { SaveInfo.parse(list.getJSONObject(it)) }
    }

    fun get(id: String): SaveRecord = SaveRecord.decode(request("/v1/saves/$id"))

    fun put(data: ByteArray, id: String) { request("/v1/saves/$id", data) }

    private fun request(
        path: String, upload: ByteArray? = null, limit: Int = MaxSaveDocument, accept: String = "application/json",
        asset: Boolean = false,
    ): ByteArray {
        val connection = URI(profile.endpoint + path).toURL().openConnection() as HttpURLConnection
        try {
            connection.instanceFollowRedirects = false
            connection.connectTimeout = 10_000
            connection.readTimeout = 15_000
            connection.setRequestProperty("Authorization", "Bearer ${profile.token}")
            connection.setRequestProperty("Accept", accept)
            if (upload != null) {
                connection.requestMethod = "PUT"
                connection.doOutput = true
                connection.setFixedLengthStreamingMode(upload.size)
                connection.setRequestProperty("Content-Type", "application/json")
                connection.outputStream.use { it.write(upload) }
            }
            val status = connection.responseCode
            if (asset && status == 307) {
                val location = checkNotNull(connection.getHeaderField("Location")) { "下载地址缺失" }
                return readAsset(location, limit, accept)
            }
            if (status == 401) error("云端访问令牌无效")
            if (status !in 200..299) error("云端请求失败（$status）")
            return connection.inputStream.use { it.readLimited(limit) }
        } finally {
            connection.disconnect()
        }
    }

    private fun readAsset(location: String, limit: Int, accept: String): ByteArray {
        val uri = URI(location)
        val debugLocal = BuildConfig.DEBUG && uri.scheme == "http" &&
            uri.host in setOf("localhost", "127.0.0.1", "10.0.2.2")
        require((uri.scheme == "https" || debugLocal) && uri.host != null &&
            uri.rawUserInfo == null && uri.rawFragment == null) { "云端资源的下载地址无效" }
        val download = uri.toURL().openConnection() as HttpURLConnection
        try {
            download.instanceFollowRedirects = false
            download.connectTimeout = 10_000
            download.readTimeout = 30_000
            download.setRequestProperty("Accept", accept)
            val status = download.responseCode
            check(status == 200) { "资源下载失败（$status）" }
            return download.inputStream.use { it.readLimited(limit) }
        } finally {
            download.disconnect()
        }
    }
}

internal class CloudOutbox(private val context: Context, private val profile: CloudProfile) {
    private val directory = GameStore(context).outbox(profile)

    fun pending() = directory.listFiles().orEmpty().filter { it.extension == "json" }
        .sortedBy { it.lastModified() }

    fun upload(limit: Int = Int.MAX_VALUE): Boolean {
        val api = CloudApi(profile)
        for (file in pending().take(limit)) {
            if (Thread.currentThread().isInterrupted || CloudProfile.read(context) != profile) return false
            val sent = runCatching {
                val data = AtomicFile(file).openRead().use { it.readLimited(MaxSaveDocument) }
                api.put(data, file.nameWithoutExtension)
                file.delete() || !file.exists()
            }.getOrDefault(false)
            if (!sent && file.exists()) return false
        }
        return true
    }
}

class CloudJob : JobService() {
    private var work: FutureTask<Unit>? = null
    private var running: JobParameters? = null

    override fun onStartJob(params: JobParameters): Boolean {
        val profile = CloudProfile.read(this) ?: return false
        running = params
        val task = FutureTask {
            val outbox = CloudOutbox(this, profile)
            val retry = !outbox.upload()
            mainExecutorCompat {
                if (running !== params) return@mainExecutorCompat
                work = null
                running = null
                jobFinished(params, retry)
                if (!retry && outbox.pending().isNotEmpty()) schedule(this)
            }
        }
        work = task
        Thread(task, "FC cloud saves").start()
        return true
    }

    override fun onStopJob(params: JobParameters): Boolean {
        work?.cancel(true)
        work = null
        running = null
        return true
    }

    private fun mainExecutorCompat(block: () -> Unit) {
        android.os.Handler(mainLooper).post(block)
    }

    companion object {
        const val Id = 4101

        fun schedule(context: Context) {
            if (CloudProfile.read(context) == null) return
            val scheduler = context.getSystemService(JobScheduler::class.java)
            if (scheduler.getPendingJob(Id) != null) return
            scheduler.schedule(JobInfo.Builder(Id, ComponentName(context, CloudJob::class.java))
                .setRequiredNetworkType(JobInfo.NETWORK_TYPE_ANY)
                .setPersisted(true)
                .build())
        }
    }
}
