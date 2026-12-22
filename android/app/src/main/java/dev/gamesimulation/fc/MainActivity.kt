package dev.gamesimulation.fc

import android.content.pm.ActivityInfo
import android.graphics.BitmapFactory
import android.os.Bundle
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.BackHandler
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.draw.clip
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.text.DateFormat
import java.util.Date
import kotlin.math.roundToInt

private val Cream = Color(0xfff4eee2)
private val Amber = Color(0xffffb44a)
private val Ink = Color(0xff161719)
private val Panel = Color(0xff25262a)

class MainActivity : ComponentActivity() {
    private lateinit var emulator: Emulator
    private lateinit var store: GameStore
    private var active by mutableStateOf(false)
    private var message by mutableStateOf<String?>(null)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge(
            statusBarStyle = SystemBarStyle.dark(android.graphics.Color.TRANSPARENT),
            navigationBarStyle = SystemBarStyle.dark(android.graphics.Color.TRANSPARENT),
        )
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        store = GameStore(this)
        emulator = Emulator(store) { message = it }
        CloudJob.schedule(this)
        setContent {
            MaterialTheme(colorScheme = darkColorScheme(
                primary = Amber, onPrimary = Ink, background = Ink, onBackground = Cream,
                surface = Panel, onSurface = Cream, onSurfaceVariant = Color(0xffc7c0b4),
            )) {
                Surface(color = Ink, modifier = Modifier.fillMaxSize()) { App() }
            }
        }
    }

    override fun onResume() {
        super.onResume()
        active = true
    }

    override fun onPause() {
        active = false
        emulator.setPlaying(false, saveOnPause = true)
        super.onPause()
    }

    override fun onDestroy() {
        emulator.dispose()
        super.onDestroy()
    }

    @Composable
    private fun App() {
        val scope = rememberCoroutineScope()
        var games by remember { mutableStateOf(store.games()) }
        var selected by remember { mutableStateOf<Game?>(null) }
        var loading by remember { mutableStateOf(false) }
        var downloading by remember { mutableStateOf<String?>(null) }
        var catalog by remember { mutableStateOf<List<CatalogGame>?>(null) }
        var catalogError by remember { mutableStateOf<String?>(null) }
        var refresh by remember { mutableIntStateOf(0) }
        var saveMenu by remember { mutableStateOf(false) }
        var cheatMenu by remember { mutableStateOf(false) }
        val layoutStore = remember { ControlLayoutStore(this) }
        var lockedLayout by remember { mutableStateOf(layoutStore.load()) }
        var draftLayout by remember { mutableStateOf<ControlLayout?>(null) }
        var cloudSettings by remember { mutableStateOf(false) }
        var updateCheck by remember { mutableIntStateOf(0) }
        var cloudGame by remember { mutableStateOf<Game?>(null) }
        var cloudProfile by remember { mutableStateOf(CloudProfile.read(this)) }
        var turbo by remember { mutableIntStateOf(getPreferences(MODE_PRIVATE).getInt("turbo", 12)) }

        fun leave() {
            emulator.leave()
            saveMenu = false
            cheatMenu = false
            draftLayout = null
            selected = null
            games = store.games()
        }

        fun play(game: Game, resume: Boolean) {
            loading = true
            emulator.open(game, resume) { started ->
                loading = false
                if (started) selected = game
            }
        }

        fun launchGame(entry: CatalogGame?, cached: Game?, resume: Boolean) {
            if (loading || downloading != null) return
            val profile = cloudProfile
            if (entry == null || profile == null) {
                cached?.let { play(it, resume) }
                return
            }
            downloading = entry.id
            scope.launch {
                val prepared = withContext(Dispatchers.IO) {
                    runCatching {
                        val api = CloudApi(profile)
                        val game = cached ?: store.cacheROM(entry, api.rom(entry))
                        if (entry.gameId.isNotEmpty() && store.cloudCheatRevision(game) != entry.cheatRevision) {
                            store.syncCloudCheats(game, api.cheats(entry))
                        }
                        game
                    }
                }
                downloading = null
                games = store.games()
                prepared.onSuccess { play(it, resume) }.onFailure {
                    if (cached != null) {
                        message = "云端配置暂未更新，已使用本机游戏"
                        play(cached, resume)
                    } else {
                        message = it.message ?: "下载失败，请重试"
                    }
                }
            }
        }

        LaunchedEffect(cloudProfile, refresh) {
            val profile = cloudProfile
            catalog = null
            catalogError = null
            if (profile != null) {
                val result = withContext(Dispatchers.IO) {
                    runCatching {
                        val list = CloudApi(profile).games()
                        list to store.refreshCatalog(list)
                    }
                }
                result.onSuccess { (list, cached) -> catalog = list; games = cached }
                    .onFailure { catalogError = it.message ?: "无法读取云端游戏库" }
            }
        }

        val playingGame = selected != null
        DisposableEffect(playingGame) {
            if (!playingGame) return@DisposableEffect onDispose {}
            val previousOrientation = requestedOrientation
            val controller = WindowCompat.getInsetsController(window, window.decorView)
            val previousBarBehavior = controller.systemBarsBehavior
            requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE
            controller.systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
            controller.hide(WindowInsetsCompat.Type.systemBars())
            onDispose {
                controller.show(WindowInsetsCompat.Type.systemBars())
                controller.systemBarsBehavior = previousBarBehavior
                requestedOrientation = previousOrientation
            }
        }

        val editingLayout = draftLayout != null
        LaunchedEffect(active, selected, saveMenu, cheatMenu, editingLayout) {
            emulator.setPlaying(active && selected != null && !saveMenu && !cheatMenu && !editingLayout)
        }
        LaunchedEffect(turbo) {
            emulator.turboHz = turbo
            getPreferences(MODE_PRIVATE).edit().putInt("turbo", turbo).apply()
        }
        LaunchedEffect(message) {
            if (message != null) {
                kotlinx.coroutines.delay(4200)
                message = null
            }
        }

        BackHandler(enabled = selected != null) {
            when {
                editingLayout -> draftLayout = null
                saveMenu -> saveMenu = false
                cheatMenu -> cheatMenu = false
                else -> saveMenu = true
            }
        }

        Box(Modifier.fillMaxSize()) {
            val game = selected
            if (game == null) {
                Box(Modifier.fillMaxSize().safeContentPadding()) {
                    Library(games, catalog, catalogError, cloudProfile, store, loading, downloading,
                        { cloudSettings = true }, { refresh++ }, ::launchGame, { cloudGame = it })
                }
            } else {
                val draft = draftLayout
                LandscapePlayer(
                    game = game,
                    emulator = emulator,
                    layout = draft ?: lockedLayout ?: ControlLayout.Default,
                    canEdit = lockedLayout == null,
                    editing = draft != null,
                    saves = { saveMenu = true },
                    cheats = { cheatMenu = true },
                    leave = ::leave,
                    edit = { draftLayout = ControlLayout.Default },
                    discard = { draftLayout = null },
                    update = { key, transform ->
                        draftLayout = draftLayout?.let { it.update(key, transform(it[key])) }
                    },
                    lock = {
                        if (draft != null && layoutStore.saveOnce(draft)) {
                            lockedLayout = layoutStore.load()
                            draftLayout = null
                            message = "键位布局已锁定"
                        } else {
                            message = "无法保存键位布局"
                        }
                    },
                )
            }
            message?.let {
                Snackbar(Modifier.align(Alignment.TopCenter).safeContentPadding().padding(horizontal = 16.dp, vertical = 56.dp)) {
                    Text(it)
                }
            }
        }
        selected?.takeIf { saveMenu }?.let { game ->
            SavesDialog(
                game, store, emulator, turbo, { turbo = it }, { saveMenu = false }, ::leave,
                { saveMenu = false; cheatMenu = true },
            ) { message = it }
        }
        selected?.takeIf { cheatMenu }?.let { game ->
            CheatsDialog(game, emulator) { cheatMenu = false }
        }
        fun checkForUpdates() {
            cloudSettings = false
            message = "正在检查更新…"
            updateCheck++
        }
        if (cloudSettings) {
            CloudSettings(cloudProfile, store, { cloudSettings = false }, if (AppUpdates.enabled) ::checkForUpdates else null) { profile ->
                cloudProfile = profile
                cloudSettings = false
            }
        }
        if (AppUpdates.enabled) {
            AppUpdatePrompt(updateCheck, selected == null && !loading && downloading == null && !cloudSettings && cloudGame == null) {
                message = it
            }
        }
        val profile = cloudProfile
        cloudGame?.takeIf { profile != null }?.let { game ->
            CloudSaves(game, checkNotNull(profile), store, { cloudGame = null }) { message = it }
        }
    }
}

@Composable
private fun Library(
    games: List<Game>, catalog: List<CatalogGame>?, catalogError: String?, profile: CloudProfile?, store: GameStore,
    loading: Boolean, downloading: String?, settings: () -> Unit, refresh: () -> Unit,
    play: (CatalogGame?, Game?, Boolean) -> Unit, cloudSaves: (Game) -> Unit,
) {
    val connected = profile != null
    val cached = games.associateBy { it.id }
    val remote = catalog.orEmpty().associateBy { it.id }
    val ids = (cached.keys + remote.keys).toList()
    val busy = loading || downloading != null
    Column(Modifier.fillMaxSize().widthIn(max = 720.dp).padding(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            Text("FC 游戏库", style = MaterialTheme.typography.headlineSmall, fontWeight = FontWeight.Bold,
                modifier = Modifier.weight(1f))
            if (connected) TextButton(onClick = refresh, enabled = !busy) { Text("刷新") }
            TextButton(onClick = settings, enabled = !busy) { Text(if (connected) "云端设置" else "连接云端") }
        }
        if (busy || (connected && catalog == null && catalogError == null)) {
            LinearProgressIndicator(Modifier.fillMaxWidth())
        }
        val notice = when {
            catalogError != null -> "云端游戏库加载失败：$catalogError"
            !connected && ids.isEmpty() -> "连接云端后即可浏览并游玩游戏"
            connected && catalog?.isEmpty() == true && ids.isEmpty() -> "云端暂无游戏"
            else -> null
        }
        if (notice != null) Text(notice, color = MaterialTheme.colorScheme.onSurfaceVariant)
        LazyColumn(verticalArrangement = Arrangement.spacedBy(8.dp)) {
            items(ids, key = { it }) { id ->
                val game = cached[id]
                val entry = remote[id]
                Card(colors = CardDefaults.cardColors(containerColor = Panel)) {
                    Row(Modifier.fillMaxWidth().padding(8.dp), horizontalArrangement = Arrangement.spacedBy(9.dp)) {
                        GameCover(entry?.coverSha256 ?: game?.coverSha256.orEmpty(), entry, profile, store)
                        Column(Modifier.weight(1f)) {
                            Text(entry?.title ?: game?.title.orEmpty(), style = MaterialTheme.typography.titleMedium,
                                maxLines = 2, overflow = TextOverflow.Ellipsis)
                            FlowRow(horizontalArrangement = Arrangement.spacedBy(2.dp)) {
                                TextButton(onClick = { play(entry, game, true) }, enabled = !busy) {
                                    Text(when {
                                        downloading == id -> "准备中…"
                                        game != null && game.lastPlayed > 0 -> "继续"
                                        else -> "开始游戏"
                                    }, maxLines = 1)
                                }
                                if (game != null && game.lastPlayed > 0) {
                                    TextButton(onClick = { play(entry, game, false) }, enabled = !busy) {
                                        Text("重新开始", maxLines = 1)
                                    }
                                }
                                if (connected && game != null) {
                                    TextButton(onClick = { cloudSaves(game) }, enabled = !busy) {
                                        Text("云端记录", maxLines = 1)
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun GameCover(hash: String, entry: CatalogGame?, profile: CloudProfile?, store: GameStore) {
    val cover by produceState<androidx.compose.ui.graphics.ImageBitmap?>(null, hash, entry?.id, profile) {
        value = null
        if (hash.isEmpty()) return@produceState
        value = withContext(Dispatchers.IO) {
            runCatching {
                val bytes = store.cover(hash) ?: if (entry != null && profile != null) {
                    CloudApi(profile).cover(entry).also { store.cacheCover(hash, it) }
                } else return@runCatching null
                val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
                BitmapFactory.decodeByteArray(bytes, 0, bytes.size, bounds)
                var sample = 1
                while (maxOf(bounds.outWidth, bounds.outHeight) / sample > 512) sample *= 2
                val options = BitmapFactory.Options().apply { inSampleSize = sample }
                BitmapFactory.decodeByteArray(bytes, 0, bytes.size, options)?.asImageBitmap()
            }.getOrNull()
        }
    }
    val modifier = Modifier.size(60.dp).clip(RoundedCornerShape(6.dp))
    val image = cover
    if (image != null) Image(image, contentDescription = "游戏封面", modifier = modifier, contentScale = ContentScale.Crop)
    else Box(modifier.background(Ink), contentAlignment = Alignment.Center) {
        Text("FC", color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.labelSmall)
    }
}

@Composable
private fun SavesDialog(
    game: Game, store: GameStore, emulator: Emulator, turbo: Int,
    setTurbo: (Int) -> Unit, close: () -> Unit, leave: () -> Unit, cheats: () -> Unit,
    report: (String) -> Unit,
) {
    var generation by remember { mutableIntStateOf(0) }
    var busy by remember { mutableStateOf(false) }
    var confirm by remember { mutableStateOf<String?>(null) }
    val listHeight = (LocalConfiguration.current.screenHeightDp * .51f).dp.coerceAtMost(350.dp)
    val slots = remember(game, generation) { (manualSlots + autoSlots).associateWith { store.info(game, it) } }
    fun save(slot: String) {
        busy = true
        emulator.save(slot) {
            busy = false
            if (it) { generation++; report("已保存") }
        }
    }
    AlertDialog(onDismissRequest = { if (!busy) close() }, title = { Text("存档") },
        text = {
            LazyColumn(Modifier.heightIn(max = listHeight)) {
                items(manualSlots + autoSlots) { slot ->
                    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                        val info = slots[slot]
                        val preview = remember(info) {
                            info?.let { store.thumbnail(game, it) }?.let {
                                BitmapFactory.decodeByteArray(it, 0, it.size)?.asImageBitmap()
                            }
                        }
                        if (preview != null) {
                            Image(preview, null, Modifier.width(44.dp).height(34.dp))
                            Spacer(Modifier.width(6.dp))
                        }
                        Column(Modifier.weight(1f)) {
                            Text(slotLabel(slot))
                            Text(info?.let { formattedTime(it.createdAt) } ?: "空槽",
                                style = MaterialTheme.typography.bodySmall)
                        }
                        if (slot in manualSlots) TextButton(enabled = !busy, onClick = {
                            if (info == null) save(slot) else confirm = slot
                        }) { Text("保存") }
                        TextButton(enabled = !busy && info != null, onClick = {
                            busy = true
                            emulator.load(slot) {
                                busy = false
                                if (it) { close(); report("已读档") }
                            }
                        }) { Text("读取") }
                    }
                }
                item {
                    HorizontalDivider()
                    Text("连发频率  ${turbo} 次/秒", Modifier.padding(top = 8.dp))
                    Slider(value = turbo.toFloat(), onValueChange = { setTurbo(it.roundToInt()) },
                        valueRange = 4f..15f, steps = 10)
                }
            }
        },
        confirmButton = { TextButton(onClick = close, enabled = !busy) { Text("返回游戏") } },
        dismissButton = {
            Row {
                TextButton(onClick = leave, enabled = !busy) { Text("返回游戏库") }
                TextButton(onClick = cheats, enabled = !busy) { Text("金手指") }
            }
        })
    confirm?.let { slot ->
        AlertDialog(onDismissRequest = { confirm = null }, title = { Text("覆盖 ${slotLabel(slot)}？") },
            confirmButton = { TextButton(onClick = { confirm = null; save(slot) }) { Text("覆盖") } },
            dismissButton = { TextButton(onClick = { confirm = null }) { Text("取消") } })
    }
}

private fun slotLabel(slot: String) = when {
    slot == CartridgeSlot -> "卡带存档"
    slot.startsWith("auto") -> "自动档 ${slot.last()}"
    else -> "手动档 ${slot.last()}"
}

private fun formattedTime(time: Long): String =
    DateFormat.getDateTimeInstance(DateFormat.SHORT, DateFormat.SHORT).format(Date(time))

@Composable
private fun CloudSettings(
    current: CloudProfile?, store: GameStore, close: () -> Unit, checkForUpdates: (() -> Unit)?,
    changed: (CloudProfile?) -> Unit,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var url by remember { mutableStateOf(current?.endpoint.orEmpty()) }
    var token by remember { mutableStateOf(current?.token.orEmpty()) }
    var busy by remember { mutableStateOf(false) }
    var failure by remember { mutableStateOf<String?>(null) }
    AlertDialog(onDismissRequest = { if (!busy) close() }, title = { Text("云端设置") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text("输入服务地址和访问令牌，连接后可浏览游戏和同步存档。")
                OutlinedTextField(url, { url = it }, label = { Text("服务地址") }, singleLine = true,
                    placeholder = { Text("http://192.168.1.10:18766") },
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri))
                OutlinedTextField(token, { token = it }, label = { Text("访问令牌") }, singleLine = true,
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password),
                    visualTransformation = PasswordVisualTransformation())
                failure?.let { Text(it, color = MaterialTheme.colorScheme.error) }
                if (checkForUpdates != null) {
                    TextButton(onClick = checkForUpdates, enabled = !busy) { Text("检查更新 · ${BuildConfig.VERSION_NAME}") }
                }
            }
        }, confirmButton = {
            TextButton(enabled = !busy, onClick = {
                busy = true
                scope.launch {
                    val result = withContext(Dispatchers.IO) {
                        runCatching {
                            val profile = CloudProfile.create(url, token)
                            CloudApi(profile).check()
                            store.enqueueCurrent(profile)
                            check(profile.write(context)) { "无法保存服务配置" }
                            CloudJob.schedule(context)
                            CloudOutbox(context, profile).upload(limit = 8)
                            profile
                        }
                    }
                    busy = false
                    result.onSuccess { changed(it) }.onFailure { failure = it.message ?: "无法连接云端" }
                }
            }) { Text(if (busy) "连接中…" else "连接") }
        }, dismissButton = {
            if (current != null) TextButton(enabled = !busy, onClick = {
                CloudProfile.disconnect(context)
                changed(null)
            }) { Text("断开") }
            TextButton(enabled = !busy, onClick = close) { Text("取消") }
        })
}

@Composable
private fun CloudSaves(
    game: Game, profile: CloudProfile, store: GameStore, close: () -> Unit, report: (String) -> Unit,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val slots = manualSlots + autoSlots + CartridgeSlot
    var slot by remember { mutableStateOf(autoSlots.first()) }
    var revision by remember { mutableIntStateOf(0) }
    var expanded by remember { mutableStateOf(false) }
    var records by remember { mutableStateOf<List<SaveInfo>?>(null) }
    var failure by remember { mutableStateOf<String?>(null) }
    var restoring by remember { mutableStateOf(false) }
    var confirm by remember { mutableStateOf<SaveInfo?>(null) }
    LaunchedEffect(slot, revision) {
        records = null
        failure = null
        val result = withContext(Dispatchers.IO) {
            runCatching {
                if (revision > 0) CloudOutbox(context, profile).upload(limit = 8)
                CloudApi(profile).list(game, slot)
            }
        }
        result.onSuccess { records = it }.onFailure { failure = it.message ?: "读取云存档失败" }
    }

    AlertDialog(onDismissRequest = { if (!restoring) close() }, title = { Text("云端记录") },
        text = {
            Column {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Box(Modifier.weight(1f)) {
                        TextButton(onClick = { expanded = true }, enabled = !restoring) { Text(slotLabel(slot) + " ▾") }
                        DropdownMenu(expanded, { expanded = false }) {
                            slots.forEach { choice ->
                                DropdownMenuItem(text = { Text(slotLabel(choice)) }, onClick = {
                                    slot = choice
                                    expanded = false
                                })
                            }
                        }
                    }
                    TextButton(enabled = !restoring, onClick = {
                        CloudJob.schedule(context)
                        revision++
                    }) { Text("刷新") }
                }
                val pending = CloudOutbox(context, profile).pending().size
                if (pending > 0) Text("本机有 $pending 份待上传", style = MaterialTheme.typography.bodySmall)
                failure?.let { Text(it, color = MaterialTheme.colorScheme.error) }
                val list = records
                if (list == null && failure == null) LinearProgressIndicator(Modifier.fillMaxWidth())
                if (list?.isEmpty() == true) Text("该槽位暂无云端记录")
                LazyColumn(Modifier.heightIn(max = 300.dp)) {
                    items(list.orEmpty(), key = { it.id }) { item ->
                        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                            Column(Modifier.weight(1f)) {
                                Text(item.deviceName, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                Text(formattedTime(item.createdAt), style = MaterialTheme.typography.bodySmall)
                            }
                            TextButton(enabled = !restoring, onClick = { confirm = item }) { Text("恢复") }
                        }
                    }
                }
            }
        }, confirmButton = { TextButton(onClick = close, enabled = !restoring) { Text("关闭") } })
    confirm?.let { record ->
        AlertDialog(onDismissRequest = { confirm = null }, title = { Text("恢复到 ${slotLabel(record.slot)}？") },
            text = { Text("当前本机槽位会被替换。") },
            dismissButton = { TextButton(onClick = { confirm = null }) { Text("取消") } },
            confirmButton = { TextButton(onClick = {
                confirm = null
                restoring = true
                scope.launch {
                    val result = withContext(Dispatchers.IO) {
                        runCatching { store.installCloud(game, CloudApi(profile).get(record.id)) }
                    }
                    restoring = false
                    result.onSuccess { close(); report("已恢复到 ${slotLabel(record.slot)}") }
                        .onFailure { failure = it.message ?: "恢复失败" }
                }
            }) { Text("恢复") } })
    }
}
