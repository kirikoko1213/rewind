package dev.gamesimulation.fc

import android.content.pm.ActivityInfo
import android.content.SharedPreferences
import android.graphics.BitmapFactory
import android.os.Bundle
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.BackHandler
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.saveable.rememberSaveableStateHolder
import androidx.compose.ui.platform.LocalAccessibilityManager
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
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

private val RewindColors = lightColorScheme(
    primary = Color(0xff0072ee), onPrimary = Color.White,
    primaryContainer = Color(0xffe5efff), onPrimaryContainer = Color(0xff0058b8),
    secondary = Color(0xff006add), secondaryContainer = Color(0xffe5efff),
    onSecondaryContainer = Color(0xff0058b8),
    background = Color(0xfff4f4f9), onBackground = Color(0xff17171b),
    surface = Color.White, onSurface = Color(0xff17171b),
    surfaceContainer = Color(0xfff5f5fa), surfaceContainerHigh = Color(0xfffafaff),
    surfaceVariant = Color(0xffe8e8ef), onSurfaceVariant = Color(0xff63636e),
    outlineVariant = Color(0xffe5e5ec), error = Color(0xffd92726),
)
private const val NoticeDurationMillis = 1800L
private class StatusNotice(val text: String)

class MainActivity : ComponentActivity() {
    private var activeEmulator: Emulator? = null
    private var active by mutableStateOf(false)
    private var closingEmulator by mutableStateOf(false)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge(
            statusBarStyle = SystemBarStyle.light(android.graphics.Color.TRANSPARENT, android.graphics.Color.BLACK),
            navigationBarStyle = SystemBarStyle.light(android.graphics.Color.TRANSPARENT, android.graphics.Color.BLACK),
        )
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        setContent {
            MaterialTheme(colorScheme = RewindColors) {
                Surface(color = RewindColors.background, modifier = Modifier.fillMaxSize()) { SessionContent() }
            }
        }
    }

    override fun onResume() {
        super.onResume()
        active = true
    }

    override fun onPause() {
        active = false
        activeEmulator?.setPlaying(false, saveOnPause = true)
        super.onPause()
    }

    @Composable
    private fun SessionContent() {
        val scope = rememberCoroutineScope()
        var profile by remember { mutableStateOf(CloudProfile.read(this)) }
        val credentials = remember { CloudProfile.preferences(this) }
        DisposableEffect(credentials) {
            val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, _ ->
                profile = CloudProfile.read(this@MainActivity)
            }
            credentials.registerOnSharedPreferenceChangeListener(listener)
            profile = CloudProfile.read(this@MainActivity)
            onDispose { credentials.unregisterOnSharedPreferenceChangeListener(listener) }
        }
        val session = profile
        LaunchedEffect(session) {
            if (session != null) {
                kotlinx.coroutines.delay((session.expiresAt - System.currentTimeMillis()).coerceAtLeast(0))
                CloudProfile.disconnect(this@MainActivity, session)
            }
        }
        if (session == null) {
            AccountSignIn { profile = it }
        } else if (closingEmulator) {
            Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) { CircularProgressIndicator() }
        } else key(session.session) {
            var message by remember { mutableStateOf<StatusNotice?>(null) }
            val report: (String?) -> Unit = { message = it?.let(::StatusNotice) }
            val store = remember { GameStore(this, session) }
            val emulator = remember { Emulator(store, report) }
            DisposableEffect(emulator) {
                activeEmulator = emulator
                CloudJob.schedule(this@MainActivity)
                onDispose {
                    activeEmulator = null
                    closingEmulator = true
                    emulator.dispose { closingEmulator = false }
                }
            }
            App(session, store, emulator, message, report) {
                CloudProfile.disconnect(this, session)
                profile = null
                scope.launch(Dispatchers.IO) { runCatching { CloudApi(this@MainActivity, session).logout() } }
            }
        }
    }

    @Composable
    private fun App(
        cloudProfile: CloudProfile, store: GameStore, emulator: Emulator, message: StatusNotice?,
        report: (String?) -> Unit, logout: () -> Unit,
    ) {
        val scope = rememberCoroutineScope()
        var games by remember { mutableStateOf(store.games()) }
        var homeTab by rememberSaveable { mutableStateOf(HomeTab.Library) }
        val homeState = rememberSaveableStateHolder()
        var selected by remember { mutableStateOf<Game?>(null) }
        var loading by remember { mutableStateOf(false) }
        var downloading by remember { mutableStateOf<String?>(null) }
        var catalog by remember { mutableStateOf<List<CatalogGame>?>(null) }
        var catalogLoading by remember { mutableStateOf(true) }
        var catalogError by remember { mutableStateOf<String?>(null) }
        var refresh by remember { mutableIntStateOf(0) }
        var saveMenu by remember { mutableStateOf(false) }
        var cheatMenu by remember { mutableStateOf(false) }
        var restartPrompt by remember { mutableStateOf(false) }
        var playerSettings by remember { mutableStateOf<PlayerSettings?>(null) }
        val layoutStore = remember { ControlLayoutStore(this, cloudProfile.scope) }
        var savedLayout by remember { mutableStateOf(layoutStore.load()) }
        var draftLayout by remember { mutableStateOf<ControlLayout?>(null) }
        var updateCheck by remember { mutableIntStateOf(0) }
        var handledUpdateCheck by remember { mutableIntStateOf(0) }
        var availableUpdate by remember { mutableStateOf<AppRelease?>(null) }
        var updateDialog by remember { mutableStateOf<AppRelease?>(null) }
        var cloudGame by remember { mutableStateOf<Game?>(null) }
        val playerPreferences = remember { getSharedPreferences("player_${cloudProfile.scope}", MODE_PRIVATE) }
        var transparency by remember {
            mutableIntStateOf(playerPreferences.getInt("control_transparency", 0).coerceIn(0, MaxControlTransparency))
        }
        var turbo by remember { mutableIntStateOf(playerPreferences.getInt("turbo", 12)) }
        var videoFilter by remember {
            mutableStateOf(VideoFilter.fromStorage(playerPreferences.getString(VideoFilterPreference, null)))
        }
        var displayMode by remember {
            mutableStateOf(DisplayMode.fromStorage(playerPreferences.getString(DisplayModePreference, null)))
        }
        var fastForwardFrames by remember {
            mutableIntStateOf(playerPreferences.getInt("fast_forward_frames", DefaultFastForwardFrames)
                .coerceIn(FastForwardFrameRange))
        }

        fun leave() {
            emulator.leave()
            saveMenu = false
            cheatMenu = false
            restartPrompt = false
            playerSettings = null
            draftLayout = null
            selected = null
            games = store.games()
        }

        fun play(game: Game, resume: Boolean) {
            loading = true
            emulator.open(game, resume) { current ->
                loading = false
                selected = current
            }
        }

        fun prepareGame(entry: CatalogGame, cached: Game?, onReady: (Game) -> Unit) {
            if (!entry.playable || loading || downloading != null) return
            downloading = entry.id
            scope.launch {
                val prepared = withContext(Dispatchers.IO) {
                    runCatching {
                        val api = CloudApi(this@MainActivity, cloudProfile)
                        val game = cached ?: store.cacheROM(entry, api.rom(entry))
                        if (entry.gameId.isNotEmpty() && store.cloudCheatRevision(game) != entry.cheatRevision) {
                            store.syncCloudCheats(game, api.cheats(entry))
                        }
                        game
                    }
                }
                downloading = null
                games = store.games()
                prepared.onSuccess(onReady).onFailure {
                    if (cached != null) {
                        report("云端配置暂未更新，已使用本机游戏")
                        onReady(cached)
                    } else {
                        report(it.message ?: "下载失败，请重试")
                    }
                }
            }
        }

        fun launchGame(entry: CatalogGame?, cached: Game) {
            if (loading || downloading != null) return
            if (entry == null) {
                play(cached, resume = true)
            } else {
                prepareGame(entry, cached) { play(it, resume = true) }
            }
        }

        fun deleteLocalGame(game: Game) {
            if (loading || downloading != null || selected != null) return
            loading = true
            emulator.deleteLocalGame(game) { result ->
                loading = false
                result.onSuccess {
                    games = store.games()
                    report("已删除「${game.title}」的本地数据")
                }.onFailure { report(it.message ?: "无法删除本地游戏，请重试") }
            }
        }

        fun checkForUpdates() {
            val available = availableUpdate
            if (available != null) {
                updateDialog = available
            } else {
                report("正在检查更新…")
                updateCheck++
            }
        }

        LaunchedEffect(refresh) {
            catalogLoading = true
            catalogError = null
            val result = withContext(Dispatchers.IO) {
                runCatching {
                    val list = CloudApi(this@MainActivity, cloudProfile).games()
                    store.refreshCatalog(list.filter { it.playable })
                    list
                }
            }
            catalogLoading = false
            result.onSuccess { list -> catalog = list; games = store.games() }
                .onFailure { catalogError = it.message ?: "无法读取云端游戏库" }
        }

        val playingGame = selected != null
        LaunchedEffect(playingGame, updateCheck) {
            if (!AppUpdates.enabled || playingGame) return@LaunchedEffect
            val manual = updateCheck != handledUpdateCheck
            handledUpdateCheck = updateCheck
            val result = withContext(Dispatchers.IO) {
                runCatching { AppUpdates.check(this@MainActivity) }
            }
            result.onSuccess { available ->
                availableUpdate = available
                if (manual) {
                    updateDialog = available
                    report(if (available == null) "当前已是最新版本" else null)
                }
            }.onFailure { failure ->
                if (manual) report(
                    (failure as? UpdateCheckException)?.message ?: "检查更新失败，请重试",
                )
            }
        }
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
        LaunchedEffect(active, selected, loading, saveMenu, cheatMenu, restartPrompt, editingLayout, playerSettings) {
            emulator.setPlaying(
                active && selected != null && !loading && !saveMenu && !cheatMenu && !restartPrompt &&
                    !editingLayout && playerSettings == null,
            )
        }
        LaunchedEffect(turbo) {
            emulator.turboHz = turbo
            playerPreferences.edit().putInt("turbo", turbo).apply()
        }
        LaunchedEffect(fastForwardFrames) {
            emulator.fastForwardFrames = fastForwardFrames
            playerPreferences.edit().putInt("fast_forward_frames", fastForwardFrames).apply()
        }
        LaunchedEffect(videoFilter) {
            playerPreferences.edit().putString(VideoFilterPreference, videoFilter.name).apply()
        }
        LaunchedEffect(displayMode) {
            playerPreferences.edit().putString(DisplayModePreference, displayMode.name).apply()
        }
        val noticeDuration = LocalAccessibilityManager.current
            ?.calculateRecommendedTimeoutMillis(NoticeDurationMillis, containsText = true) ?: NoticeDurationMillis
        LaunchedEffect(message, noticeDuration) {
            if (message != null) {
                kotlinx.coroutines.delay(noticeDuration)
                report(null)
            }
        }

        BackHandler(enabled = selected != null || homeTab != HomeTab.Library) {
            when {
                selected == null -> homeTab = HomeTab.Library
                loading -> Unit
                restartPrompt -> restartPrompt = false
                editingLayout -> draftLayout = null
                playerSettings != null -> playerSettings = null
                saveMenu -> saveMenu = false
                cheatMenu -> cheatMenu = false
                else -> saveMenu = true
            }
        }

        Box(Modifier.fillMaxSize()) {
            val game = selected
            if (game == null) {
                homeState.SaveableStateProvider("home") {
                    HomeScreen(
                        tab = homeTab,
                        changeTab = { homeTab = it },
                        games = games,
                        catalog = catalog.orEmpty(),
                        catalogLoading = catalogLoading,
                        catalogError = catalogError,
                        profile = cloudProfile,
                        store = store,
                        loading = loading,
                        downloading = downloading,
                        refresh = { refresh++ },
                        play = ::launchGame,
                        download = { entry -> prepareGame(entry, null) { report("已下载到「我的游戏」") } },
                        cloudSaves = { cloudGame = it },
                        deleteLocalGame = ::deleteLocalGame,
                        fastForwardFrames = fastForwardFrames,
                        turbo = turbo,
                        showRate = { playerSettings = it },
                        checkForUpdates = if (AppUpdates.enabled) ::checkForUpdates else null,
                        updateVersion = availableUpdate?.version,
                        logout = logout,
                    )
                }
            } else {
                val draft = draftLayout
                LandscapePlayer(
                    emulator = emulator,
                    region = store.region(game),
                    changeRegion = { region ->
                        store.setRegion(game, region)
                        play(game, resume = false)
                    },
                    layout = draft ?: savedLayout,
                    editing = draft != null,
                    settings = playerSettings,
                    showSettings = { playerSettings = it },
                    transparency = transparency,
                    changeTransparency = {
                        if (transparency != it) {
                            transparency = it
                            playerPreferences.edit().putInt("control_transparency", it).apply()
                        }
                    },
                    videoFilter = videoFilter,
                    changeVideoFilter = { videoFilter = it },
                    displayMode = displayMode,
                    changeDisplayMode = { displayMode = it },
                    fastForwardFrames = fastForwardFrames,
                    turbo = turbo,
                    saves = { saveMenu = true },
                    cheats = { cheatMenu = true },
                    restart = { if (!loading) restartPrompt = true },
                    leave = ::leave,
                    edit = { draftLayout = savedLayout },
                    discard = { draftLayout = null },
                    update = { transform -> draftLayout = draftLayout?.let(transform) },
                    saveLayout = {
                        draftLayout?.let { layout ->
                            if (layoutStore.save(layout)) {
                                savedLayout = layout
                                draftLayout = null
                                report("已保存键位布局")
                            } else {
                                report("无法保存键位布局")
                            }
                        }
                    },
                )
            }
            StatusNoticeOverlay(
                message,
                Modifier.align(if (game == null) Alignment.BottomCenter else Alignment.TopCenter)
                    .safeContentPadding()
                    .padding(horizontal = 16.dp)
                    .padding(top = if (game == null) 0.dp else 56.dp, bottom = if (game == null) 72.dp else 0.dp),
            )
        }
        selected?.takeIf { saveMenu }?.let { game ->
            SavesDialog(game, store, emulator, { saveMenu = false }, ::leave) { report(it) }
        }
        selected?.takeIf { cheatMenu }?.let { game ->
            CheatsDialog(game, emulator) { cheatMenu = false }
        }
        selected?.takeIf { restartPrompt }?.let { game ->
            AlertDialog(
                onDismissRequest = { restartPrompt = false },
                title = { Text("重新启动游戏？") },
                text = { Text("游戏将从头启动，未保存的进度会丢失。") },
                confirmButton = {
                    TextButton(onClick = { restartPrompt = false; play(game, resume = false) }) { Text("重新启动") }
                },
                dismissButton = { TextButton(onClick = { restartPrompt = false }) { Text("取消") } },
            )
        }
        PlayerRateDialog(playerSettings, fastForwardFrames, { fastForwardFrames = it }, turbo, { turbo = it },
            close = { playerSettings = null })
        if (selected == null && !loading && downloading == null && playerSettings == null && cloudGame == null) {
            updateDialog?.let { AppUpdatePrompt(it) { updateDialog = null } }
        }
        cloudGame?.let { game ->
            CloudSaves(game, cloudProfile, store, { cloudGame = null }) { report(it) }
        }
    }
}

@Composable
private fun StatusNoticeOverlay(notice: StatusNotice?, modifier: Modifier) {
    AnimatedContent(
        targetState = notice,
        modifier = modifier,
        transitionSpec = { fadeIn(tween(100)) togetherWith fadeOut(tween(140)) },
        contentAlignment = Alignment.Center,
        contentKey = { it?.text },
        label = "状态提示",
    ) { current ->
        if (current != null) {
            val shape = RoundedCornerShape(18.dp)
            Text(
                current.text,
                Modifier.widthIn(max = 360.dp).shadow(4.dp, shape)
                    .background(MaterialTheme.colorScheme.surfaceVariant, shape)
                    .padding(horizontal = 14.dp, vertical = 8.dp)
                    .semantics { liveRegion = LiveRegionMode.Polite },
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                style = MaterialTheme.typography.bodySmall,
            )
        }
    }
}

@Composable
private fun SavesDialog(
    game: Game, store: GameStore, emulator: Emulator, close: () -> Unit, leave: () -> Unit,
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
            }
        },
        confirmButton = { TextButton(onClick = close, enabled = !busy) { Text("返回游戏") } },
        dismissButton = { TextButton(onClick = leave, enabled = !busy) { Text("退出游戏") } })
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
                CloudApi(context, profile).list(game, slot)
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
                        runCatching { store.installCloud(game, CloudApi(context, profile).get(record.id)) }
                    }
                    restoring = false
                    result.onSuccess { close(); report("已恢复到 ${slotLabel(record.slot)}") }
                        .onFailure { failure = it.message ?: "恢复失败" }
                }
            }) { Text("恢复") } })
    }
}
