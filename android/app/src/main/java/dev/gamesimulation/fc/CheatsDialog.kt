package dev.gamesimulation.fc

import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

@Composable
internal fun CheatsDialog(game: Game, emulator: Emulator, close: () -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var entries by remember(game.id) { mutableStateOf<List<Cheat>?>(null) }
    var pending by remember { mutableStateOf<CheatImport?>(null) }
    var busy by remember { mutableStateOf(false) }
    var status by remember { mutableStateOf<String?>(null) }
    var failure by remember { mutableStateOf<String?>(null) }

    LaunchedEffect(game.id) {
        emulator.getCheats { entries = it }
    }

    fun commit(list: List<Cheat>, saved: () -> Unit = {}) {
        busy = true
        failure = null
        emulator.updateCheats(game, list) { result ->
            busy = false
            result.onSuccess {
                entries = list
                saved()
            }.onFailure { failure = it.message ?: "无法保存金手指" }
        }
    }

    val picker = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { file ->
        if (file != null) {
            busy = true
            failure = null
            scope.launch {
                val result = withContext(Dispatchers.IO) {
                    runCatching {
                        val data = checkNotNull(context.contentResolver.openInputStream(file)) { "无法打开文件" }
                            .use { it.readLimited(MaxCheatFileBytes) }
                        EmuCheat.parse(data)
                    }
                }
                busy = false
                result.onSuccess { pending = it }.onFailure { failure = it.message ?: "金手指解析失败" }
            }
        }
    }

    val height = with(LocalDensity.current) { LocalWindowInfo.current.containerSize.height.toDp() }
    AlertDialog(onDismissRequest = { if (!busy) close() }, title = { Text("金手指 · ${game.title}") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                val current = entries
                failure?.let { Text(it, color = MaterialTheme.colorScheme.error) }
                status?.let { Text(it, style = MaterialTheme.typography.bodySmall) }
                when {
                    current == null -> LinearProgressIndicator(Modifier.fillMaxWidth())
                    current.isEmpty() -> Text("导入这款游戏对应的 EmuCheat .cht 文件。")
                    else -> LazyColumn(Modifier.heightIn(max = (height * .45f).coerceAtMost(320.dp))) {
                        itemsIndexed(current) { index, cheat ->
                            Row(
                                Modifier.fillMaxWidth().heightIn(min = 44.dp)
                                    .toggleable(value = cheat.enabled, enabled = !busy, role = Role.Checkbox,
                                        onValueChange = { enabled ->
                                            commit(current.mapIndexed { i, entry ->
                                                when {
                                                    i == index -> entry.copy(enabled = enabled)
                                                    enabled && entry.group == cheat.group -> entry.copy(enabled = false)
                                                    else -> entry
                                                }
                                            })
                                        }),
                                verticalAlignment = Alignment.CenterVertically,
                            ) {
                                Text(cheat.title, Modifier.weight(1f).padding(end = 8.dp))
                                Checkbox(cheat.enabled, onCheckedChange = null, enabled = !busy)
                            }
                        }
                    }
                }
            }
        },
        confirmButton = { TextButton(onClick = close, enabled = !busy) { Text("返回游戏") } },
        dismissButton = {
            TextButton(onClick = { picker.launch(arrayOf("*/*")) }, enabled = !busy && entries != null) {
                Text("导入 .cht")
            }
        })
    pending?.let { incoming ->
        val existing = entries.orEmpty()
        val additions = incoming.cheats.filter { candidate -> existing.none { it.sameCode(candidate) } }
        val total = existing.size + additions.size
        val fits = total <= MaxCheatEntries
        AlertDialog(
            onDismissRequest = { pending = null },
            title = { Text("导入到 ${game.title}？") },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(5.dp)) {
                    incoming.gameName?.let { Text("文件标注：$it") }
                    Text("新增 ${additions.size} 项，已存在 ${incoming.cheats.size - additions.size} 项，跳过 ${incoming.skipped} 行。")
                    if (!fits) Text("导入后会超过 $MaxCheatEntries 项的上限。")
                    else Text("新增条目默认关闭。")
                }
            },
            confirmButton = { TextButton(enabled = fits, onClick = {
                pending = null
                if (additions.isNotEmpty()) commit(existing + additions) {
                    status = "已导入 ${additions.size} 项（跳过 ${incoming.skipped} 行）"
                } else status = "这份文件的条目已导入"
            }) { Text("确认导入") } },
            dismissButton = { TextButton(onClick = { pending = null }) { Text("取消") } },
        )
    }
}
