package dev.gamesimulation.fc

import androidx.compose.animation.animateColorAsState
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import androidx.compose.ui.window.DialogWindowProvider
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.text.style.TextAlign

@Composable
internal fun ComboDialog(
    layout: ControlLayout, selected: TouchKey, close: () -> Unit, apply: (TouchKey, Int?) -> Unit,
) {
    var slot by remember {
        mutableStateOf(selected.takeIf { it in ComboSlots }
            ?: ComboSlots.firstOrNull { it !in layout.combos } ?: ComboSlots.first())
    }
    val existing = layout.combos[slot]
    var mask by remember(slot) { mutableIntStateOf(existing ?: 0) }
    val colors = MaterialTheme.colorScheme
    val side = if (selected in ComboSlots && layout[selected].x > 50f) Alignment.CenterStart else Alignment.CenterEnd

    Dialog(onDismissRequest = close, properties = DialogProperties(usePlatformDefaultWidth = false)) {
        val window = (LocalView.current.parent as? DialogWindowProvider)?.window
        SideEffect { window?.setDimAmount(.18f) }
        Box(Modifier.fillMaxSize()) {
            Box(Modifier.matchParentSize().clickable(interactionSource = null, indication = null, onClick = close))
            Surface(
                Modifier.align(side).padding(horizontal = 20.dp, vertical = 8.dp).widthIn(max = 376.dp),
                shape = RoundedCornerShape(28.dp), color = colors.background.copy(alpha = .96f),
                shadowElevation = 12.dp,
            ) {
                Column(Modifier.padding(horizontal = 16.dp, vertical = 4.dp)) {
                    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically) {
                        TextButton(onClick = close) { Text("取消") }
                        Text("组合键", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.Bold)
                        TextButton(enabled = validCombo(mask), onClick = { apply(slot, mask) }) {
                            Text(if (existing == null) "添加" else "完成", fontWeight = FontWeight.Bold)
                        }
                    }
                    Column(Modifier.weight(1f, fill = false).verticalScroll(rememberScrollState())) {
                        Row(Modifier.background(colors.surfaceVariant, CircleShape).padding(3.dp)) {
                            ComboSlots.forEach { key ->
                                val active = key == slot
                                val fill by animateColorAsState(if (active) Color.White else Color.Transparent)
                                Text(if (key in layout.combos) key.label else "＋${key.label}",
                                    Modifier.weight(1f).clip(CircleShape).background(fill)
                                        .selectable(active, role = Role.Tab) { slot = key }.padding(vertical = 8.dp),
                                    style = MaterialTheme.typography.labelLarge,
                                    color = if (active) colors.primary else colors.onSurfaceVariant,
                                    textAlign = TextAlign.Center)
                            }
                        }
                        Text("同时按下", Modifier.padding(vertical = 8.dp),
                            color = colors.onSurfaceVariant, style = MaterialTheme.typography.labelMedium)
                        Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                            ComboOptions.chunked(4).forEach { row ->
                                Row(horizontalArrangement = Arrangement.spacedBy(7.dp)) {
                                    row.forEach { (label, bit) ->
                                        val checked = mask and bit != 0
                                        val fill by animateColorAsState(if (checked) colors.primary else Color.White)
                                        Box(Modifier.weight(1f).clip(RoundedCornerShape(14.dp)).background(fill)
                                            .toggleable(checked, role = Role.Checkbox) { mask = mask xor bit }
                                            .heightIn(min = 44.dp), contentAlignment = Alignment.Center) {
                                            Text(label, color = if (checked) Color.White else colors.onSurface,
                                                style = MaterialTheme.typography.titleSmall)
                                        }
                                    }
                                }
                            }
                        }
                        Row(Modifier.heightIn(min = 46.dp), verticalAlignment = Alignment.CenterVertically) {
                            Text(if (validCombo(mask)) "已选 ${mask.countOneBits()} 项" else "至少选择两项",
                                Modifier.weight(1f), color = colors.onSurfaceVariant, style = MaterialTheme.typography.bodySmall)
                            if (existing != null) {
                                TextButton(onClick = { apply(slot, null) }) {
                                    Text("删除组合键", color = colors.error)
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}
