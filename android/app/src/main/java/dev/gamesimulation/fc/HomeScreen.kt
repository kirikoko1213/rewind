package dev.gamesimulation.fc

import android.graphics.BitmapFactory
import android.text.format.Formatter
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

internal enum class HomeTab(val label: String, val icon: Int) {
    Library("游戏库", R.drawable.ic_library),
    Downloaded("我的游戏", R.drawable.ic_downloaded),
    Settings("设置", R.drawable.ic_player_settings),
}

private data class HomeGame(val entry: CatalogGame?, val game: Game?) {
    val id get() = entry?.id ?: checkNotNull(game).id
    val title get() = entry?.title ?: checkNotNull(game).title
    val coverHash get() = entry?.coverSha256 ?: game?.coverSha256.orEmpty()
    val size get() = entry?.size?.toLong() ?: checkNotNull(game).rom.length()
}

@Composable
internal fun HomeScreen(
    tab: HomeTab, changeTab: (HomeTab) -> Unit,
    games: List<Game>, catalog: List<CatalogGame>, catalogLoading: Boolean, catalogError: String?,
    profile: CloudProfile, store: GameStore, loading: Boolean, downloading: String?, refresh: () -> Unit,
    play: (CatalogGame?, Game) -> Unit, download: (CatalogGame) -> Unit, cloudSaves: (Game) -> Unit,
    deleteLocalGame: (Game) -> Unit,
    fastForwardFrames: Int, turbo: Int, showRate: (PlayerSettings) -> Unit,
    checkForUpdates: (() -> Unit)?, updateVersion: String?, logout: () -> Unit,
) {
    val libraryScroll = rememberLazyListState()
    val downloadedScroll = rememberLazyListState()
    val colors = MaterialTheme.colorScheme
    val busy = loading || downloading != null
    var deleting by remember { mutableStateOf<Game?>(null) }
    Column(Modifier.fillMaxSize().background(colors.background)
        .windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Top + WindowInsetsSides.Horizontal))) {
        Box(Modifier.weight(1f).fillMaxWidth(), contentAlignment = Alignment.TopCenter) {
            Column(Modifier.widthIn(max = 840.dp).fillMaxSize()) {
                Row(
                    Modifier.fillMaxWidth().padding(start = 16.dp, end = 8.dp, top = 6.dp, bottom = 4.dp)
                        .heightIn(min = 48.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text(tab.label, Modifier.weight(1f), style = MaterialTheme.typography.headlineMedium,
                        fontWeight = FontWeight.SemiBold)
                    if (tab == HomeTab.Library) {
                        IconButton(onClick = refresh, enabled = !busy && !catalogLoading) {
                            Icon(painterResource(R.drawable.ic_refresh), contentDescription = "刷新游戏库")
                        }
                    }
                }
                if (busy || (tab == HomeTab.Library && catalogLoading)) {
                    LinearProgressIndicator(Modifier.fillMaxWidth())
                }
                when (tab) {
                    HomeTab.Library -> {
                        PlatformFilters()
                        val entries = remember(games, catalog) {
                            val cached = games.associateBy { it.id }
                            catalog.map { HomeGame(it, cached[it.id]) }
                        }
                        when {
                            entries.isEmpty() && catalogLoading -> Unit
                            entries.isEmpty() && catalogError != null -> EmptyCollection(
                                R.drawable.ic_library, "游戏库加载失败", catalogError,
                                action = { TextButton(onClick = refresh, enabled = !busy) { Text("重试") } },
                            )
                            entries.isEmpty() -> EmptyCollection(R.drawable.ic_library, "云端暂无游戏")
                            else -> {
                                if (catalogError != null) {
                                    Text("刷新失败 · $catalogError",
                                        Modifier.padding(horizontal = 16.dp, vertical = 4.dp),
                                        color = colors.error, style = MaterialTheme.typography.bodySmall)
                                }
                                GameList(entries, libraryScroll, profile, store, busy, play, download)
                            }
                        }
                    }
                    HomeTab.Downloaded -> {
                        val entries = remember(games, catalog) {
                            val remote = catalog.associateBy { it.id }
                            games.map { HomeGame(remote[it.id], it) }
                        }
                        if (entries.isEmpty()) {
                            EmptyCollection(R.drawable.ic_downloaded, "还没有下载游戏",
                                action = { TextButton(onClick = { changeTab(HomeTab.Library) }) { Text("去游戏库") } })
                        } else {
                            GameList(entries, downloadedScroll, profile, store, busy,
                                play, download, cloudSaves, deleteLocalGame = { deleting = it })
                        }
                    }
                    HomeTab.Settings -> HomeSettings(
                        profile.username, fastForwardFrames, turbo, showRate, checkForUpdates, updateVersion, logout, busy,
                    )
                }
            }
        }
        NavigationBar(
            modifier = Modifier.navigationBarsPadding().height(64.dp),
            containerColor = colors.surface,
            windowInsets = WindowInsets(0, 0, 0, 0),
        ) {
            HomeTab.entries.forEach { destination ->
                val hasUpdate = destination == HomeTab.Settings && updateVersion != null
                NavigationBarItem(
                    selected = tab == destination,
                    onClick = { changeTab(destination) },
                    modifier = if (hasUpdate) Modifier.semantics { stateDescription = "有更新" } else Modifier,
                    icon = {
                        BadgedBox(badge = {
                            if (hasUpdate) Badge(modifier = Modifier.size(6.dp), containerColor = colors.primary)
                        }) {
                            Icon(painterResource(destination.icon), contentDescription = null)
                        }
                    },
                    label = { Text(destination.label) },
                    colors = NavigationBarItemDefaults.colors(
                        indicatorColor = colors.primary.copy(alpha = .16f),
                        selectedIconColor = colors.primary, selectedTextColor = colors.primary,
                        unselectedIconColor = colors.onSurfaceVariant, unselectedTextColor = colors.onSurfaceVariant,
                    ),
                )
            }
        }
    }
    deleting?.let { game ->
        AlertDialog(
            onDismissRequest = { deleting = null },
            title = { Text("删除「${game.title}」？") },
            text = { Text("将清除本机的游戏文件、存档、金手指和待上传记录。已同步的存档可从云端记录恢复。") },
            confirmButton = {
                TextButton(
                    onClick = { deleting = null; deleteLocalGame(game) }, enabled = !busy,
                    colors = ButtonDefaults.textButtonColors(contentColor = colors.error),
                ) { Text("删除") }
            },
            dismissButton = { TextButton(onClick = { deleting = null }) { Text("取消") } },
        )
    }
}

@Composable
private fun PlatformFilters() {
    Row(
        Modifier.fillMaxWidth().horizontalScroll(rememberScrollState())
            .padding(horizontal = 16.dp, vertical = 2.dp),
        horizontalArrangement = Arrangement.spacedBy(6.dp),
    ) {
        listOf("FC", "MD", "SFC", "GB", "GBA").forEach { platform ->
            val supported = platform == "FC"
            FilterChip(
                selected = supported,
                enabled = supported,
                onClick = {},
                label = { Text(platform) },
                colors = FilterChipDefaults.filterChipColors(
                    selectedContainerColor = MaterialTheme.colorScheme.primary.copy(alpha = .16f),
                    selectedLabelColor = MaterialTheme.colorScheme.primary,
                ),
            )
        }
    }
}

@Composable
private fun GameList(
    entries: List<HomeGame>, scroll: LazyListState, profile: CloudProfile, store: GameStore,
    busy: Boolean, play: (CatalogGame?, Game) -> Unit,
    download: (CatalogGame) -> Unit, cloudSaves: ((Game) -> Unit)? = null,
    deleteLocalGame: ((Game) -> Unit)? = null,
) {
    LazyColumn(
        state = scroll,
        contentPadding = PaddingValues(start = 16.dp, end = 16.dp, top = 4.dp, bottom = 10.dp),
    ) {
        items(entries, key = { it.id }) { item ->
            GameRow(item, profile, store, busy, play, download, cloudSaves, deleteLocalGame)
        }
    }
}

@Composable
private fun GameRow(
    item: HomeGame, profile: CloudProfile, store: GameStore, busy: Boolean,
    play: (CatalogGame?, Game) -> Unit, download: (CatalogGame) -> Unit, cloudSaves: ((Game) -> Unit)?,
    deleteLocalGame: ((Game) -> Unit)?,
) {
    val colors = MaterialTheme.colorScheme
    val context = LocalContext.current
    val game = item.game
    val entry = item.entry
    val sizeLabel = remember(item, context) { Formatter.formatShortFileSize(context, item.size) }
    var more by remember { mutableStateOf(false) }
    Row(
        Modifier.fillMaxWidth().heightIn(min = 68.dp).padding(vertical = 7.dp),
        horizontalArrangement = Arrangement.spacedBy(10.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        GameCover(item.coverHash, entry, game, profile, store)
        Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(4.dp)) {
            Text(item.title, style = MaterialTheme.typography.titleMedium,
                maxLines = 2, overflow = TextOverflow.Ellipsis)
            Text(sizeLabel, color = colors.onSurfaceVariant, style = MaterialTheme.typography.bodySmall)
        }
        FilledTonalButton(
            modifier = Modifier.widthIn(min = 72.dp),
            enabled = !busy,
            onClick = { if (game != null) play(entry, game) else entry?.let(download) },
            colors = ButtonDefaults.filledTonalButtonColors(
                containerColor = if (game == null) colors.surface else colors.primary,
                contentColor = if (game == null) colors.primary else colors.onPrimary,
            ),
            contentPadding = PaddingValues(horizontal = 12.dp),
        ) {
            Text(when {
                game == null -> "获取"
                game.lastPlayed > 0L -> "继续"
                else -> "启动"
            }, maxLines = 1)
        }
        if (game != null && (cloudSaves != null || deleteLocalGame != null)) {
            Box {
                IconButton(onClick = { more = true }, enabled = !busy, modifier = Modifier.width(44.dp)) {
                    Icon(painterResource(R.drawable.ic_more), contentDescription = "${item.title}的更多操作")
                }
                DropdownMenu(expanded = more, onDismissRequest = { more = false }) {
                    if (cloudSaves != null) {
                        DropdownMenuItem(text = { Text("云端记录") }, onClick = {
                            more = false
                            cloudSaves(game)
                        })
                    }
                    if (deleteLocalGame != null) {
                        DropdownMenuItem(text = { Text("删除本地游戏", color = colors.error) }, onClick = {
                            more = false
                            deleteLocalGame(game)
                        })
                    }
                }
            }
        }
    }
}

@Composable
private fun GameCover(hash: String, entry: CatalogGame?, game: Game?, profile: CloudProfile, store: GameStore) {
    val context = LocalContext.current
    val cover by produceState<ImageBitmap?>(null, hash, entry?.id, game?.id, profile) {
        value = null
        if (hash.isEmpty()) return@produceState
        value = withContext(Dispatchers.IO) {
            runCatching {
                val bytes = store.cover(hash) ?: if (entry != null) {
                    CloudApi(context, profile).cover(entry).also { store.cacheCover(hash, it, game) }
                } else return@runCatching null
                val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
                BitmapFactory.decodeByteArray(bytes, 0, bytes.size, bounds)
                var sample = 1
                while (maxOf(bounds.outWidth, bounds.outHeight) / sample > 512) sample *= 2
                BitmapFactory.decodeByteArray(bytes, 0, bytes.size,
                    BitmapFactory.Options().apply { inSampleSize = sample })?.asImageBitmap()
            }.getOrNull()
        }
    }
    val modifier = Modifier.size(54.dp).clip(RoundedCornerShape(8.dp))
    val image = cover
    if (image != null) {
        Image(image, contentDescription = null, modifier = modifier, contentScale = ContentScale.Crop)
    } else {
        Box(
            modifier.background(MaterialTheme.colorScheme.primary.copy(alpha = .07f)),
            contentAlignment = Alignment.Center,
        ) {
            Icon(painterResource(R.drawable.ic_game_controller), contentDescription = null,
                modifier = Modifier.size(26.dp), tint = MaterialTheme.colorScheme.primary.copy(alpha = .68f))
        }
    }
}

@Composable
private fun EmptyCollection(
    icon: Int, title: String, detail: String? = null, action: (@Composable () -> Unit)? = null,
) {
    Box(Modifier.fillMaxSize().padding(20.dp), contentAlignment = Alignment.Center) {
        Column(horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(8.dp)) {
            Box(
                Modifier.size(56.dp).background(MaterialTheme.colorScheme.surface, RoundedCornerShape(16.dp)),
                contentAlignment = Alignment.Center,
            ) {
                Icon(painterResource(icon), contentDescription = null, tint = MaterialTheme.colorScheme.primary)
            }
            Text(title, style = MaterialTheme.typography.titleMedium, textAlign = TextAlign.Center)
            detail?.let {
                Text(it, style = MaterialTheme.typography.bodySmall, textAlign = TextAlign.Center,
                    color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
            action?.invoke()
        }
    }
}

@Composable
private fun HomeSettings(
    username: String, fastForwardFrames: Int, turbo: Int, showRate: (PlayerSettings) -> Unit,
    checkForUpdates: (() -> Unit)?, updateVersion: String?, logout: () -> Unit, busy: Boolean,
) {
    val colors = MaterialTheme.colorScheme
    Column(
        Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(horizontal = 16.dp, vertical = 8.dp),
        verticalArrangement = Arrangement.spacedBy(14.dp),
    ) {
        Card(colors = CardDefaults.cardColors(containerColor = colors.surface), shape = RoundedCornerShape(16.dp)) {
            Row(Modifier.fillMaxWidth().padding(start = 12.dp, end = 4.dp, top = 8.dp, bottom = 8.dp),
                verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                Box(Modifier.size(38.dp).background(colors.primary.copy(alpha = .16f), CircleShape),
                    contentAlignment = Alignment.Center) {
                    Text(username.take(1).uppercase(), color = colors.primary,
                        style = MaterialTheme.typography.titleMedium)
                }
                Column(Modifier.weight(1f)) {
                    Text("账号", style = MaterialTheme.typography.labelMedium, color = colors.onSurfaceVariant)
                    Text(username, style = MaterialTheme.typography.titleSmall,
                        maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
                TextButton(onClick = logout, enabled = !busy) { Text("退出登录", color = if (busy) colors.onSurfaceVariant else colors.error) }
            }
        }
        SettingsGroup("游戏") {
            SettingsRow("快进帧数", "${fastForwardFrames} 帧") { showRate(PlayerSettings.FastForward) }
            HorizontalDivider(Modifier.padding(horizontal = 12.dp), color = colors.outlineVariant)
            SettingsRow("连发频率", "${turbo} 次/秒") { showRate(PlayerSettings.Turbo) }
        }
        SettingsGroup("应用") {
            if (checkForUpdates != null) {
                SettingsRow(
                    "检查更新", updateVersion?.let { "新版 $it" } ?: BuildConfig.VERSION_NAME,
                    highlightValue = updateVersion != null, onClick = checkForUpdates,
                )
            } else {
                SettingsRow("版本", BuildConfig.VERSION_NAME, onClick = null)
            }
        }
    }
}

@Composable
private fun SettingsGroup(label: String, content: @Composable ColumnScope.() -> Unit) {
    Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
        Text(label, Modifier.padding(horizontal = 4.dp), style = MaterialTheme.typography.labelLarge,
            color = MaterialTheme.colorScheme.onSurfaceVariant)
        Card(shape = RoundedCornerShape(16.dp), colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.surface),
            content = content)
    }
}

@Composable
private fun SettingsRow(label: String, value: String, highlightValue: Boolean = false, onClick: (() -> Unit)?) {
    Row(
        Modifier.fillMaxWidth().then(if (onClick != null) Modifier.clickable(onClick = onClick) else Modifier)
            .heightIn(min = 48.dp).padding(horizontal = 12.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        Text(label, Modifier.weight(1f), style = MaterialTheme.typography.bodyLarge)
        Text(
            value,
            color = if (highlightValue) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant,
            style = MaterialTheme.typography.bodyMedium,
        )
        if (onClick != null) Text("›", color = MaterialTheme.colorScheme.primary)
    }
}
