package dev.gamesimulation.fc

import android.graphics.BitmapFactory
import android.os.Bundle
import android.view.SurfaceHolder
import android.view.SurfaceView
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.BackHandler
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.Image
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.text.DateFormat
import java.util.Date
import kotlin.math.abs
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
        var cloudSettings by remember { mutableStateOf(false) }
        var cloudGame by remember { mutableStateOf<Game?>(null) }
        var cloudProfile by remember { mutableStateOf(CloudProfile.read(this)) }
        var turbo by remember { mutableIntStateOf(getPreferences(MODE_PRIVATE).getInt("turbo", 12)) }

        fun leave() {
            emulator.leave()
            saveMenu = false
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

        fun downloadAndPlay(entry: CatalogGame) {
            val profile = cloudProfile ?: return
            if (loading || downloading != null) return
            downloading = entry.id
            scope.launch {
                val result = withContext(Dispatchers.IO) {
                    runCatching { store.cacheROM(entry, CloudApi(profile).rom(entry)) }
                }
                downloading = null
                result.onSuccess {
                    games = store.games()
                    play(it, true)
                }.onFailure { message = it.message ?: "下载失败，请重试" }
            }
        }

        LaunchedEffect(cloudProfile, refresh) {
            val profile = cloudProfile
            catalog = null
            catalogError = null
            if (profile != null) {
                val result = withContext(Dispatchers.IO) { runCatching { CloudApi(profile).games() } }
                result.onSuccess { catalog = it }.onFailure { catalogError = it.message ?: "无法读取云端游戏库" }
            }
        }

        LaunchedEffect(active, selected, saveMenu) {
            emulator.setPlaying(active && selected != null && !saveMenu)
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
            if (saveMenu) saveMenu = false else leave()
        }

        Box(Modifier.fillMaxSize().safeContentPadding()) {
            val game = selected
            if (game == null) {
                Library(games, catalog, catalogError, cloudProfile != null, loading, downloading,
                    { cloudSettings = true }, { refresh++ }, ::play, ::downloadAndPlay, { cloudGame = it })
            } else {
                Player(game, emulator, { saveMenu = true }, ::leave)
            }
            message?.let {
                Snackbar(Modifier.align(Alignment.TopCenter).padding(horizontal = 16.dp, vertical = 64.dp)) {
                    Text(it)
                }
            }
        }
        selected?.takeIf { saveMenu }?.let { game ->
            SavesDialog(game, store, emulator, turbo, { turbo = it }, { saveMenu = false }) {
                message = it
            }
        }
        if (cloudSettings) CloudSettings(cloudProfile, store, { cloudSettings = false }) { profile ->
            cloudProfile = profile
            cloudSettings = false
        }
        val profile = cloudProfile
        cloudGame?.takeIf { profile != null }?.let { game ->
            CloudSaves(game, checkNotNull(profile), store, { cloudGame = null }) { message = it }
        }
    }
}

@Composable
private fun Library(
    games: List<Game>, catalog: List<CatalogGame>?, catalogError: String?, connected: Boolean,
    loading: Boolean, downloading: String?, settings: () -> Unit, refresh: () -> Unit,
    play: (Game, Boolean) -> Unit, download: (CatalogGame) -> Unit, cloudSaves: (Game) -> Unit,
) {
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
                    Column(Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 8.dp)) {
                        Text(entry?.title ?: game?.title.orEmpty(), style = MaterialTheme.typography.titleMedium,
                            maxLines = 2, overflow = TextOverflow.Ellipsis)
                        Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                            if (game != null) {
                                TextButton(onClick = { play(game, true) }, enabled = !busy) {
                                    Text(if (game.lastPlayed > 0) "继续" else "开始游戏")
                                }
                                if (game.lastPlayed > 0) {
                                    TextButton(onClick = { play(game, false) }, enabled = !busy) { Text("重新开始") }
                                }
                                if (connected) {
                                    TextButton(onClick = { cloudSaves(game) }, enabled = !busy) { Text("云端记录") }
                                }
                            } else if (entry != null) {
                                TextButton(onClick = { download(entry) }, enabled = !busy) {
                                    Text(if (downloading == id) "下载中…" else "开始游戏")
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
private fun Player(game: Game, emulator: Emulator, saves: () -> Unit, leave: () -> Unit) {
    BoxWithConstraints(Modifier.fillMaxSize().padding(horizontal = 10.dp, vertical = 4.dp)) {
        val landscape = maxWidth > maxHeight * 1.15f && maxWidth >= 530.dp
        val centerControls = !landscape && maxWidth >= 336.dp
        Column(Modifier.fillMaxSize()) {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                TextButton(onClick = leave) { Text("返回") }
                Text(game.title, Modifier.weight(1f), maxLines = 1, overflow = TextOverflow.Ellipsis,
                    fontWeight = FontWeight.SemiBold)
                TextButton(onClick = saves) { Text("存档") }
            }
            if (landscape) {
                Row(Modifier.fillMaxWidth().weight(1f), verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    DirectionPad(emulator)
                    Screen(emulator, Modifier.weight(1f).fillMaxHeight())
                    ActionPad(emulator)
                }
            } else {
                Screen(emulator, Modifier.fillMaxWidth().weight(1f))
                Row(Modifier.fillMaxWidth().padding(top = 8.dp), verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceBetween) {
                    DirectionPad(emulator)
                    if (centerControls) {
                        Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                            GameButton("SELECT", Buttons.SELECT, emulator, compact = true)
                            GameButton("START", Buttons.START, emulator, compact = true)
                        }
                    }
                    ActionPad(emulator)
                }
            }
            if (!centerControls) {
                Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.Center) {
                    GameButton("SELECT", Buttons.SELECT, emulator, compact = true)
                    Spacer(Modifier.width(12.dp))
                    GameButton("START", Buttons.START, emulator, compact = true)
                }
            }
        }
    }
}

@Composable
private fun Screen(emulator: Emulator, modifier: Modifier) {
    AndroidView(modifier = modifier.background(Color.Black), factory = { context ->
        SurfaceView(context).apply {
            holder.addCallback(object : SurfaceHolder.Callback {
                override fun surfaceCreated(holder: SurfaceHolder) { emulator.surface = holder }
                override fun surfaceChanged(holder: SurfaceHolder, format: Int, width: Int, height: Int) = Unit
                override fun surfaceDestroyed(holder: SurfaceHolder) { emulator.surface = null }
            })
        }
    })
}

@Composable
private fun DirectionPad(emulator: Emulator) {
    var current by remember { mutableIntStateOf(0) }
    val directionMask = Buttons.UP or Buttons.DOWN or Buttons.LEFT or Buttons.RIGHT
    Box(Modifier.size(132.dp).background(Panel, RoundedCornerShape(26.dp))
        .semantics { contentDescription = "方向键" }
        .pointerInput(emulator) {
            try {
                awaitEachGesture {
                    do {
                        val event = awaitPointerEvent()
                        val pointer = event.changes.firstOrNull { it.pressed }
                        var bits = 0
                        if (pointer != null) {
                            val x = pointer.position.x / size.width - 0.5f
                            val y = pointer.position.y / size.height - 0.5f
                            if (abs(x) > .13f) bits = bits or if (x < 0) Buttons.LEFT else Buttons.RIGHT
                            if (abs(y) > .13f) bits = bits or if (y < 0) Buttons.UP else Buttons.DOWN
                        }
                        current = bits
                        emulator.input(directionMask, bits)
                        event.changes.forEach { it.consume() }
                    } while (pointer != null)
                }
            } finally {
                emulator.input(directionMask, 0)
                current = 0
            }
        }, contentAlignment = Alignment.Center) {
        Box(Modifier.width(112.dp).height(40.dp).background(Ink, RoundedCornerShape(9.dp)))
        Box(Modifier.width(40.dp).height(112.dp).background(Ink, RoundedCornerShape(9.dp)))
        Text("▲", Modifier.align(Alignment.TopCenter).padding(top = 15.dp), color = keyColor(current and Buttons.UP != 0))
        Text("▼", Modifier.align(Alignment.BottomCenter).padding(bottom = 14.dp), color = keyColor(current and Buttons.DOWN != 0))
        Text("◀", Modifier.align(Alignment.CenterStart).padding(start = 17.dp), color = keyColor(current and Buttons.LEFT != 0))
        Text("▶", Modifier.align(Alignment.CenterEnd).padding(end = 17.dp), color = keyColor(current and Buttons.RIGHT != 0))
    }
}

@Composable
private fun ActionPad(emulator: Emulator) {
    Column(verticalArrangement = Arrangement.spacedBy(7.dp), horizontalAlignment = Alignment.CenterHorizontally) {
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            GameButton("B 连发", Buttons.TURBO_B, emulator, compact = true)
            GameButton("A 连发", Buttons.TURBO_A, emulator, compact = true)
        }
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            GameButton("B", Buttons.B, emulator)
            GameButton("A", Buttons.A, emulator)
        }
    }
}

private fun keyColor(pressed: Boolean) = if (pressed) Amber else Cream

@Composable
private fun GameButton(label: String, mask: Int, emulator: Emulator, compact: Boolean = false) {
    var pressed by remember { mutableStateOf(false) }
    Box(
        (if (compact) Modifier.width(64.dp).height(48.dp) else Modifier.size(62.dp))
            .background(if (pressed) Amber else Panel, CircleShape)
            .border(1.dp, if (pressed) Amber else Color(0xff494749), CircleShape)
            .semantics { contentDescription = label }
            .pointerInput(emulator, mask) {
                try {
                    awaitEachGesture {
                        do {
                            val event = awaitPointerEvent()
                            pressed = event.changes.any {
                                it.pressed && it.position.x in 0f..size.width.toFloat() &&
                                    it.position.y in 0f..size.height.toFloat()
                            }
                            emulator.input(mask, if (pressed) mask else 0)
                            event.changes.forEach { it.consume() }
                        } while (event.changes.any { it.pressed })
                    }
                } finally {
                    pressed = false
                    emulator.input(mask, 0)
                }
            },
        contentAlignment = Alignment.Center,
    ) {
        Text(label, color = if (pressed) Ink else Cream, fontFamily = FontFamily.Monospace,
            style = if (compact) MaterialTheme.typography.labelSmall else MaterialTheme.typography.titleLarge)
    }
}

@Composable
private fun SavesDialog(
    game: Game, store: GameStore, emulator: Emulator, turbo: Int,
    setTurbo: (Int) -> Unit, close: () -> Unit, report: (String) -> Unit,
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
        }, confirmButton = { TextButton(onClick = close, enabled = !busy) { Text("返回游戏") } })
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
    current: CloudProfile?, store: GameStore, close: () -> Unit, changed: (CloudProfile?) -> Unit,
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
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri))
                OutlinedTextField(token, { token = it }, label = { Text("访问令牌") }, singleLine = true,
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password),
                    visualTransformation = PasswordVisualTransformation())
                failure?.let { Text(it, color = MaterialTheme.colorScheme.error) }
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
