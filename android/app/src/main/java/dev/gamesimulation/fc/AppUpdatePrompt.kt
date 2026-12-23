package dev.gamesimulation.fc

import android.text.format.Formatter
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File

@Composable
internal fun AppUpdatePrompt(manualCheck: Int, canShow: Boolean, notify: (String) -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var release by remember { mutableStateOf<AppRelease?>(null) }
    var download by remember { mutableStateOf<Job?>(null) }
    var apk by remember { mutableStateOf<File?>(null) }
    var feedback by remember { mutableStateOf<String?>(null) }

    LaunchedEffect(manualCheck) {
        val result = withContext(Dispatchers.IO) { runCatching { AppUpdates.check(context) } }
        result.onSuccess { available ->
            if (release != available) {
                release = available
                apk = null
                feedback = null
            }
            if (manualCheck > 0 && available == null) notify("当前已是最新版本")
        }.onFailure { failure ->
            if (manualCheck > 0) notify(
                (failure as? UpdateCheckException)?.message ?: "检查更新失败，请重试",
            )
        }
    }

    val available = release ?: return
    if (!canShow) return

    fun dismiss() {
        download?.cancel()
        release = null
        apk = null
        feedback = null
    }

    AlertDialog(
        onDismissRequest = ::dismiss,
        title = { Text("发现新版本 ${available.version}") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(Formatter.formatFileSize(context, available.size))
                if (available.notes.isNotBlank()) {
                    Text(available.notes, Modifier.heightIn(max = 180.dp).verticalScroll(rememberScrollState()))
                }
                if (download != null) LinearProgressIndicator(Modifier.fillMaxWidth())
                feedback?.let { Text(it, color = MaterialTheme.colorScheme.onSurfaceVariant) }
            }
        },
        confirmButton = {
            TextButton(enabled = download == null, onClick = {
                val ready = apk
                if (ready != null) {
                    runCatching { AppUpdates.install(context, ready) }
                        .onSuccess { if (it) dismiss() else feedback = "允许从此应用安装后，返回并再次点击安装。" }
                        .onFailure { feedback = "无法打开系统安装器" }
                } else {
                    feedback = null
                    download = scope.launch {
                        try {
                            apk = withContext(Dispatchers.IO) { AppUpdates.download(context, available) }
                        } catch (cancelled: CancellationException) {
                            throw cancelled
                        } catch (_: Exception) {
                            feedback = "下载或校验失败，请重试。"
                        } finally {
                            download = null
                        }
                    }
                }
            }) { Text(if (apk == null) "下载更新" else "安装") }
        },
        dismissButton = { TextButton(onClick = ::dismiss) { Text(if (download == null) "稍后" else "取消下载") } },
    )
}
