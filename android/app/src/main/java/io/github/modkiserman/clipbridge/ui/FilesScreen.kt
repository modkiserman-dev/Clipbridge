package io.github.modkiserman.clipbridge.ui

import android.content.ActivityNotFoundException
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.Image
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Row
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.AudioFile
import androidx.compose.material.icons.filled.Description
import androidx.compose.material.icons.filled.Image
import androidx.compose.material.icons.filled.InsertDriveFile
import androidx.compose.material.icons.filled.VideoFile
import androidx.compose.material3.Button
import androidx.compose.material3.Icon
import androidx.compose.material3.ListItem
import androidx.compose.material3.ListItemDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import io.github.modkiserman.clipbridge.App
import io.github.modkiserman.clipbridge.Files
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** Sending files (several at once, or photos and videos from the gallery) and the list of received files. */
@Composable
fun FilesScreen(app: App, toast: (String) -> Unit) {
    val scope = rememberCoroutineScope()
    val context = LocalContext.current
    val sendStatus by app.sendStatus.collectAsState()
    val reload by app.receivedFiles.collectAsState()
    val hideFiles by app.hideFiles.collectAsState()
    val sendingLarge by app.sendingLarge.collectAsState()
    val receivingLarge by app.sync.receivingLarge.collectAsState()
    var received by remember { mutableStateOf<List<Files.Received>?>(null) }
    // Reloaded when coming back from the file manager too, where files may have been deleted or renamed.
    var resumed by remember { mutableIntStateOf(0) }
    LifecycleEventEffect(Lifecycle.Event.ON_RESUME) { resumed++ }
    LaunchedEffect(reload, resumed) { received = withContext(Dispatchers.IO) { try { Files.listReceived(context) } catch (_: Exception) { emptyList() } } }

    val pickFiles = rememberLauncherForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { uris ->
        if (uris.isNotEmpty()) scope.launch { toast(app.shareFiles(uris)) }
    }
    val pickMedia = rememberLauncherForActivityResult(ActivityResultContracts.PickMultipleVisualMedia()) { uris ->
        if (uris.isNotEmpty()) scope.launch { toast(app.shareFiles(uris)) }
    }

    fun openFolder() {
        if (!Files.openFolder(context, !received.isNullOrEmpty())) toast("파일 관리자를 열지 못했습니다. 내 파일 앱에서 받은 파일 폴더를 열어 주세요.")
    }

    ScreenColumn {
        SectionCard("파일 보내기", info = "여러 개를 한 번에 골라 연결된 모든 기기로 보냅니다. 한 개당 최대 " + (if (io.github.modkiserman.clipbridge.core.Protocol.maxFileFor(app.state.currentGroup.server) > io.github.modkiserman.clipbridge.core.Protocol.MAX_DATA) "500 MB" else "14 MB(개인 중계 서버에서는 500 MB)") + "입니다. 사진을 여러 장 보낼 때도 여기를 쓰세요. 받는 기기에서는 클립보드가 아니라 받은 파일 폴더(기본: 다운로드/ClipBridge, 설정에서 변경)에 저장됩니다. 다른 앱에서 공유 → ‘ClipBridge로 보내기’를 골라도 됩니다.") {
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Button(onClick = { pickFiles.launch(arrayOf("*/*")) }) { Text("파일 선택") }
                OutlinedButton(onClick = {
                    try { pickMedia.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageAndVideo)) }
                    catch (_: ActivityNotFoundException) { toast("사진 선택 화면을 열지 못했습니다.") }
                }) { Text("사진·동영상 선택") }
            }
            // In files secret mode the received files card is left out, but the folder stays one tap away here.
            if (hideFiles) OutlinedButton(onClick = { openFolder() }) { Text("받은 파일 폴더 열기") }
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(sendStatus, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.weight(1f))
                if (sendingLarge || receivingLarge) TextButton(onClick = { app.cancelTransfer() }) { Text("전송 취소", color = MaterialTheme.colorScheme.error) }
            }
        }

        // Files secret mode: the whole received files card is left out, names included.
        if (!hideFiles) SectionCard("받은 파일", info = "다른 기기에서 받은 파일입니다. 설정에서 고른 폴더(기본: 다운로드/ClipBridge)에 저장되어 있습니다. 누르면 열립니다. 이름 바꾸기·삭제·옮기기는 ‘받은 파일 폴더 열기’로 파일 관리자에서 할 수 있습니다.") {
            val list = received
            OutlinedButton(onClick = { openFolder() }) { Text("받은 파일 폴더 열기") }
            when {
                list == null -> Muted("불러오는 중…")
                list.isEmpty() -> Muted("아직 받은 파일이 없습니다.")
                else -> list.forEach { f ->
                    ListItem(
                        leadingContent = { FilePreview(f) },
                        headlineContent = { Text(f.name, maxLines = 1, overflow = TextOverflow.Ellipsis) },
                        supportingContent = { Text("${size(f.size)} · ${ago(f.time)}") },
                        colors = ListItemDefaults.colors(containerColor = Color.Transparent),
                        modifier = Modifier.clickable {
                            try { context.startActivity(Files.openIntent(Files.Saved(f.name, f.uri, f.mime))) }
                            catch (_: ActivityNotFoundException) { toast("이 파일을 열 수 있는 앱이 없습니다.") }
                        },
                    )
                }
            }
        }
    }
}

/** A preview like the file manager's (photo, video frame, first PDF page); the type's icon until it is ready, or when there is none. */
@Composable
private fun FilePreview(f: Files.Received) {
    val context = LocalContext.current
    val px = with(LocalDensity.current) { 56.dp.roundToPx() }
    var bitmap by remember(f.uri, f.time) { mutableStateOf<android.graphics.Bitmap?>(null) }
    LaunchedEffect(f.uri, f.time) { bitmap = withContext(Dispatchers.IO) { Files.thumbnail(context, f, px) } }
    Box(Modifier.size(56.dp).clip(RoundedCornerShape(6.dp)), contentAlignment = Alignment.Center) {
        val b = bitmap
        if (b != null) Image(b.asImageBitmap(), contentDescription = null, modifier = Modifier.fillMaxSize(),
            contentScale = if (f.mime == "application/pdf") ContentScale.Fit else ContentScale.Crop)
        else Icon(iconFor(f.mime), contentDescription = null, tint = MaterialTheme.colorScheme.primary, modifier = Modifier.size(32.dp))
    }
}

private fun iconFor(mime: String) = when {
    mime.startsWith("image/") -> Icons.Filled.Image
    mime.startsWith("video/") -> Icons.Filled.VideoFile
    mime.startsWith("audio/") -> Icons.Filled.AudioFile
    mime == "application/pdf" || mime.startsWith("text/") -> Icons.Filled.Description
    else -> Icons.Filled.InsertDriveFile
}

private fun size(bytes: Long): String = when {
    bytes >= 1024L * 1024 * 1024 -> "%.1f GB".format(bytes / (1024.0 * 1024 * 1024))
    bytes >= 1024L * 1024 -> "%.1f MB".format(bytes / (1024.0 * 1024))
    bytes >= 1024 -> "${bytes / 1024} KB"
    else -> "$bytes B"
}
