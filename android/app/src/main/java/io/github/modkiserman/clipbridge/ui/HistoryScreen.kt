package io.github.modkiserman.clipbridge.ui

import android.content.Intent
import android.graphics.Bitmap
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.Image
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.PushPin
import androidx.compose.material.icons.outlined.Delete
import androidx.compose.material.icons.outlined.PushPin
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.core.content.FileProvider
import io.github.modkiserman.clipbridge.App
import io.github.modkiserman.clipbridge.ClipboardBridge
import io.github.modkiserman.clipbridge.core.HistoryItem
import io.github.modkiserman.clipbridge.core.HistoryKind
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

@Composable
fun HistoryScreen(app: App, toast: (String) -> Unit) {
    var kind by rememberSaveable { mutableStateOf(HistoryKind.Image) }
    val revision by app.revision.collectAsState()
    val items = remember(revision, kind) { app.history.items(kind) }
    var confirmClear by remember { mutableStateOf(false) }

    Column(Modifier.fillMaxSize()) {
        TabRow(selectedTabIndex = kind.ordinal) {
            Tab(selected = kind == HistoryKind.Text, onClick = { kind = HistoryKind.Text }, text = { Text("텍스트") })
            Tab(selected = kind == HistoryKind.Image, onClick = { kind = HistoryKind.Image }, text = { Text("이미지") })
        }
        LazyVerticalGrid(
            columns = if (kind == HistoryKind.Image) GridCells.Adaptive(150.dp) else GridCells.Fixed(1),
            contentPadding = PaddingValues(12.dp),
            horizontalArrangement = Arrangement.spacedBy(10.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp),
            modifier = Modifier.fillMaxSize(),
        ) {
            item(span = { GridItemSpan(maxLineSpan) }) {
                Row(verticalAlignment = androidx.compose.ui.Alignment.CenterVertically) {
                    Muted(if (items.isEmpty()) "보관된 항목이 없습니다." else "누르면 복사 · 휴지통으로 삭제 · 핀으로 고정 · 길게 누르면 공유 · 최근 ${if (kind == HistoryKind.Image) app.settings.historyImages else app.settings.historyTexts}개 보관")
                    Spacer(Modifier.weight(1f))
                    if (items.isNotEmpty()) TextButton(onClick = { confirmClear = true }) { Text("모두 지우기") }
                }
            }
            items(items, key = { it.id }) { item -> HistoryTile(app, item, toast) }
        }
    }
    if (confirmClear) AlertDialog(
        onDismissRequest = { confirmClear = false },
        title = { Text("기록 지우기") },
        text = { Text("고정하지 않은 ${if (kind == HistoryKind.Image) "이미지" else "텍스트"} 기록을 모두 지웁니다.") },
        confirmButton = { TextButton(onClick = { app.history.clear(kind); confirmClear = false }) { Text("지우기", color = Danger) } },
        dismissButton = { TextButton(onClick = { confirmClear = false }) { Text("취소") } },
    )
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun HistoryTile(app: App, item: HistoryItem, toast: (String) -> Unit) {
    val scope = rememberCoroutineScope()
    val context = LocalContext.current
    var menu by remember { mutableStateOf(false) }
    Box {
        OutlinedCard(Modifier.fillMaxWidth().combinedClickable(
            onClick = { scope.launch { app.clipboard.copy(item); toast("복사했습니다.") } },
            onLongClick = { menu = true },
        )) {
            if (item.kind == HistoryKind.Image) {
                var bitmap by remember(item.id) { mutableStateOf<Bitmap?>(null) }
                LaunchedEffect(item.id) { bitmap = withContext(Dispatchers.IO) { ClipboardBridge.thumbnail(app.history.file(item), 360) } }
                Box(Modifier.fillMaxWidth().aspectRatio(1f)) {
                    bitmap?.let { Image(it.asImageBitmap(), contentDescription = "이미지", contentScale = ContentScale.Crop, modifier = Modifier.fillMaxSize()) }
                }
            } else Text(item.text ?: "", maxLines = 3, overflow = TextOverflow.Ellipsis, modifier = Modifier.padding(start = 14.dp, end = 14.dp, top = 12.dp))
            Row(Modifier.padding(start = 12.dp, end = 2.dp), verticalAlignment = androidx.compose.ui.Alignment.CenterVertically) {
                Text("${item.origin} · ${ago(item.time)}", style = MaterialTheme.typography.labelSmall, maxLines = 1, overflow = TextOverflow.Ellipsis, modifier = Modifier.weight(1f))
                IconButton(onClick = { app.history.remove(item.id) }, modifier = Modifier.size(40.dp)) {
                    Icon(Icons.Outlined.Delete, contentDescription = "삭제", tint = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.size(20.dp))
                }
                IconButton(onClick = { app.history.togglePin(item.id) }, modifier = Modifier.size(40.dp)) {
                    Icon(
                        if (item.pinned) Icons.Filled.PushPin else Icons.Outlined.PushPin,
                        contentDescription = if (item.pinned) "고정 해제" else "고정",
                        tint = if (item.pinned) MaterialTheme.colorScheme.primary else MaterialTheme.colorScheme.onSurfaceVariant,
                        modifier = Modifier.size(20.dp),
                    )
                }
            }
        }
        DropdownMenu(expanded = menu, onDismissRequest = { menu = false }) {
            DropdownMenuItem(text = { Text("복사") }, onClick = { menu = false; scope.launch { app.clipboard.copy(item); toast("복사했습니다.") } })
            DropdownMenuItem(text = { Text("다른 기기로 보내기") }, onClick = {
                menu = false
                scope.launch {
                    try {
                        val data = withContext(Dispatchers.IO) { if (item.kind == HistoryKind.Image) app.history.file(item).readBytes() else (item.text ?: "").toByteArray() }
                        if (app.state.memberList.isEmpty()) toast("연결된 기기가 없습니다.")
                        else { app.sync.send(if (item.kind == HistoryKind.Image) app.history.mime(item) else "text/plain", data); toast("보냈습니다.") }
                    } catch (e: Exception) { toast("보내지 못했습니다: ${e.message}") }
                }
            })
            DropdownMenuItem(text = { Text("공유…") }, onClick = {
                menu = false
                val send = Intent(Intent.ACTION_SEND).apply {
                    if (item.kind == HistoryKind.Image) {
                        type = app.history.mime(item)
                        putExtra(Intent.EXTRA_STREAM, FileProvider.getUriForFile(context, context.packageName + ".files", app.history.file(item)))
                        addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
                    } else { type = "text/plain"; putExtra(Intent.EXTRA_TEXT, item.text) }
                }
                context.startActivity(Intent.createChooser(send, null))
            })
            DropdownMenuItem(text = { Text(if (item.pinned) "고정 해제" else "고정") }, onClick = { menu = false; app.history.togglePin(item.id) })
            DropdownMenuItem(text = { Text("삭제", color = Danger) }, onClick = { menu = false; app.history.remove(item.id) })
        }
    }
}
