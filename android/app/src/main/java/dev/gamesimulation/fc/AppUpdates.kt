package dev.gamesimulation.fc

import android.content.Context
import android.content.Intent
import android.content.pm.PackageInfo
import android.content.pm.PackageManager
import android.content.pm.Signature
import android.net.Uri
import android.os.Build
import android.provider.Settings
import androidx.core.content.FileProvider
import androidx.core.content.pm.PackageInfoCompat
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import org.json.JSONObject
import java.io.File
import java.net.HttpURLConnection
import java.net.URI
import java.security.MessageDigest

private const val UpdateAppKey = "rewind-android"
private const val UpdateDownloadHost = "oss.kinokoko.online"
private const val MaxApkBytes = 512L * 1024 * 1024
private val DownloadPath = Regex("/service/updates/download/[a-z0-9][a-z0-9._~-]*")
private val ApkDigest = Regex("[a-f0-9]{64}")

internal data class AppRelease(
    val code: Int,
    val version: String,
    val notes: String,
    val size: Long,
    val sha256: String,
    val downloadPath: String,
)

internal object AppUpdates {
    val enabled: Boolean get() = BuildConfig.UPDATE_BASE_URL.isNotEmpty()

    fun check(): AppRelease? {
        val url = URI("${BuildConfig.UPDATE_BASE_URL}/service/updates/check?appKey=$UpdateAppKey&versionCode=${BuildConfig.VERSION_CODE}")
        return response(url, "application/json") { connection ->
            check(connection.responseCode == 200)
            val result = JSONObject(connection.inputStream.use { it.readLimited(128 * 1024) }.toString(Charsets.UTF_8))
            check(result.get("hasUpdate") is Boolean)
            if (!result.getBoolean("hasUpdate")) return@response null
            val code = result.getInt("versionCode")
            val size = result.getLong("size")
            val digest = result.getString("sha256")
            val path = result.getString("downloadUrl")
            check(result.getString("appKey") == UpdateAppKey && code > BuildConfig.VERSION_CODE)
            check(size in 1..MaxApkBytes && ApkDigest.matches(digest) && DownloadPath.matches(path))
            AppRelease(code, result.getString("versionName"), result.optString("notes"), size, digest, path)
        }
    }

    suspend fun download(context: Context, release: AppRelease): File {
        val directory = File(context.cacheDir, "updates")
        check(directory.isDirectory || directory.mkdirs())
        val temporary = File.createTempFile("download-", ".apk", directory)
        val apk = File(directory, "update.apk")
        try {
            val downloadUrl = URI(BuildConfig.UPDATE_BASE_URL + release.downloadPath)
            response(downloadUrl, "application/vnd.android.package-archive") { connection ->
                when (connection.responseCode) {
                    200 -> saveApk(connection, temporary, release)
                    302 -> {
                        val location = URI(checkNotNull(connection.getHeaderField("Location")))
                        val defaultPort = if (location.scheme == "https") 443 else 80
                        check(location.scheme in setOf("http", "https") &&
                            location.host.equals(UpdateDownloadHost, ignoreCase = true) &&
                            location.port in setOf(-1, defaultPort) && location.rawUserInfo == null &&
                            location.rawFragment == null)
                        response(location, "application/vnd.android.package-archive") { redirected ->
                            saveApk(redirected, temporary, release)
                        }
                    }
                    else -> error("安装包下载失败")
                }
            }
            verifyPackage(context, temporary, release.code)
            currentCoroutineContext().ensureActive()
            check(temporary.renameTo(apk))
            return apk
        } finally {
            temporary.delete()
        }
    }

    fun install(context: Context, apk: File): Boolean {
        if (!context.packageManager.canRequestPackageInstalls()) {
            context.startActivity(Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:${context.packageName}")))
            return false
        }
        val uri = FileProvider.getUriForFile(context, "${context.packageName}.updates", apk)
        context.startActivity(Intent(Intent.ACTION_VIEW).apply {
            setDataAndType(uri, "application/vnd.android.package-archive")
            addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        })
        return true
    }

    private suspend fun saveApk(connection: HttpURLConnection, file: File, release: AppRelease) {
        check(connection.responseCode == 200)
        val digest = MessageDigest.getInstance("SHA-256")
        var total = 0L
        connection.inputStream.use { input ->
            file.outputStream().buffered().use { output ->
                val buffer = ByteArray(32 * 1024)
                while (true) {
                    currentCoroutineContext().ensureActive()
                    val count = input.read(buffer)
                    if (count < 0) break
                    total += count
                    check(total <= release.size)
                    digest.update(buffer, 0, count)
                    output.write(buffer, 0, count)
                }
            }
        }
        check(total == release.size && digest.digest().joinToString("") { "%02x".format(it) } == release.sha256)
    }

    @Suppress("DEPRECATION")
    private fun verifyPackage(context: Context, apk: File, expectedVersion: Int) {
        val manager = context.packageManager
        val flags = if (Build.VERSION.SDK_INT >= 28) PackageManager.GET_SIGNING_CERTIFICATES else PackageManager.GET_SIGNATURES
        val candidate = checkNotNull(manager.getPackageArchiveInfo(apk.absolutePath, flags))
        val installed = manager.getPackageInfo(context.packageName, flags)
        val expectedSigners = signers(installed)
        check(candidate.packageName == context.packageName &&
            PackageInfoCompat.getLongVersionCode(candidate) == expectedVersion.toLong() &&
            expectedSigners.isNotEmpty() && signers(candidate) == expectedSigners) { "安装包身份验证失败" }
    }

    @Suppress("DEPRECATION")
    private fun signers(info: PackageInfo): Set<Signature> =
        if (Build.VERSION.SDK_INT >= 28) info.signingInfo?.apkContentsSigners.orEmpty().toSet()
        else info.signatures.orEmpty().toSet()

    private inline fun <T> response(url: URI, accept: String, read: (HttpURLConnection) -> T): T {
        val connection = url.toURL().openConnection() as HttpURLConnection
        try {
            connection.instanceFollowRedirects = false
            connection.connectTimeout = 5_000
            connection.readTimeout = if (accept == "application/json") 10_000 else 30_000
            connection.setRequestProperty("Accept", accept)
            return read(connection)
        } finally {
            connection.disconnect()
        }
    }
}
