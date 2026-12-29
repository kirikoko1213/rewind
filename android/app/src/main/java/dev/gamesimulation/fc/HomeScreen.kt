package dev.gamesimulation.fc

import android.graphics.BitmapFactory
import android.text.format.Formatter
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.spring
import androidx.compose.foundation.selection.selectable
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.sp
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.itemsIndexed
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
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.unit.LayoutDirection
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
    Downloaded("我的游戏", R.drawable.ic_game_controller),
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
    var query by rememberSaveable { mutableStateOf("") }
    val focus = LocalFocusManager.current
    BackHandler(tab == HomeTab.Library && query.isNotEmpty()) {
        query = ""
        focus.clearFocus()
    }
    val libraryScroll = rememberLazyListState()
    val downloadedScroll = rememberLazyListState()
    val colors = MaterialTheme.colorScheme
    val busy = loading || downloading != null
    var deleting by remember { mutableStateOf<Game?>(null) }
    Box(Modifier.fillMaxSize().background(colors.background)
        .windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Top + WindowInsetsSides.Horizontal))) {
        Box(Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
            Column(Modifier.widthIn(max = 840.dp).fillMaxSize().imePadding()) {
                Row(
                    Modifier.fillMaxWidth().padding(start = 16.dp, end = 8.dp, top = 6.dp, bottom = 4.dp)
                        .heightIn(min = 48.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text(tab.label, if (tab == HomeTab.Library) Modifier else Modifier.weight(1f),
                        style = MaterialTheme.typography.headlineLarge, fontWeight = FontWeight.Bold)
                    if (tab == HomeTab.Library) {
                        LibrarySearch(query, { query = it }, Modifier.weight(1f).padding(start = 12.dp, end = 4.dp))
                        FilledIconButton(onClick = refresh, enabled = !busy && !catalogLoading,
                            colors = IconButtonDefaults.filledIconButtonColors(
                                containerColor = colors.surface, contentColor = colors.primary)) {
                            Icon(painterResource(R.drawable.ic_refresh), contentDescription = "刷新游戏库")
                        }
                    }
                }
                if (busy || (tab == HomeTab.Library && catalogLoading)) {
                    LinearProgressIndicator(Modifier.fillMaxWidth())
                }
                when (tab) {
                    HomeTab.Library -> {
                        val searching = query.isNotBlank()
                        val cached = remember(games) { games.associateBy { it.id } }
                        val entries = remember(cached, catalog, query) {
                            catalog.searchCatalog(query).map { HomeGame(it, cached[it.id]) }
                        }
                        when {
                            entries.isEmpty() && catalogLoading -> Unit
                            catalog.isEmpty() && catalogError != null -> EmptyCollection(
                                R.drawable.ic_library, "游戏库加载失败", catalogError,
                                action = { TextButton(onClick = refresh, enabled = !busy) { Text("重试") } },
                            )
                            entries.isEmpty() && searching -> EmptyCollection(
                                R.drawable.ic_search, "没有找到匹配的游戏", "试试其他游戏名或分类",
                            )
                            entries.isEmpty() -> EmptyCollection(R.drawable.ic_library,
                                if (catalog.isEmpty()) "云端暂无游戏" else "暂无可在安卓端游玩的游戏")
                            else -> {
                                if (catalogError != null) {
                                    Text("刷新失败 · $catalogError",
                                        Modifier.padding(horizontal = 16.dp, vertical = 4.dp),
                                        color = colors.error, style = MaterialTheme.typography.bodySmall)
                                }
                                if (searching) {
                                    Text("全部分类 · ${entries.size} 款游戏",
                                        Modifier.padding(horizontal = 16.dp, vertical = 4.dp),
                                        style = MaterialTheme.typography.labelMedium, color = colors.onSurfaceVariant)
                                }
                                val scroll = if (searching) key(query) { rememberLazyListState() } else libraryScroll
                                GameList(entries, scroll, profile, store, busy, play, download,
                                    featured = if (searching) null else remember(entries) {
                                        entries.maxByOrNull { it.game?.lastPlayed ?: -1L }?.takeIf { it.game != null }
                                            ?: entries.firstOrNull { it.coverHash.isNotEmpty() } ?: entries.first()
                                    })
                            }
                        }
                    }
                    HomeTab.Downloaded -> {
                        val entries = remember(games, catalog) {
                            val remote = catalog.filter { it.playable }.associateBy { it.id }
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
        Box(Modifier.align(Alignment.BottomCenter).fillMaxWidth()
            .background(Brush.verticalGradient(listOf(Color.Transparent, colors.background, colors.background)))
            .navigationBarsPadding().height(100.dp))
        Surface(
            modifier = Modifier.align(Alignment.BottomCenter).navigationBarsPadding()
                .padding(horizontal = 22.dp, vertical = 10.dp).widthIn(max = 420.dp).fillMaxWidth(),
            shape = CircleShape, color = colors.surface.copy(alpha = .96f), shadowElevation = 9.dp,
        ) {
            val position by animateFloatAsState(
                targetValue = tab.ordinal.toFloat(),
                animationSpec = spring(stiffness = 550f),
                label = "底部导航选中位置",
            )
            Row(Modifier.padding(5.dp).drawBehind {
                val width = size.width / HomeTab.entries.size
                val x = if (layoutDirection == LayoutDirection.Ltr) position * width
                    else size.width - (position + 1f) * width
                drawRoundRect(
                    color = colors.primaryContainer,
                    topLeft = Offset(x, 0f),
                    size = Size(width, size.height),
                    cornerRadius = CornerRadius(size.height / 2f),
                )
            }) {
                HomeTab.entries.forEach { destination ->
                    val selected = tab == destination
                    val hasUpdate = destination == HomeTab.Settings && updateVersion != null
                    val tint by animateColorAsState(if (selected) colors.primary else colors.onSurface)
                    Column(
                        Modifier.weight(1f).clip(CircleShape)
                            .selectable(
                                selected = selected, role = Role.Tab,
                                interactionSource = null, indication = null,
                            ) { changeTab(destination) }
                            .semantics { if (hasUpdate) stateDescription = "有更新" }
                            .heightIn(min = 52.dp).padding(vertical = 5.dp),
                        horizontalAlignment = Alignment.CenterHorizontally,
                        verticalArrangement = Arrangement.Center,
                    ) {
                        BadgedBox(badge = { if (hasUpdate) Badge() }) {
                            Icon(painterResource(destination.icon), null, Modifier.size(23.dp), tint = tint)
                        }
                        Text(destination.label, color = tint, style = MaterialTheme.typography.labelSmall)
                    }
                }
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
private fun LibrarySearch(query: String, change: (String) -> Unit, modifier: Modifier) {
    val colors = MaterialTheme.colorScheme
    val focus = LocalFocusManager.current
    BasicTextField(
        value = query, onValueChange = change, singleLine = true,
        modifier = modifier.height(44.dp).background(colors.surface, CircleShape),
        textStyle = MaterialTheme.typography.bodyMedium.copy(color = colors.onSurface),
        cursorBrush = SolidColor(colors.primary),
        keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
        keyboardActions = KeyboardActions(onSearch = { focus.clearFocus() }),
        decorationBox = { field ->
            Row(Modifier.padding(start = 12.dp), verticalAlignment = Alignment.CenterVertically) {
                Icon(painterResource(R.drawable.ic_search), "搜索全部分类", Modifier.size(19.dp),
                    tint = colors.onSurfaceVariant)
                Box(Modifier.weight(1f).padding(horizontal = 6.dp)) {
                    if (query.isEmpty()) Text("搜索全部分类", color = colors.onSurfaceVariant,
                        style = MaterialTheme.typography.bodyMedium, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    field()
                }
                if (query.isNotEmpty()) IconButton(onClick = { change("") }, modifier = Modifier.size(44.dp)) {
                    Icon(painterResource(R.drawable.ic_clear), "清空搜索", Modifier.size(18.dp))
                }
            }
        },
    )
}

@Composable
private fun PlatformFilters() {
    val colors = MaterialTheme.colorScheme
    Row(Modifier.fillMaxWidth().padding(vertical = 12.dp).background(colors.surfaceVariant, CircleShape)
        .padding(3.dp)) {
        listOf("FC", "MD", "SFC", "GB", "GBA").forEach { platform ->
            val supported = platform == "FC"
            Surface(Modifier.weight(1f), shape = CircleShape, shadowElevation = if (supported) 1.dp else 0.dp,
                color = if (supported) colors.surface else Color.Transparent) {
                Text(platform, Modifier.padding(vertical = 5.dp), textAlign = TextAlign.Center,
                    color = if (supported) colors.onSurface else colors.onSurfaceVariant.copy(alpha = .7f),
                    style = MaterialTheme.typography.labelLarge)
            }
        }
    }
}

@Composable
private fun FeaturedGame(item: HomeGame, profile: CloudProfile, store: GameStore, busy: Boolean, launch: () -> Unit) {
    val shape = RoundedCornerShape(24.dp)
    Box(Modifier.fillMaxWidth().height(164.dp).clip(shape)
        .background(Brush.linearGradient(listOf(Color(0xff627fff), Color(0xff422873))))
        .clickable(enabled = !busy, role = Role.Button, onClick = launch)) {
        GameCover(item.coverHash, item.entry, item.game, profile, store, Modifier.fillMaxSize())
        Box(Modifier.matchParentSize().background(Brush.verticalGradient(
            listOf(Color.Transparent, Color(0x22000020), Color(0xd9090b28)))))
        Row(Modifier.align(Alignment.BottomStart).padding(16.dp),
            verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
            Column(Modifier.weight(1f)) {
                Text(when {
                    item.game == null -> "获取游戏"
                    item.game.lastPlayed > 0 -> "继续游戏"
                    else -> "开始游戏"
                }, color = Color.White, style = MaterialTheme.typography.labelMedium)
                Text(item.title, color = Color.White, fontWeight = FontWeight.Bold, fontSize = 23.sp,
                    maxLines = 1, overflow = TextOverflow.Ellipsis)
            }
            Box(Modifier.size(46.dp).background(Color.White, CircleShape), contentAlignment = Alignment.Center) {
                Icon(painterResource(if (item.game == null) R.drawable.ic_cloud_download else R.drawable.ic_play),
                    null, tint = Color(0xff171832))
            }
        }
    }
}

@Composable
private fun GameList(
    entries: List<HomeGame>, scroll: LazyListState, profile: CloudProfile, store: GameStore,
    busy: Boolean, play: (CatalogGame?, Game) -> Unit,
    download: (CatalogGame) -> Unit, cloudSaves: ((Game) -> Unit)? = null,
    deleteLocalGame: ((Game) -> Unit)? = null, featured: HomeGame? = null,
) {
    LazyColumn(
        modifier = Modifier.navigationBarsPadding(), state = scroll,
        contentPadding = PaddingValues(start = 16.dp, end = 16.dp, top = 4.dp, bottom = 94.dp),
    ) {
        if (featured != null) {
            item(key = "featured") {
                FeaturedGame(featured, profile, store, busy) {
                    if (featured.game != null) play(featured.entry, featured.game) else featured.entry?.let(download)
                }
                PlatformFilters()
            }
        }
        itemsIndexed(entries, key = { _, item -> item.id }) { index, item ->
            val top = if (index == 0) 22.dp else 0.dp
            val bottom = if (index == entries.lastIndex) 22.dp else 0.dp
            Column(Modifier.background(MaterialTheme.colorScheme.surface,
                RoundedCornerShape(top, top, bottom, bottom)).padding(horizontal = 12.dp)) {
                if (index > 0) HorizontalDivider(Modifier.padding(start = 60.dp), thickness = .5.dp)
                GameRow(item, profile, store, busy, play, download, cloudSaves, deleteLocalGame)
            }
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
    Row(
        Modifier.fillMaxWidth().heightIn(min = 68.dp).padding(vertical = 7.dp),
        horizontalArrangement = Arrangement.spacedBy(10.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        GameCover(item.coverHash, entry, game, profile, store)
        Column(Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(4.dp)) {
            Text(item.title, style = MaterialTheme.typography.titleMedium,
                maxLines = 2, overflow = TextOverflow.Ellipsis)
            Text("${entry?.platformLabel ?: "FC"}  ·  $sizeLabel", color = colors.onSurfaceVariant, style = MaterialTheme.typography.bodySmall)
        }
        if (entry != null && !entry.playable) {
            Text("暂不支持", style = MaterialTheme.typography.labelMedium, color = colors.onSurfaceVariant)
        } else if (game != null && (cloudSaves != null || deleteLocalGame != null)) {
            DownloadedActions(game, busy, { play(entry, game) }, cloudSaves, deleteLocalGame)
        } else FilledTonalButton(
            modifier = Modifier.widthIn(min = 62.dp).height(34.dp),
            enabled = !busy,
            onClick = { if (game != null) play(entry, game) else entry?.let(download) },
            colors = ButtonDefaults.filledTonalButtonColors(
                containerColor = colors.primaryContainer,
                contentColor = colors.primary,
            ),
            contentPadding = PaddingValues(horizontal = 12.dp),
        ) {
            if (game == null) {
                Icon(painterResource(R.drawable.ic_cloud_download), "获取${item.title}", Modifier.size(22.dp))
            } else Text(if (game.lastPlayed > 0L) "继续" else "开始", maxLines = 1)
        }
    }
}

@Composable
private fun DownloadedActions(
    game: Game, busy: Boolean, play: () -> Unit,
    cloudSaves: ((Game) -> Unit)?, deleteLocalGame: ((Game) -> Unit)?,
) {
    val colors = MaterialTheme.colorScheme
    var expanded by remember(game.id) { mutableStateOf(false) }
    val moreBackground by animateColorAsState(
        if (expanded) colors.primaryContainer else Color.Transparent, label = "更多操作背景",
    )
    Row(verticalAlignment = Alignment.CenterVertically) {
        IconButton(onClick = play, enabled = !busy) {
            Box(Modifier.size(36.dp).background(colors.primaryContainer, CircleShape), contentAlignment = Alignment.Center) {
                val action = if (game.lastPlayed > 0L) "继续" else "开始"
                Icon(painterResource(R.drawable.ic_play), "$action${game.title}", Modifier.size(21.dp),
                    tint = colors.primary.copy(alpha = if (busy) .38f else 1f))
            }
        }
        Box {
            IconButton(onClick = { expanded = true }, enabled = !busy,
                colors = IconButtonDefaults.iconButtonColors(contentColor = colors.primary)) {
                Box(Modifier.size(36.dp).background(moreBackground, CircleShape), contentAlignment = Alignment.Center) {
                    Icon(painterResource(R.drawable.ic_more), "${game.title}的更多操作")
                }
            }
            DropdownMenu(
                expanded = expanded, onDismissRequest = { expanded = false },
                modifier = Modifier.width(204.dp),
                shape = RoundedCornerShape(20.dp),
                containerColor = colors.surface.copy(alpha = .98f),
                tonalElevation = 0.dp, shadowElevation = 12.dp,
                border = BorderStroke(.5.dp, colors.outlineVariant),
            ) {
                if (cloudSaves != null) {
                    DropdownMenuItem(
                        text = { Text("云端记录", style = MaterialTheme.typography.bodyLarge) },
                        trailingIcon = { Icon(painterResource(R.drawable.ic_cloud_history), null, Modifier.size(22.dp)) },
                        onClick = { expanded = false; cloudSaves(game) },
                    )
                }
                if (cloudSaves != null && deleteLocalGame != null) {
                    HorizontalDivider(Modifier.padding(horizontal = 16.dp), thickness = .5.dp)
                }
                if (deleteLocalGame != null) {
                    DropdownMenuItem(
                        text = { Text("删除本地游戏", style = MaterialTheme.typography.bodyLarge) },
                        trailingIcon = { Icon(painterResource(R.drawable.ic_trash), null, Modifier.size(21.dp)) },
                        colors = MenuDefaults.itemColors(textColor = colors.error, trailingIconColor = colors.error),
                        onClick = { expanded = false; deleteLocalGame(game) },
                    )
                }
            }
        }
    }
}

@Composable
private fun GameCover(hash: String, entry: CatalogGame?, game: Game?, profile: CloudProfile, store: GameStore,
    modifier: Modifier = Modifier.size(50.dp).clip(RoundedCornerShape(12.dp)),
) {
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
        Modifier.fillMaxSize().navigationBarsPadding().verticalScroll(rememberScrollState())
            .padding(start = 16.dp, end = 16.dp, top = 8.dp, bottom = 96.dp),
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
