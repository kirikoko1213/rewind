package dev.gamesimulation.fc

import android.content.Context
import android.content.Intent
import android.content.pm.PackageInfo
import android.content.pm.PackageManager
import android.content.pm.Signature
import android.net.Uri
import android.os.Build
import android.provider.Settings
import android.util.Base64
import androidx.core.content.FileProvider
import androidx.core.content.pm.PackageInfoCompat
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import org.json.JSONObject
import java.io.File
import java.net.HttpURLConnection
import java.net.URI
import java.security.MessageDigest
import java.security.cert.CertificateFactory

private const val MaxApkBytes = 512L * 1024 * 1024
private val ApkDigest = Regex("[a-f0-9]{64}")
private val NumericVersion = Regex("(0|[1-9][0-9]{0,8})\\.(0|[1-9][0-9]{0,8})\\.(0|[1-9][0-9]{0,8})")

internal data class AppRelease(
    val code: Int,
    val version: String,
    val notes: String,
    val size: Long,
    val sha256: String,
)

internal class UpdateCheckException(message: String) : Exception(message)

internal object AppUpdates {
    val enabled: Boolean get() = BuildConfig.UPDATE_BASE_URL.isNotEmpty()

    fun check(context: Context): AppRelease? {
        val url = URI("${BuildConfig.UPDATE_BASE_URL}/latest.json")
        return response(url, "application/json") { connection ->
            when (val status = connection.responseCode) {
                200 -> Unit
                404 -> return@response null
                403 -> throw UpdateCheckException("OSS 更新清单无法公开读取（403）")
                else -> throw UpdateCheckException("读取 OSS 更新清单失败（HTTP $status）")
            }
            val envelope = JSONObject(connection.inputStream.use { it.readLimited(32 * 1024) }.toString(Charsets.UTF_8))
            val payload = Base64.decode(envelope.getString("payload"), Base64.NO_WRAP)
            val signature = Base64.decode(envelope.getString("signature"), Base64.NO_WRAP)
            if (!verifyManifest(context, payload, signature)) {
                throw UpdateCheckException("更新清单签名无效")
            }
            val result = JSONObject(payload.toString(Charsets.UTF_8))
            val code = result.getInt("versionCode")
            val size = result.getLong("size")
            val digest = result.getString("sha256")
            val version = result.getString("versionName")
            check(result.getInt("schema") == 1 && result.getString("packageName") == context.packageName)
            check(code in 1..2_100_000_000 && size in 1..MaxApkBytes && ApkDigest.matches(digest) && NumericVersion.matches(version))
            if (code <= BuildConfig.VERSION_CODE) return@response null
            AppRelease(code, version, result.optString("notes"), size, digest)
        }
    }

    private fun verifyManifest(context: Context, payload: ByteArray, signature: ByteArray): Boolean {
        val certificateFactory = CertificateFactory.getInstance("X.509")
        return signers(installedPackage(context)).any { signer ->
            val key = certificateFactory.generateCertificate(signer.toByteArray().inputStream()).publicKey
            val algorithm = when (key.algorithm) {
                "RSA" -> "SHA256withRSA"
                "EC" -> "SHA256withECDSA"
                else -> return@any false
            }
            java.security.Signature.getInstance(algorithm).apply {
                initVerify(key)
                update(payload)
            }.verify(signature)
        }
    }

    suspend fun download(context: Context, release: AppRelease): File {
        val directory = File(context.cacheDir, "updates")
        check(directory.isDirectory || directory.mkdirs())
        val temporary = File.createTempFile("download-", ".apk", directory)
        val apk = File(directory, "update.apk")
        try {
            val downloadUrl = URI("${BuildConfig.UPDATE_BASE_URL}/packages/${release.code}-${release.sha256}.apk")
            response(downloadUrl, "application/vnd.android.package-archive") { connection ->
                saveApk(connection, temporary, release)
            }
            verifyPackage(context, temporary, release)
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
    private fun verifyPackage(context: Context, apk: File, release: AppRelease) {
        val manager = context.packageManager
        val flags = if (Build.VERSION.SDK_INT >= 28) PackageManager.GET_SIGNING_CERTIFICATES else PackageManager.GET_SIGNATURES
        val candidate = checkNotNull(manager.getPackageArchiveInfo(apk.absolutePath, flags))
        val expectedSigners = signers(installedPackage(context))
        check(candidate.packageName == context.packageName &&
            PackageInfoCompat.getLongVersionCode(candidate) == release.code.toLong() &&
            candidate.versionName == release.version &&
            expectedSigners.isNotEmpty() && signers(candidate) == expectedSigners) { "安装包身份验证失败" }
    }

    @Suppress("DEPRECATION")
    private fun installedPackage(context: Context): PackageInfo {
        val flags = if (Build.VERSION.SDK_INT >= 28) PackageManager.GET_SIGNING_CERTIFICATES else PackageManager.GET_SIGNATURES
        return context.packageManager.getPackageInfo(context.packageName, flags)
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
            if (accept == "application/json") {
                connection.useCaches = false
                connection.setRequestProperty("Cache-Control", "no-cache")
            }
            return read(connection)
        } finally {
            connection.disconnect()
        }
    }
}
