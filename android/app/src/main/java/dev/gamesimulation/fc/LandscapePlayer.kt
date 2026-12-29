package dev.gamesimulation.fc

import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.animation.animateColorAsState
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.rotate
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.detectDragGestures
import androidx.compose.foundation.gestures.waitForUpOrCancellation
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.AbsoluteAlignment
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.PointerId
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogWindowProvider
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.onClick
import androidx.compose.ui.semantics.role
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.DpOffset
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.compose.ui.zIndex
import kotlin.math.roundToInt

// Keep the native video surface independent of the touch overlay.
private val KeyFill = Color(0x80101838)
private val KeyHighlight = Brush.linearGradient(listOf(Color(0x33ffffff), Color(0x05000022)))
private val KeyOutline = Brush.verticalGradient(listOf(Color(0x99ffffff), Color(0x38ffffff)))
private fun Modifier.glassKey(fill: Color = KeyFill) = background(fill, CircleShape)
    .background(KeyHighlight, CircleShape).border(1.dp, KeyOutline, CircleShape)

private val SettingsRailWidth = 64.dp

internal const val MaxControlTransparency = 90

internal enum class PlayerSettings { Menu, Transparency, Display, Region, FastForward, Turbo }

private data class KeyBounds(val x: Float, val y: Float, val width: Float, val height: Float) {
    fun modifier() = Modifier.absoluteOffset(x.dp, y.dp).size(width.dp, height.dp)

    fun pixels(density: Density): Rect = with(density) {
        val left = x.dp.roundToPx()
        val top = y.dp.roundToPx()
        Rect(left.toFloat(), top.toFloat(), (left + width.dp.roundToPx()).toFloat(),
            (top + height.dp.roundToPx()).toFloat())
    }
}

private data class ControlViewport(val width: Float, val height: Float) {
    fun bounds(key: TouchKey, placement: KeyPlacement): KeyBounds {
        val size = minOf(placement.size, width, height / key.heightRatio)
        val keyHeight = size * key.heightRatio
        val left = (width * placement.x / 100f - size / 2).coerceIn(0f, (width - size).coerceAtLeast(0f))
        val top = (height * placement.y / 100f - keyHeight / 2).coerceIn(0f, (height - keyHeight).coerceAtLeast(0f))
        return KeyBounds(left, top, size, keyHeight)
    }

    fun move(key: TouchKey, placement: KeyPlacement, dx: Float, dy: Float): KeyPlacement {
        val bounds = bounds(key, placement)
        val x = (bounds.x + dx).coerceIn(0f, (width - bounds.width).coerceAtLeast(0f))
        val y = (bounds.y + dy).coerceIn(0f, (height - bounds.height).coerceAtLeast(0f))
        return placement.copy(x = (x + bounds.width / 2) / width * 100f, y = (y + bounds.height / 2) / height * 100f)
    }
}

@Composable
internal fun LandscapePlayer(
    emulator: Emulator, layout: ControlLayout, editing: Boolean,
    transparency: Int, changeTransparency: (Int) -> Unit,
    region: VideoRegion, changeRegion: (VideoRegion) -> Unit,
    settings: PlayerSettings?, showSettings: (PlayerSettings?) -> Unit,
    videoFilter: VideoFilter, changeVideoFilter: (VideoFilter) -> Unit,
    displayMode: DisplayMode, changeDisplayMode: (DisplayMode) -> Unit,
    fastForwardFrames: Int, turbo: Int,
    saves: () -> Unit, cheats: () -> Unit, restart: () -> Unit, leave: () -> Unit, edit: () -> Unit, discard: () -> Unit,
    update: ((ControlLayout) -> ControlLayout) -> Unit, saveLayout: () -> Unit,
) {
    BoxWithConstraints(Modifier.fillMaxSize().background(Color.Black)) {
        GameSurface(emulator, displayMode, videoFilter)
        if (editing) Box(Modifier.matchParentSize().background(Color(0x34081230)))
        BoxWithConstraints(
            Modifier.fillMaxSize().windowInsetsPadding(
                WindowInsets.displayCutout.union(WindowInsets.mandatorySystemGestures),
            ),
        ) {
            val gameWidth = (maxWidth - SettingsRailWidth).coerceAtLeast(0.dp)
            val viewport = ControlViewport(gameWidth.value, maxHeight.value)
            Box(Modifier.align(AbsoluteAlignment.TopLeft).width(gameWidth).fillMaxHeight()) {
                if (editing) {
                    ControlEditor(layout, viewport, update, discard, saveLayout)
                }
            }
            if (!editing) {
                val buttonAlpha = 1f - transparency / 100f
                GameControls(emulator, viewport, layout, buttonAlpha) {
                    Box(
                        Modifier.align(AbsoluteAlignment.TopRight).width(SettingsRailWidth).padding(top = 8.dp)
                            .alpha(buttonAlpha),
                        contentAlignment = Alignment.TopCenter,
                    ) {
                        GameSettingsMenu(
                            settings, showSettings, displayMode, videoFilter, region, fastForwardFrames, turbo,
                            edit, cheats, saves, restart, leave,
                        )
                    }
                }
            }
        }
    }
    if (settings == PlayerSettings.Transparency) {
        ControlTransparencyDialog(transparency, changeTransparency) { showSettings(null) }
    }
    if (settings == PlayerSettings.Region) {
        var choice by remember(region) { mutableStateOf(region) }
        val close = { showSettings(null) }
        AlertDialog(
            onDismissRequest = close,
            title = { Text("电视制式") },
            text = {
                Column {
                    Text("切换会重新启动当前游戏，未保存的进度会丢失。", style = MaterialTheme.typography.bodySmall)
                    VideoRegion.entries.forEach { option ->
                        Row(
                            Modifier.fillMaxWidth().selectable(
                                selected = choice == option, role = Role.RadioButton, onClick = { choice = option },
                            ).padding(vertical = 12.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            RadioButton(selected = choice == option, onClick = null)
                            Text(option.label, Modifier.padding(start = 10.dp))
                        }
                    }
                }
            },
            confirmButton = {
                TextButton(enabled = choice != region, onClick = { close(); changeRegion(choice) }) {
                    Text("切换并重启")
                }
            },
            dismissButton = { TextButton(onClick = close) { Text("取消") } },
        )
    }
    if (settings == PlayerSettings.Display) {
        PictureDialog(displayMode, changeDisplayMode, videoFilter, changeVideoFilter) { showSettings(null) }
    }
}

@Composable
internal fun PlayerRateDialog(
    settings: PlayerSettings?, fastForwardFrames: Int, setFastForwardFrames: (Int) -> Unit,
    turbo: Int, setTurbo: (Int) -> Unit, close: () -> Unit,
) {
    when (settings) {
        PlayerSettings.FastForward -> RateDialog(
            "快进帧数", "快进期间每次画面刷新运行 ${fastForwardFrames} 帧。",
            fastForwardFrames, FastForwardFrameRange, setFastForwardFrames, close,
        )
        PlayerSettings.Turbo -> RateDialog(
            "连发频率", "每秒连发 ${turbo} 次。", turbo, 4..15, setTurbo, close,
        )
        else -> Unit
    }
}

@Composable
private fun GameSettingsMenu(
    settings: PlayerSettings?, showSettings: (PlayerSettings?) -> Unit,
    displayMode: DisplayMode, videoFilter: VideoFilter, region: VideoRegion,
    fastForwardFrames: Int, turbo: Int, edit: () -> Unit, cheats: () -> Unit, saves: () -> Unit,
    restart: () -> Unit, leave: () -> Unit,
) {
    val colors = MaterialTheme.colorScheme
    val expanded = settings == PlayerSettings.Menu
    fun choose(action: () -> Unit) {
        showSettings(null)
        action()
    }

    Box {
        IconButton(onClick = { showSettings(PlayerSettings.Menu) },
            modifier = Modifier.size(46.dp).glassKey(if (expanded) colors.primary else KeyFill)) {
            Icon(painterResource(R.drawable.ic_player_settings), contentDescription = "游戏设置", tint = Color.White)
        }
        DropdownMenu(
            expanded = expanded,
            onDismissRequest = { showSettings(null) },
            modifier = Modifier.width(224.dp),
            offset = DpOffset(0.dp, 4.dp),
            shape = RoundedCornerShape(24.dp),
            containerColor = colors.surface.copy(alpha = .96f),
            border = BorderStroke(1.dp, colors.outlineVariant),
        ) {
            Text(
                "游戏设置",
                Modifier.padding(start = 16.dp, end = 16.dp, top = 6.dp, bottom = 4.dp),
                style = MaterialTheme.typography.titleMedium,
                fontWeight = FontWeight.SemiBold,
            )
            Row(Modifier.fillMaxWidth().padding(horizontal = 6.dp), verticalAlignment = Alignment.CenterVertically) {
                TextButton(onClick = { choose(edit) }, modifier = Modifier.weight(1f)) { Text("自定义键位") }
                VerticalDivider(Modifier.height(16.dp))
                TextButton(onClick = { showSettings(PlayerSettings.Transparency) }, modifier = Modifier.weight(1f)) {
                    Text("按键透明度")
                }
            }
            DropdownMenuItem(
                text = { Text("画面与滤镜") },
                trailingIcon = {
                    Column(horizontalAlignment = Alignment.End) {
                        Text(displayMode.label, color = colors.primary)
                        Text(videoFilter.label, color = colors.primary)
                    }
                },
                onClick = { showSettings(PlayerSettings.Display) },
            )
            DropdownMenuItem(
                text = { Text("电视制式") },
                trailingIcon = { Text(region.label, color = colors.primary) },
                onClick = { showSettings(PlayerSettings.Region) },
            )
            DropdownMenuItem(
                text = { Text("快进帧数") },
                trailingIcon = { Text("${fastForwardFrames} 帧", color = colors.primary) },
                onClick = { showSettings(PlayerSettings.FastForward) },
            )
            DropdownMenuItem(
                text = { Text("连发频率") },
                trailingIcon = { Text("${turbo} 次/秒", color = colors.primary) },
                onClick = { showSettings(PlayerSettings.Turbo) },
            )
            DropdownMenuItem(text = { Text("金手指") }, onClick = { choose(cheats) })
            HorizontalDivider(Modifier.padding(horizontal = 12.dp, vertical = 2.dp))
            Row(Modifier.fillMaxWidth().padding(horizontal = 8.dp)) {
                val padding = PaddingValues(horizontal = 2.dp)
                TextButton(onClick = { choose(saves) }, Modifier.weight(1f), contentPadding = padding) { Text("存档") }
                TextButton(onClick = { choose(restart) }, Modifier.weight(1f), contentPadding = padding) { Text("重新启动") }
                TextButton(onClick = { choose(leave) }, Modifier.weight(1f), contentPadding = padding) { Text("退出游戏") }
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun PictureDialog(
    mode: DisplayMode, changeMode: (DisplayMode) -> Unit,
    filter: VideoFilter, changeFilter: (VideoFilter) -> Unit, close: () -> Unit,
) {
    var tab by remember { mutableIntStateOf(0) }
    AlertDialog(
        onDismissRequest = close,
        title = {
            PrimaryTabRow(selectedTabIndex = tab) {
                Tab(selected = tab == 0, onClick = { tab = 0 }, text = { Text("画面显示") })
                Tab(selected = tab == 1, onClick = { tab = 1 }, text = { Text("画面滤镜") })
            }
        },
        text = {
            if (tab == 0) PictureOptions(DisplayMode.entries, mode, changeMode)
            else PictureOptions(VideoFilter.entries, filter, changeFilter)
        },
        confirmButton = { TextButton(onClick = close) { Text("完成") } },
    )
}

@Composable
private fun <T : PictureOption> PictureOptions(options: List<T>, mode: T, change: (T) -> Unit) {
    Column(Modifier.verticalScroll(rememberScrollState())) {
        options.forEach { option ->
            Row(
                Modifier.fillMaxWidth()
                    .selectable(selected = option == mode, role = Role.RadioButton, onClick = { change(option) })
                    .padding(vertical = 5.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                RadioButton(selected = option == mode, onClick = null)
                Column(Modifier.padding(start = 10.dp)) {
                    Text(option.label, style = MaterialTheme.typography.titleSmall)
                    Text(
                        option.description,
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }
            }
        }
    }
}

@Composable
private fun ControlTransparencyDialog(value: Int, change: (Int) -> Unit, close: () -> Unit) {
    Dialog(onDismissRequest = close) {
        // Keep the preview at in-game brightness while the slider is open.
        val window = (LocalView.current.parent as? DialogWindowProvider)?.window
        SideEffect { window?.setDimAmount(0f) }
        Surface(Modifier.widthIn(max = 320.dp), shape = RoundedCornerShape(22.dp), shadowElevation = 6.dp) {
            Column(Modifier.padding(horizontal = 20.dp, vertical = 8.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text("按键透明度", Modifier.weight(1f), style = MaterialTheme.typography.titleMedium)
                    Text("$value%", color = MaterialTheme.colorScheme.primary)
                    TextButton(onClick = close) { Text("完成") }
                }
                Slider(
                    value = value.toFloat(), onValueChange = { change(it.roundToInt()) },
                    valueRange = 0f..MaxControlTransparency.toFloat(), steps = MaxControlTransparency / 5 - 1,
                    modifier = Modifier.semantics { contentDescription = "按键透明度" },
                )
            }
        }
    }
}

@Composable
private fun RateDialog(
    title: String, description: String, value: Int, range: IntRange, change: (Int) -> Unit, close: () -> Unit,
) {
    AlertDialog(
        onDismissRequest = close,
        title = { Text(title) },
        text = {
            Column {
                Text(description)
                Slider(value = value.toFloat(), onValueChange = { change(it.roundToInt()) },
                    valueRange = range.first.toFloat()..range.last.toFloat(), steps = range.last - range.first - 1)
            }
        },
        confirmButton = { TextButton(onClick = close) { Text("完成") } },
    )
}

@Composable
private fun HoldButton(input: FastForwardInput, modifier: Modifier, rewind: Boolean = false) {
    var pressed by remember { mutableStateOf(false) }
    val touch = modifier
            .semantics(mergeDescendants = true) {
                role = Role.Button
                contentDescription = if (rewind) "倒带" else TouchKey.FastForward.label
                onClick {
                    input.press()
                    input.release()
                    true
                }
            }
            .pointerInput(input) {
                try {
                    awaitEachGesture {
                        awaitFirstDown().consume()
                        input.press()
                        pressed = true
                        val up = waitForUpOrCancellation()
                        if (up == null) {
                            input.cancel()
                        } else {
                            up.consume()
                            input.release()
                        }
                        pressed = false
                    }
                } finally {
                    pressed = false
                    input.cancel()
                }
            }
    PlaybackFace(pressed, touch, rewind)
}

@Composable
private fun PlaybackFace(pressed: Boolean, modifier: Modifier, rewind: Boolean) {
    val colors = MaterialTheme.colorScheme
    val background by animateColorAsState(if (pressed) colors.primary else KeyFill, label = "播放键")
    Box(modifier.glassKey(background), contentAlignment = Alignment.Center) {
        Icon(painterResource(if (rewind) R.drawable.ic_rewind else R.drawable.ic_fast_forward), contentDescription = null,
            modifier = Modifier.fillMaxSize(.48f), tint = Color.White)
    }
}

@Composable
private fun GameSurface(emulator: Emulator, mode: DisplayMode, filter: VideoFilter) {
    BoxWithConstraints(Modifier.fillMaxSize().clipToBounds(), contentAlignment = Alignment.Center) {
        // Integer scaling needs physical pixels, independent of the device density.
        val size = gameSurfaceSize(
            constraints.maxWidth.toFloat(), constraints.maxHeight.toFloat(), emulator.videoAspectRatio.toFloat(), mode,
        )
        val modifier = with(LocalDensity.current) { Modifier.requiredSize(size.width.toDp(), size.height.toDp()) }
        AndroidView(
            modifier = modifier,
            factory = { GameVideoView(it, emulator.video) },
            update = { it.select(filter) },
        )
    }
}

@Composable
private fun GameControls(
    emulator: Emulator, viewport: ControlViewport, layout: ControlLayout, buttonAlpha: Float,
    settings: @Composable BoxScope.() -> Unit,
) {
    val bounds = remember(viewport, layout) { layout.visibleKeys.associateWith { viewport.bounds(it, layout[it]) } }
    val density = LocalDensity.current
    val slideRegions = remember(layout, bounds, density) {
        layout.visibleKeys.filter { it in SlidingKeys || it in ComboSlots }.map {
            SlidingKeyRegion(it, bounds.getValue(it).pixels(density), layout.combos[it] ?: it.mask)
        }
    }
    var pressed by remember { mutableIntStateOf(0) }

    var heldCombos by remember { mutableStateOf(emptySet<TouchKey>()) }
    val input = remember(emulator) { GameKeyInput() }
    fun publish(mask: Int) {
        pressed = mask
        emulator.input(GameKeyMask, mask)
    }

    Box(Modifier.fillMaxSize().pointerInput(emulator, slideRegions) {
        val slidingPointers = mutableSetOf<PointerId>()
        try {
            awaitPointerEventScope {
                while (true) {
                    val event = awaitPointerEvent()
                    val points = buildList<Offset> {
                        for (change in event.changes) {
                            if (!change.pressed) {
                                slidingPointers.remove(change.id)
                                continue
                            }
                            // Direct-touch controls consume down before it reaches this parent.
                            if (!change.previousPressed && !change.isConsumed) slidingPointers.add(change.id)
                            if (change.id in slidingPointers) add(change.position)
                        }
                    }
                    val held = mutableSetOf<TouchKey>()
                    publish(input.slide(resolveSlidingKeys(points, slideRegions) { held.add(it) }))
                    heldCombos = held
                }
            }
        } finally {
            heldCombos = emptySet()
            publish(input.slide(0))
        }
    }) {
        for (key in layout.visibleKeys) {
            val position = bounds.getValue(key).modifier().alpha(buttonAlpha)
            when (key) {
                TouchKey.Rewind -> HoldButton(emulator.rewind, position, rewind = true)
                TouchKey.FastForward -> HoldButton(emulator.fastForward, position)
                TouchKey.Start, TouchKey.Select -> DirectGameKey(key, pressed and key.mask, position) {
                    publish(input.direct(key, it))
                }
                else -> {
                    val active = if (key in heldCombos) layout.combos.getValue(key) else pressed and key.mask
                    KeyFace(key, active, position.semantics { contentDescription = key.label })
                }
            }
        }
        settings()
    }
}

@Composable
private fun DirectGameKey(key: TouchKey, current: Int, modifier: Modifier, change: (Int) -> Unit) {
    val send by rememberUpdatedState(change)
    KeyFace(key, current, modifier.semantics { contentDescription = key.label }
        .pointerInput(key) {
            try {
                awaitEachGesture {
                    do {
                        val event = awaitPointerEvent()
                        val inside = event.changes.any {
                            it.pressed && it.position.x in 0f..size.width.toFloat() &&
                                it.position.y in 0f..size.height.toFloat()
                        }
                        val bits = if (inside) key.mask else 0
                        send(bits)
                        event.changes.forEach { it.consume() }
                    } while (event.changes.any { it.pressed })
                }
            } finally {
                send(0)
            }
        })
}

@Composable
private fun KeyFace(key: TouchKey, pressed: Int, modifier: Modifier, selected: Boolean = false) {
    val accent = MaterialTheme.colorScheme.primary
    if (key == TouchKey.Direction) {
        DirectionFace(pressed, accent, modifier.glassKey(if (selected) accent else KeyFill))
    } else {
        val fill by animateColorAsState(if (pressed != 0 || selected) accent else KeyFill, label = "按键底色")
        Box(modifier.glassKey(fill), contentAlignment = Alignment.Center) {
            Text(key.label, color = Color.White, fontWeight = FontWeight.SemiBold,
                maxLines = 1, softWrap = false, style = if (key.heightRatio < 1f) {
                    MaterialTheme.typography.labelSmall
                } else {
                    MaterialTheme.typography.titleMedium
                })
        }
    }
}

@Composable
private fun DirectionFace(pressed: Int, accent: Color, modifier: Modifier) {
    Canvas(modifier) {
        val radius = size.minDimension / 2
        drawCircle(Color.White.copy(alpha = .16f), radius * .32f)
        fun arrow(angle: Float, mask: Int) = rotate(angle) {
            val tip = center.copy(y = radius * .21f)
            val active = pressed and mask != 0
            if (active) drawCircle(accent, radius * .22f, tip.copy(y = radius * .27f))
            for (side in -1..1 step 2) {
                drawLine(Color.White, tip, tip + Offset(side * radius * .09f, radius * .1f),
                    radius * .045f, StrokeCap.Round)
            }
        }
        arrow(0f, Buttons.UP)
        arrow(90f, Buttons.RIGHT)
        arrow(180f, Buttons.DOWN)
        arrow(270f, Buttons.LEFT)
    }
}

@Composable
private fun ControlEditor(
    layout: ControlLayout, viewport: ControlViewport, update: ((ControlLayout) -> ControlLayout) -> Unit,
    discard: () -> Unit, save: () -> Unit,
) {
    var selected by remember { mutableStateOf(TouchKey.A) }
    var chooseKey by remember { mutableStateOf(false) }
    var numeric by remember { mutableStateOf(false) }
    var comboDialog by remember { mutableStateOf(false) }
    val latestUpdate by rememberUpdatedState(update)
    fun moveKey(key: TouchKey, transform: (KeyPlacement) -> KeyPlacement) {
        latestUpdate { it.update(key, transform(it[key])) }
    }
    val accent = MaterialTheme.colorScheme.primary

    Box(Modifier.fillMaxSize()) {
        layout.visibleKeys.forEach { key ->
            androidx.compose.runtime.key(key) {
                val bounds = viewport.bounds(key, layout[key])
                val isSelected = selected == key
                Box(bounds.modifier().zIndex(if (isSelected) 1f else 0f)
                    .semantics { contentDescription = "移动 ${key.label}" }
                    .clickable { selected = key }
                    .pointerInput(key, viewport) {
                        // A separate handle would expand to a 48 dp touch target over the key's center.
                        var resize = false
                        detectDragGestures(
                            onDragStart = { down, _, _ ->
                                val corner = minOf(22.dp.toPx(), minOf(size.width, size.height) * .45f)
                                resize = selected == key && key.fixedSize == null &&
                                    down.position.x >= size.width - corner && down.position.y >= size.height - corner
                                selected = key
                            },
                            orientationLock = null, onDragEnd = {}, onDragCancel = {}, shouldAwaitTouchSlop = { true },
                        ) { change, delta ->
                            change.consume()
                            val dx = delta.x / density
                            val dy = delta.y / density
                            moveKey(key) {
                                if (resize) it.copy(size = it.size + dx + dy) else viewport.move(key, it, dx, dy)
                            }
                        }
                    }) {
                    if (key == TouchKey.FastForward || key == TouchKey.Rewind) {
                        PlaybackFace(isSelected, Modifier.fillMaxSize(), rewind = key == TouchKey.Rewind)
                    } else {
                        KeyFace(key, 0, Modifier.fillMaxSize(), isSelected)
                    }
                    if (isSelected) {
                        Box(Modifier.matchParentSize().border(2.dp, Color.White, CircleShape))
                    }
                    if (isSelected && key.fixedSize == null) {
                        Box(Modifier.align(Alignment.BottomEnd).offset(6.dp, 6.dp).size(26.dp)
                            .background(Color.White, CircleShape)
                            .semantics { contentDescription = "缩放 ${key.label}" }, contentAlignment = Alignment.Center) {
                            Text("↘", color = accent, fontWeight = FontWeight.Bold)
                        }
                    }
                }
            }
        }
        if (comboDialog) return@Box
        val toolbarAlign = if (layout[selected].y < 30f) Alignment.BottomCenter else Alignment.TopCenter
        Surface(Modifier.align(toolbarAlign).padding(6.dp).zIndex(2f), shape = CircleShape, shadowElevation = 5.dp,
            color = MaterialTheme.colorScheme.surface.copy(alpha = .96f)) {
            Row(horizontalArrangement = Arrangement.Center, verticalAlignment = Alignment.CenterVertically) {
                TextButton(onClick = discard) { Text("取消") }
                Box {
                    TextButton(onClick = { chooseKey = true }) { Text("${selected.label} ▾") }
                    DropdownMenu(chooseKey, { chooseKey = false }) {
                        layout.visibleKeys.forEach { key ->
                            DropdownMenuItem(text = { Text(key.label) }, onClick = { selected = key; chooseKey = false })
                        }
                    }
                }
                TextButton(onClick = { numeric = true }) { Text("输入数值") }
                TextButton(onClick = { comboDialog = true }) {
                    Text("组合键 ${layout.combos.size}/${ComboSlots.size}")
                }
                Button(onClick = save, modifier = Modifier.padding(end = 5.dp).height(38.dp),
                    contentPadding = PaddingValues(horizontal = 16.dp)) { Text("保存") }
            }
        }
    }
    if (comboDialog) ComboDialog(layout, selected, close = { comboDialog = false }) { key, mask ->
        selected = if (mask == null) TouchKey.A else key
        update { if (mask == null) it.removeCombo(key) else it.configureCombo(key, mask) }
        comboDialog = false
    }
    if (numeric) PlacementDialog(selected, layout[selected], close = { numeric = false }) { placement ->
        moveKey(selected) { placement }
        numeric = false
    }
}

@Composable
private fun PlacementDialog(key: TouchKey, placement: KeyPlacement, close: () -> Unit, apply: (KeyPlacement) -> Unit) {
    var x by remember(key) { mutableStateOf(placement.x.roundToInt().toString()) }
    var y by remember(key) { mutableStateOf(placement.y.roundToInt().toString()) }
    var size by remember(key) { mutableStateOf(placement.size.roundToInt().toString()) }
    val positionX = x.toFloatOrNull()?.takeIf { it in 0f..100f }
    val positionY = y.toFloatOrNull()?.takeIf { it in 0f..100f }
    val width = key.fixedSize ?: size.toFloatOrNull()?.takeIf { it in 36f..180f }
    AlertDialog(
        onDismissRequest = close,
        title = { Text(if (key.fixedSize == null) "${key.label} 的位置和大小" else "${key.label} 的位置") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Text("坐标以屏幕可用区域的左上角为起点，定位到按键中心。")
                Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    NumberField("X (%)", x, { x = it }, Modifier.weight(1f))
                    NumberField("Y (%)", y, { y = it }, Modifier.weight(1f))
                    if (key.fixedSize == null) {
                        NumberField("大小 (dp)", size, { size = it }, Modifier.weight(1.2f))
                    }
                }
                Text(if (key.fixedSize == null) "X、Y 为 0–100，大小为 36–180 dp。" else "X、Y 为 0–100。",
                    style = MaterialTheme.typography.bodySmall)
                key.sizePartner?.let { Text("与 ${it.label} 共用大小。", style = MaterialTheme.typography.bodySmall) }
            }
        },
        confirmButton = {
            TextButton(enabled = positionX != null && positionY != null && width != null, onClick = {
                if (positionX != null && positionY != null && width != null) apply(KeyPlacement(positionX, positionY, width))
            }) { Text("应用") }
        },
        dismissButton = { TextButton(onClick = close) { Text("取消") } },
    )
}

@Composable
private fun NumberField(label: String, value: String, change: (String) -> Unit, modifier: Modifier) {
    OutlinedTextField(value, change, modifier, label = { Text(label, maxLines = 1, softWrap = false) }, singleLine = true,
        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal))
}
