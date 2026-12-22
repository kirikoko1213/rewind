package dev.gamesimulation.fc

import android.view.SurfaceHolder
import android.view.SurfaceView
import androidx.compose.animation.animateColorAsState
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import kotlin.math.abs

private val KeyFill = Color.Black.copy(alpha = .48f)
private val KeyOutline = Color.White.copy(alpha = .46f)
private val KeyLabel = Color(0xfff4eee2)

@Composable
internal fun LandscapePlayer(game: Game, emulator: Emulator, saves: () -> Unit, leave: () -> Unit) {
    val insets = WindowInsets.displayCutout.union(WindowInsets.mandatorySystemGestures)
    val density = LocalDensity.current
    val layoutDirection = LocalLayoutDirection.current
    val sideInset = with(density) {
        maxOf(insets.getLeft(this, layoutDirection), insets.getRight(this, layoutDirection)).toDp()
    }
    Box(Modifier.fillMaxSize().background(Color.Black)) {
        GameSurface(emulator)
        BoxWithConstraints(
            Modifier.fillMaxSize()
                .windowInsetsPadding(insets.only(WindowInsetsSides.Vertical))
                .padding(horizontal = sideInset + 10.dp, vertical = 6.dp)
        ) {
            // The controls meet the lower sides of the aspect-fitted frame on wide phones.
            val controlWidth = (maxHeight * emulator.videoAspectRatio.toFloat() + 82.dp)
                .coerceIn(minOf(320.dp, maxWidth), maxWidth)
            val padSize = minOf((maxHeight * .34f).coerceIn(90.dp, 124.dp), controlWidth * .31f)
            val actionSize = minOf(padSize * .54f, controlWidth * .145f)
            val menuKeyWidth = minOf(66.dp, controlWidth * .16f)
            val directionColor = MaterialTheme.colorScheme.primary
            val headerColors = ButtonDefaults.textButtonColors(containerColor = KeyFill, contentColor = KeyLabel)

            Row(
                Modifier.align(Alignment.TopCenter).width(controlWidth),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                TextButton(onClick = leave, colors = headerColors) { Text("返回") }
                Text(
                    game.title,
                    Modifier.weight(1f).wrapContentWidth()
                        .background(KeyFill, RoundedCornerShape(8.dp)).padding(horizontal = 8.dp, vertical = 4.dp),
                    color = KeyLabel, fontWeight = FontWeight.SemiBold, maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                TextButton(onClick = saves, colors = headerColors) { Text("存档") }
            }

            Row(
                Modifier.align(Alignment.BottomCenter).width(controlWidth),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.Bottom,
            ) {
                DirectionPad(emulator, padSize, directionColor)
                Row(horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                    GameButton("SELECT", Buttons.SELECT, emulator, Modifier.size(menuKeyWidth, 46.dp), compact = true)
                    GameButton("START", Buttons.START, emulator, Modifier.size(menuKeyWidth, 46.dp), compact = true)
                }
                ActionPad(emulator, actionSize)
            }
        }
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
private fun DirectionPad(emulator: Emulator, size: Dp, pressedColor: Color) {
    var current by remember { mutableIntStateOf(0) }
    val directionMask = Buttons.UP or Buttons.DOWN or Buttons.LEFT or Buttons.RIGHT
    val shape = RoundedCornerShape(13.dp)
    Box(
        Modifier.size(size).semantics { contentDescription = "方向键" }.pointerInput(emulator) {
            try {
                awaitEachGesture {
                    do {
                        val event = awaitPointerEvent()
                        val pointer = event.changes.firstOrNull { it.pressed }
                        var bits = 0
                        if (pointer != null) {
                            val x = pointer.position.x / this.size.width - 0.5f
                            val y = pointer.position.y / this.size.height - 0.5f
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
        },
        contentAlignment = Alignment.Center,
    ) {
        Box(Modifier.size(size * .96f, size * .36f).background(KeyFill, shape).border(1.dp, KeyOutline, shape))
        Box(Modifier.size(size * .36f, size * .96f).background(KeyFill, shape).border(1.dp, KeyOutline, shape))
        Box(Modifier.size(size * .32f).background(KeyFill, RoundedCornerShape(5.dp)))
        Text("▲", Modifier.align(Alignment.TopCenter).padding(top = size * .08f),
            color = if (current and Buttons.UP != 0) pressedColor else KeyLabel)
        Text("▼", Modifier.align(Alignment.BottomCenter).padding(bottom = size * .08f),
            color = if (current and Buttons.DOWN != 0) pressedColor else KeyLabel)
        Text("◀", Modifier.align(Alignment.CenterStart).padding(start = size * .1f),
            color = if (current and Buttons.LEFT != 0) pressedColor else KeyLabel)
        Text("▶", Modifier.align(Alignment.CenterEnd).padding(end = size * .1f),
            color = if (current and Buttons.RIGHT != 0) pressedColor else KeyLabel)
    }
}

@Composable
private fun ActionPad(emulator: Emulator, keySize: Dp) {
    Column(verticalArrangement = Arrangement.spacedBy(5.dp)) {
        Row(horizontalArrangement = Arrangement.spacedBy(5.dp)) {
            GameButton("B 连发", Buttons.TURBO_B, emulator, Modifier.size(keySize, 46.dp), compact = true)
            GameButton("A 连发", Buttons.TURBO_A, emulator, Modifier.size(keySize, 46.dp), compact = true)
        }
        Row(horizontalArrangement = Arrangement.spacedBy(5.dp)) {
            GameButton("B", Buttons.B, emulator, Modifier.size(keySize))
            GameButton("A", Buttons.A, emulator, Modifier.size(keySize))
        }
    }
}

@Composable
private fun GameButton(
    label: String, mask: Int, emulator: Emulator, modifier: Modifier, compact: Boolean = false,
) {
    var pressed by remember { mutableStateOf(false) }
    val accent = MaterialTheme.colorScheme.primary
    val fill by animateColorAsState(if (pressed) accent else KeyFill, label = "按键底色")
    Box(
        modifier.background(fill, CircleShape)
            .border(1.dp, if (pressed) accent else KeyOutline, CircleShape)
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
        Text(label, color = if (pressed) Color.Black else KeyLabel, fontWeight = FontWeight.SemiBold,
            maxLines = 1, softWrap = false,
            style = if (compact) MaterialTheme.typography.labelSmall else MaterialTheme.typography.titleLarge)
    }
}
