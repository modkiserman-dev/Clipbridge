package io.github.modkiserman.clipbridge.ui

import android.graphics.Bitmap
import androidx.compose.foundation.Image
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import io.github.modkiserman.clipbridge.App
import io.github.modkiserman.clipbridge.ClipboardBridge
import io.github.modkiserman.clipbridge.Page
import io.github.modkiserman.clipbridge.core.HistoryKind
import io.github.modkiserman.clipbridge.core.SyncStatus
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

@Composable
fun HomeScreen(app: App, toast: (String) -> Unit, navigate: (Page) -> Unit) {
    val scope = rememberCoroutineScope()
    val revision by app.revision.collectAsState()
    val status by app.sync.status.collectAsState()
    val latest by app.latest.collectAsState()
    val update by app.update.collectAsState()
    val members = remember(revision) { app.state.memberList }
    val uri = LocalUriHandler.current
    val sendStatus by app.sendStatus.collectAsState()
    var showAdd by remember { mutableStateOf(false) }
    var showJoin by remember { mutableStateOf(false) }

    ScreenColumn {
        update?.let { r ->
            Card(colors = CardDefaults.cardColors(containerColor = MaterialTheme.colorScheme.primaryContainer), modifier = Modifier.fillMaxWidth()) {
                Column(Modifier.padding(20.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text("새 버전 ${r.version}이(가) 있습니다", fontWeight = FontWeight.Bold)
                    Text("내려받은 APK를 열어 설치하면 지금 앱 위에 업데이트됩니다.", style = MaterialTheme.typography.bodyMedium)
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        Button(onClick = { uri.openUri(r.apkUrl ?: r.page) }) { Text("다운로드") }
                        TextButton(onClick = { app.settings.skippedVersion = r.tag; app.update.value = null }) { Text("건너뛰기") }
                    }
                }
            }
        }

        SectionCard {
            Row(verticalAlignment = androidx.compose.ui.Alignment.CenterVertically) {
                Text("●", color = when (status.status) { SyncStatus.Online -> Online; SyncStatus.Connecting -> Warning; else -> Danger }, style = MaterialTheme.typography.titleLarge)
                Spacer(Modifier.width(8.dp))
                Text(when (status.status) { SyncStatus.Online -> "연결됨"; SyncStatus.Connecting -> "연결 중…"; else -> "오프라인" }, style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.Bold)
            }
            if (status.status == SyncStatus.Offline) Muted(status.text)
            Muted("연결된 기기 ${members.size}대")
            if (members.isNotEmpty()) DeviceTiles(app)
            Text(sendStatus, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }

        if (members.isEmpty()) SectionCard("기기를 연결해 보세요") {
            Muted("다른 기기(PC, 태블릿, 폰)의 ClipBridge에서 ‘기기 추가’를 누르면 4자리 코드가 나옵니다. 그 코드를 이 기기에 입력하거나, 이 기기에서 코드를 만들어 상대에게 입력하세요.")
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Button(onClick = { showJoin = true }) { Text("코드 입력") }
                OutlinedButton(onClick = { showAdd = true }) { Text("기기 추가") }
            }
        }

        SectionCard("최근 항목") {
            val item = latest
            if (item == null) Muted("아직 주고받은 항목이 없습니다.")
            else {
                Muted("${item.origin} · ${ago(item.time)}")
                if (item.kind == HistoryKind.Image) {
                    var bitmap by remember(item.id) { mutableStateOf<Bitmap?>(null) }
                    LaunchedEffect(item.id) { bitmap = withContext(Dispatchers.IO) { ClipboardBridge.thumbnail(app.history.file(item), 1080) } }
                    bitmap?.let { Image(it.asImageBitmap(), contentDescription = "받은 이미지", contentScale = ContentScale.Fit, modifier = Modifier.fillMaxWidth().heightIn(max = 320.dp)) }
                } else Text(item.text ?: "", maxLines = 8, overflow = TextOverflow.Ellipsis)
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    OutlinedButton(onClick = { scope.launch { app.clipboard.copy(item); toast("복사했습니다.") } }) { Text("다시 복사") }
                    TextButton(onClick = { navigate(Page.History) }) { Text("기록 전체 보기") }
                }
            }
        }
        SectionCard("주고받는 방법") {
            Muted("다른 기기에서 복사하면 이 기기 클립보드에 바로 들어옵니다. 이 기기에서 보낼 때는 다음 중 편한 방법을 쓰세요.")
            Muted("• 스크린샷: 설정에서 ‘새 스크린샷 자동 보내기’를 켜면 찍는 즉시 보냅니다.")
            Muted("• 복사한 텍스트·이미지: ClipBridge를 열면 바로 보냅니다. 알림창의 ‘클립보드 보내기’ 버튼이나, 글자를 선택했을 때 나오는 메뉴의 ‘ClipBridge로 보내기’도 됩니다.")
            Muted("• 사진·파일 앱: 공유 → ClipBridge로 보내기")
        }
    }
    if (showAdd) AddDeviceDialog(app) { showAdd = false }
    if (showJoin) JoinDialog(app, toast) { showJoin = false }
}
