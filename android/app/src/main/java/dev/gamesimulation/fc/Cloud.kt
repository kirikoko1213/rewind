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

private fun URI.isWebAddress(): Boolean =
    (scheme.equals("http", ignoreCase = true) || scheme.equals("https", ignoreCase = true)) &&
        host != null && rawUserInfo == null && rawFragment == null

internal data class CloudProfile(
    val userId: String, val username: String, val session: String, val expiresAt: Long,
) {
    val endpoint: String get() = BuildConfig.CLOUD_BASE_URL
    val scope: String get() = sha256("$endpoint\n$userId".toByteArray())

    fun write(context: Context) = synchronized(lock) {
        if (this != read(context)) context.getSystemService(JobScheduler::class.java).cancel(CloudJob.Id)
        preferences(context).edit().putString("url", endpoint).putString("userId", userId)
            .putString("username", username).putString("session", session).putLong("expiresAt", expiresAt).commit()
    }

    companion object {
        private val lock = Any()

        fun preferences(context: Context) = context.getSharedPreferences("cloud-session", Context.MODE_PRIVATE)

        fun read(context: Context): CloudProfile? = synchronized(lock) {
            val storage = preferences(context)
            val expiresAt = storage.getLong("expiresAt", 0)
            if (storage.getString("url", null) != BuildConfig.CLOUD_BASE_URL || expiresAt <= System.currentTimeMillis()) {
                return@synchronized null
            }
            CloudProfile(storage.getString("userId", null) ?: return@synchronized null,
                storage.getString("username", null) ?: return@synchronized null,
                storage.getString("session", null) ?: return@synchronized null, expiresAt)
        }

        fun disconnect(context: Context, profile: CloudProfile) = synchronized(lock) {
            val storage = preferences(context)
            if (storage.getString("session", null) != profile.session) return@synchronized
            storage.edit().clear().commit()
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

internal class CloudApi(private val context: Context, private val profile: CloudProfile? = null) {
    fun authenticate(username: String, password: String, register: Boolean): CloudProfile {
        val body = JSONObject().put("username", username).put("password", password).toString().toByteArray()
        val path = if (register) "/v1/auth/register" else "/v1/auth/login"
        val json = JSONObject(request(path, body, limit = 8192, method = "POST").toString(Charsets.UTF_8))
        val user = json.getJSONObject("user")
        val account = CloudProfile(user.getString("id"), user.getString("username"),
            json.getString("session"), json.getLong("expiresAt"))
        require(account.userId.matches(Regex("[0-9a-f]{32}")) && account.session.matches(Regex("[0-9a-f]{64}")) &&
            account.username.matches(Regex("[a-z0-9_]{3,32}")) && account.expiresAt > System.currentTimeMillis()) {
            "服务端返回的会话无效"
        }
        return account
    }

    fun logout() { request("/v1/auth/logout", method = "POST", limit = 8192) }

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

    fun put(data: ByteArray, id: String) { request("/v1/saves/$id", data, method = "PUT") }

    private fun request(
        path: String, upload: ByteArray? = null, limit: Int = MaxSaveDocument, accept: String = "application/json",
        asset: Boolean = false, method: String = "GET",
    ): ByteArray {
        check(BuildConfig.CLOUD_BASE_URL.isNotEmpty()) { "当前安装包未配置云端服务" }
        val connection = URI(BuildConfig.CLOUD_BASE_URL + path).toURL().openConnection() as HttpURLConnection
        try {
            connection.instanceFollowRedirects = false
            connection.connectTimeout = 10_000
            connection.readTimeout = 15_000
            connection.requestMethod = method
            profile?.let { connection.setRequestProperty("Authorization", "Bearer ${it.session}") }
            connection.setRequestProperty("Accept", accept)
            if (upload != null) {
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
            if (status == 401) {
                if (profile == null) error("用户名或密码错误")
                CloudProfile.disconnect(context, profile)
                error("登录已失效，请重新登录")
            }
            if (profile == null && status == 400) error("用户名需为 3–32 位字母、数字或下划线，密码至少 8 个字符")
            if (profile == null && status == 409) error("该用户名已注册")
            if (status == 429) error("操作过于频繁，请稍后重试")
            if (status == 204) return ByteArray(0)
            if (status !in 200..299) error("云端请求失败（$status）")
            return connection.inputStream.use { it.readLimited(limit) }
        } finally {
            connection.disconnect()
        }
    }

    private fun readAsset(location: String, limit: Int, accept: String): ByteArray {
        val uri = URI(location)
        require(uri.isWebAddress()) { "云端资源的下载地址无效" }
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
    private val directory = GameStore(context, profile).outbox()

    fun pending() = directory.listFiles().orEmpty().filter { it.extension == "json" }
        .sortedBy { it.lastModified() }

    fun upload(limit: Int = Int.MAX_VALUE): Boolean {
        val api = CloudApi(context, profile)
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
            val retry = !outbox.upload() && CloudProfile.read(this) == profile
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
