package dev.gamesimulation.fc

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeContentPadding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

@Composable
internal fun AccountSignIn(onSignedIn: (CloudProfile) -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val configured = BuildConfig.CLOUD_BASE_URL.isNotEmpty()
    var registering by remember { mutableStateOf(false) }
    var username by remember { mutableStateOf("") }
    var password by remember { mutableStateOf("") }
    var confirmation by remember { mutableStateOf("") }
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableStateOf<String?>(null) }

    Box(Modifier.fillMaxSize().safeContentPadding().imePadding().padding(20.dp), contentAlignment = Alignment.Center) {
        Column(Modifier.widthIn(max = 400.dp).verticalScroll(rememberScrollState()),
            verticalArrangement = Arrangement.spacedBy(10.dp)) {
            Text("FC 游戏库", style = MaterialTheme.typography.headlineSmall)
            Text(if (registering) "注册账号" else "登录账号", style = MaterialTheme.typography.titleMedium)
            OutlinedTextField(username, { username = it }, Modifier.fillMaxWidth(),
                enabled = !busy, singleLine = true, label = { Text("用户名") },
                supportingText = if (registering) {{ Text("3–32 位字母、数字或下划线") }} else null)
            PasswordField(password, { password = it }, "密码", !busy)
            if (registering) {
                Text("密码至少 8 个字符", style = MaterialTheme.typography.bodySmall)
                PasswordField(confirmation, { confirmation = it }, "确认密码", !busy)
            }
            if (!configured) Text("当前安装包未配置云端服务。", color = MaterialTheme.colorScheme.error)
            error?.let { Text(it, color = MaterialTheme.colorScheme.error) }
            Button(enabled = configured && !busy && username.isNotBlank() && password.isNotEmpty(),
                modifier = Modifier.fillMaxWidth(), onClick = {
                    if (registering && password != confirmation) {
                        error = "两次输入的密码不一致"
                        return@Button
                    }
                    busy = true
                    error = null
                    scope.launch {
                        val result = withContext(Dispatchers.IO) {
                            runCatching {
                                CloudApi(context).authenticate(username, password, registering).also { profile ->
                                    check(profile.write(context)) { "无法保存登录状态" }
                                }
                            }
                        }
                        busy = false
                        result.onSuccess(onSignedIn).onFailure { error = it.message ?: "无法连接服务器，请重试" }
                    }
                }) { Text(if (busy) "请稍候…" else if (registering) "注册并登录" else "登录") }
            TextButton(enabled = !busy, onClick = {
                registering = !registering
                confirmation = ""
                error = null
            }) { Text(if (registering) "已有账号，去登录" else "创建账号") }
        }
    }
}

@Composable
private fun PasswordField(value: String, changed: (String) -> Unit, label: String, enabled: Boolean) {
    OutlinedTextField(value, changed, Modifier.fillMaxWidth(), enabled = enabled, singleLine = true,
        label = { Text(label) }, keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password),
        visualTransformation = PasswordVisualTransformation())
}

@Composable
internal fun AccountSettings(username: String, close: () -> Unit, checkForUpdates: (() -> Unit)?, logout: () -> Unit) {
    AlertDialog(onDismissRequest = close, title = { Text("账号") }, text = {
        Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Text(username)
            if (checkForUpdates != null) {
                TextButton(onClick = checkForUpdates) { Text("检查更新 · ${BuildConfig.VERSION_NAME}") }
            }
        }
    }, confirmButton = { TextButton(onClick = close) { Text("关闭") } },
        dismissButton = { TextButton(onClick = logout) { Text("退出登录") } })
}
