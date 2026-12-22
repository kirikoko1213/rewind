package dev.gamesimulation.fc

import android.view.SurfaceHolder
import android.view.SurfaceView
import androidx.compose.animation.animateColorAsState
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.detectDragGestures
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.compose.ui.zIndex
import kotlin.math.abs
import kotlin.math.roundToInt

private val KeyFill = Color.Black.copy(alpha = .48f)
private val KeyOutline = Color.White.copy(alpha = .46f)
private val KeyLabel = Color(0xfff4eee2)

private data class KeyBounds(val x: Float, val y: Float, val width: Float, val height: Float) {
    fun modifier() = Modifier.absoluteOffset(x.dp, y.dp).size(width.dp, height.dp)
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
    game: Game, emulator: Emulator, layout: ControlLayout, canEdit: Boolean, editing: Boolean,
    saves: () -> Unit, cheats: () -> Unit, leave: () -> Unit, edit: () -> Unit, discard: () -> Unit,
    update: (TouchKey, (KeyPlacement) -> KeyPlacement) -> Unit, lock: () -> Unit,
) {
    Box(Modifier.fillMaxSize().background(Color.Black)) {
        GameSurface(emulator)
        BoxWithConstraints(
            Modifier.fillMaxSize()
                .windowInsetsPadding(WindowInsets.displayCutout.union(WindowInsets.mandatorySystemGestures))
        ) {
            val viewport = ControlViewport(maxWidth.value, maxHeight.value)
            if (editing) {
                ControlEditor(layout, viewport, update, discard, lock)
            } else {
                val headerWidth = minOf(maxWidth, (maxHeight * emulator.videoAspectRatio.toFloat() + 82.dp)
                    .coerceAtLeast(288.dp))
                PlayerHeader(game, saves, cheats, leave, edit.takeIf { canEdit },
                    Modifier.align(Alignment.TopCenter).width(headerWidth))
                TouchKey.entries.forEach { key ->
                    val bounds = viewport.bounds(key, layout[key])
                    PlayKey(key, emulator, bounds.modifier())
                }
            }
        }
    }
}

@Composable
private fun PlayerHeader(
    game: Game, saves: () -> Unit, cheats: () -> Unit, leave: () -> Unit, edit: (() -> Unit)?, modifier: Modifier,
) {
    val colors = ButtonDefaults.textButtonColors(containerColor = KeyFill, contentColor = KeyLabel)
    Row(
        modifier.fillMaxWidth().padding(horizontal = 8.dp, vertical = 4.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(6.dp),
    ) {
        TextButton(onClick = leave, colors = colors) { Text("返回") }
        Text(game.title, Modifier.weight(1f).wrapContentWidth()
            .background(KeyFill, RoundedCornerShape(8.dp)).padding(horizontal = 8.dp, vertical = 4.dp),
            color = KeyLabel, fontWeight = FontWeight.SemiBold, maxLines = 1, overflow = TextOverflow.Ellipsis)
        if (edit != null) TextButton(onClick = edit, colors = colors) { Text("键位") }
        TextButton(onClick = cheats, colors = colors) { Text("金手指") }
        TextButton(onClick = saves, colors = colors) { Text("存档") }
    }
}

@Composable
private fun GameSurface(emulator: Emulator) {
    AndroidView(modifier = Modifier.fillMaxSize(), factory = { context ->
        SurfaceView(context).apply {
            holder.addCallback(object : SurfaceHolder.Callback {
                override fun surfaceCreated(holder: SurfaceHolder) { emulator.surface = holder }
                override fun surfaceChanged(holder: SurfaceHolder, format: Int, width: Int, height: Int) {
                    emulator.redrawPausedSurface(holder)
                }
                override fun surfaceDestroyed(holder: SurfaceHolder) {
                    if (emulator.surface === holder) emulator.surface = null
                }
            })
        }
    })
}

@Composable
private fun PlayKey(key: TouchKey, emulator: Emulator, modifier: Modifier) {
    var current by remember { mutableIntStateOf(0) }
    KeyFace(key, current, modifier.semantics { contentDescription = key.label }
        .pointerInput(emulator, key) {
            try {
                awaitEachGesture {
                    do {
                        val event = awaitPointerEvent()
                        val pointer = event.changes.firstOrNull {
                            it.pressed && it.position.x in 0f..size.width.toFloat() &&
                                it.position.y in 0f..size.height.toFloat()
                        }
                        var bits = 0
                        if (pointer != null) {
                            if (key == TouchKey.Direction) {
                                val x = pointer.position.x / size.width - .5f
                                val y = pointer.position.y / size.height - .5f
                                if (abs(x) > .13f) bits = bits or if (x < 0) Buttons.LEFT else Buttons.RIGHT
                                if (abs(y) > .13f) bits = bits or if (y < 0) Buttons.UP else Buttons.DOWN
                            } else {
                                bits = key.mask
                            }
                        }
                        current = bits
                        emulator.input(key.mask, bits)
                        event.changes.forEach { it.consume() }
                    } while (event.changes.any { it.pressed })
                }
            } finally {
                current = 0
                emulator.input(key.mask, 0)
            }
        })
}

@Composable
private fun KeyFace(key: TouchKey, pressed: Int, modifier: Modifier) {
    val accent = MaterialTheme.colorScheme.primary
    if (key == TouchKey.Direction) {
        DirectionFace(pressed, accent, modifier)
    } else {
        val fill by animateColorAsState(if (pressed != 0) accent else KeyFill, label = "按键底色")
        Box(modifier.background(fill, CircleShape)
            .border(1.dp, if (pressed != 0) accent else KeyOutline, CircleShape), contentAlignment = Alignment.Center) {
            Text(key.label, color = if (pressed != 0) Color.Black else KeyLabel, fontWeight = FontWeight.SemiBold,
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
    val shape = RoundedCornerShape(13.dp)
    BoxWithConstraints(modifier, contentAlignment = Alignment.Center) {
        val size = maxWidth
        Box(Modifier.size(size * .96f, size * .36f).background(KeyFill, shape).border(1.dp, KeyOutline, shape))
        Box(Modifier.size(size * .36f, size * .96f).background(KeyFill, shape).border(1.dp, KeyOutline, shape))
        Box(Modifier.size(size * .32f).background(KeyFill, RoundedCornerShape(5.dp)))
        Text("▲", Modifier.align(Alignment.TopCenter).padding(top = size * .08f),
            color = if (pressed and Buttons.UP != 0) accent else KeyLabel)
        Text("▼", Modifier.align(Alignment.BottomCenter).padding(bottom = size * .08f),
            color = if (pressed and Buttons.DOWN != 0) accent else KeyLabel)
        Text("◀", Modifier.align(Alignment.CenterStart).padding(start = size * .1f),
            color = if (pressed and Buttons.LEFT != 0) accent else KeyLabel)
        Text("▶", Modifier.align(Alignment.CenterEnd).padding(end = size * .1f),
            color = if (pressed and Buttons.RIGHT != 0) accent else KeyLabel)
    }
}

@Composable
private fun ControlEditor(
    layout: ControlLayout, viewport: ControlViewport, update: (TouchKey, (KeyPlacement) -> KeyPlacement) -> Unit,
    discard: () -> Unit, lock: () -> Unit,
) {
    var selected by remember { mutableStateOf(TouchKey.A) }
    var chooseKey by remember { mutableStateOf(false) }
    var numeric by remember { mutableStateOf(false) }
    var confirmLock by remember { mutableStateOf(false) }
    val latestUpdate by rememberUpdatedState(update)
    val accent = MaterialTheme.colorScheme.primary

    Box(Modifier.fillMaxSize()) {
        TouchKey.entries.forEach { key ->
            androidx.compose.runtime.key(key) {
                val bounds = viewport.bounds(key, layout[key])
                val isSelected = selected == key
                Box(bounds.modifier().zIndex(if (isSelected) 1f else 0f)
                    .semantics { contentDescription = "移动 ${key.label}" }
                    .clickable { selected = key }
                    .pointerInput(key, viewport) {
                        detectDragGestures(onDragStart = { selected = key }) { change, delta ->
                            change.consume()
                            val dx = delta.x / density
                            val dy = delta.y / density
                            latestUpdate(key) { viewport.move(key, it, dx, dy) }
                        }
                    }) {
                    KeyFace(key, 0, Modifier.fillMaxSize())
                    if (isSelected) {
                        Box(Modifier.matchParentSize().border(1.dp, accent, RoundedCornerShape(8.dp)))
                        Box(Modifier.align(Alignment.BottomEnd).size(26.dp).background(accent, CircleShape)
                            .semantics { contentDescription = "缩放 ${key.label}" }
                            .pointerInput(key) {
                                detectDragGestures { change, delta ->
                                    change.consume()
                                    val amount = (delta.x + delta.y) / density
                                    latestUpdate(key) { it.copy(size = it.size + amount) }
                                }
                            }, contentAlignment = Alignment.Center) {
                            Text("↘", color = Color.Black)
                        }
                    }
                }
            }
        }
        val toolbarAlign = if (layout[selected].y < 30f) Alignment.BottomCenter else Alignment.TopCenter
        Surface(Modifier.align(toolbarAlign).padding(6.dp).zIndex(2f), shape = RoundedCornerShape(12.dp),
            color = MaterialTheme.colorScheme.surface.copy(alpha = .94f)) {
            Row(horizontalArrangement = Arrangement.Center, verticalAlignment = Alignment.CenterVertically) {
                TextButton(onClick = discard) { Text("取消") }
                Box {
                    TextButton(onClick = { chooseKey = true }) { Text("${selected.label} ▾") }
                    DropdownMenu(chooseKey, { chooseKey = false }) {
                        TouchKey.entries.forEach { key ->
                            DropdownMenuItem(text = { Text(key.label) }, onClick = { selected = key; chooseKey = false })
                        }
                    }
                }
                TextButton(onClick = { numeric = true }) { Text("输入数值") }
                TextButton(onClick = { confirmLock = true }) { Text("保存并锁定") }
            }
        }
    }
    if (numeric) PlacementDialog(selected, layout[selected], close = { numeric = false }) { placement ->
        update(selected) { placement }
        numeric = false
    }
    if (confirmLock) AlertDialog(
        onDismissRequest = { confirmLock = false },
        title = { Text("锁定键位布局？") },
        text = { Text("保存后，按键的位置和尺寸无法再修改。") },
        dismissButton = { TextButton(onClick = { confirmLock = false }) { Text("继续编辑") } },
        confirmButton = { TextButton(onClick = { confirmLock = false; lock() }) { Text("确认锁定") } },
    )
}

@Composable
private fun PlacementDialog(key: TouchKey, placement: KeyPlacement, close: () -> Unit, apply: (KeyPlacement) -> Unit) {
    var x by remember(key) { mutableStateOf(placement.x.roundToInt().toString()) }
    var y by remember(key) { mutableStateOf(placement.y.roundToInt().toString()) }
    var size by remember(key) { mutableStateOf(placement.size.roundToInt().toString()) }
    val positionX = x.toFloatOrNull()?.takeIf { it in 0f..100f }
    val positionY = y.toFloatOrNull()?.takeIf { it in 0f..100f }
    val width = size.toFloatOrNull()?.takeIf { it in 36f..180f }
    AlertDialog(
        onDismissRequest = close,
        title = { Text("${key.label} 的位置和大小") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Text("坐标以屏幕可用区域的左上角为起点，定位到按键中心。")
                Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    NumberField("X (%)", x, { x = it }, Modifier.weight(1f))
                    NumberField("Y (%)", y, { y = it }, Modifier.weight(1f))
                    NumberField("大小 (dp)", size, { size = it }, Modifier.weight(1.2f))
                }
                Text("X、Y 为 0–100，大小为 36–180 dp。", style = MaterialTheme.typography.bodySmall)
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
