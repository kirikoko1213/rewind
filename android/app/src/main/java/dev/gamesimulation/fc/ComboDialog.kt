package dev.gamesimulation.fc

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog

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

    Dialog(onDismissRequest = close) {
        Surface(shape = MaterialTheme.shapes.extraLarge) {
            Column(Modifier.padding(horizontal = 16.dp, vertical = 8.dp)) {
                Column(Modifier.weight(1f, fill = false).verticalScroll(rememberScrollState())) {
                    Text("组合键 · 至少选择两个按键", style = MaterialTheme.typography.titleSmall)
                    Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                        ComboSlots.forEach { key ->
                            FilterChip(
                                selected = key == slot, onClick = { slot = key },
                                label = { Text(if (key in layout.combos) key.label else "＋${key.label}") },
                            )
                        }
                    }
                    HorizontalDivider()
                    ComboOptions.chunked(4).forEach { row ->
                        Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                            row.forEach { (label, bit) ->
                                FilterChip(
                                    selected = mask and bit != 0, onClick = { mask = mask xor bit },
                                    modifier = Modifier.weight(1f), label = { Text(label) },
                                )
                            }
                        }
                    }
                }
                Row(verticalAlignment = Alignment.CenterVertically) {
                    if (existing != null) {
                        TextButton(onClick = { apply(slot, null) }) {
                            Text("删除 ${slot.label}", color = MaterialTheme.colorScheme.error)
                        }
                    }
                    Spacer(Modifier.weight(1f))
                    TextButton(onClick = close) { Text("取消") }
                    Button(enabled = validCombo(mask), onClick = { apply(slot, mask) }) {
                        Text(if (existing == null) "添加" else "确定")
                    }
                }
            }
        }
    }
}
