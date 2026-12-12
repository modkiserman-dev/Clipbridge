package io.github.modkiserman.clipbridge.ui

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.PowerManager
import android.provider.Settings
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.Image
import androidx.compose.material.icons.outlined.TextFields
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import io.github.modkiserman.clipbridge.App
import io.github.modkiserman.clipbridge.BuildConfig
import io.github.modkiserman.clipbridge.Files
import io.github.modkiserman.clipbridge.ScreenshotWatcher
import io.github.modkiserman.clipbridge.SyncService
import io.github.modkiserman.clipbridge.Updater
import io.github.modkiserman.clipbridge.core.Group
import io.github.modkiserman.clipbridge.core.History
import kotlin.math.roundToInt
import kotlinx.coroutines.launch

@Composable
private fun ToggleRow(title: String, description: String, checked: Boolean, onChange: (Boolean) -> Unit) {
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
        InfoTitle(title, description, Modifier.weight(1f))
        Spacer(Modifier.width(12.dp))
        Switch(checked = checked, onCheckedChange = onChange)
    }
}

/** Same layout as the PC: icon and label, a slider from 0 to 50, and a small number box on the right. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun LimitRow(icon: androidx.compose.ui.graphics.vector.ImageVector, label: String, initial: Int, onChange: (Int) -> Unit) {
    var value by remember { mutableIntStateOf(initial) }
    var text by remember { mutableStateOf(initial.toString()) }
    val primary = MaterialTheme.colorScheme.primary
    val inactive = MaterialTheme.colorScheme.surfaceVariant
    Row(verticalAlignment = Alignment.CenterVertically) {
        Icon(icon, contentDescription = null, tint = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.size(20.dp))
        Spacer(Modifier.width(8.dp))
        Text(label, modifier = Modifier.width(52.dp))
        Slider(
            value = value.toFloat(), valueRange = 0f..History.MAX_PER_KIND.toFloat(),
            onValueChange = { value = it.roundToInt(); text = value.toString() },
            onValueChangeFinished = { onChange(value) },
            thumb = { Box(Modifier.size(20.dp).background(primary, CircleShape)) },
            track = {
                Canvas(Modifier.fillMaxWidth().height(4.dp)) {
                    val y = size.height / 2
                    val split = size.width * value / History.MAX_PER_KIND
                    drawLine(inactive, Offset(0f, y), Offset(size.width, y), strokeWidth = size.height, cap = StrokeCap.Round)
                    drawLine(primary, Offset(0f, y), Offset(split, y), strokeWidth = size.height, cap = StrokeCap.Round)
                }
            },
            modifier = Modifier.weight(1f),
        )
        Spacer(Modifier.width(10.dp))
        BasicTextField(
            value = text,
            onValueChange = { t ->
                val digits = t.filter { it.isDigit() }.take(2)
                val n = digits.toIntOrNull()
                text = if (n != null && n > History.MAX_PER_KIND) History.MAX_PER_KIND.toString() else digits
                text.toIntOrNull()?.let { v -> value = v; onChange(v) }
            },
            singleLine = true,
            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
            textStyle = MaterialTheme.typography.bodyLarge.copy(textAlign = TextAlign.Center, color = MaterialTheme.colorScheme.onSurface, fontWeight = FontWeight.SemiBold),
            cursorBrush = SolidColor(primary),
            modifier = Modifier.width(52.dp).height(36.dp)
                .background(MaterialTheme.colorScheme.surfaceContainerHighest, RoundedCornerShape(8.dp))
                .border(1.dp, MaterialTheme.colorScheme.outlineVariant, RoundedCornerShape(8.dp))
                .wrapContentHeight(Alignment.CenterVertically),
        )
        Spacer(Modifier.width(6.dp))
        Text("개", color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SettingsScreen(app: App, toast: (String) -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val uri = LocalUriHandler.current
    val s = app.settings
    var background by remember { mutableStateOf(s.backgroundReceive) }
    var screenshots by remember { mutableStateOf(s.autoScreenshots && ScreenshotWatcher.allowed(context)) }
    var notifications by remember { mutableStateOf(s.notifications) }
    var history by remember { mutableStateOf(s.saveHistory) }
    var updates by remember { mutableStateOf(s.checkUpdates) }
    var server by remember { mutableStateOf(app.state.currentGroup.server) }
    var token by remember { mutableStateOf(app.state.currentToken ?: "") }
    var sensitive by remember { mutableStateOf(s.skipSensitive) }
    var checking by remember { mutableStateOf(false) }
    var folder by remember { mutableStateOf(Files.folderLabel(context)) }
    val pickFolder = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocumentTree()) { tree ->
        if (tree == null) return@rememberLauncherForActivityResult
        try {
            // Kept after restarts; the previous folder's access is given back.
            context.contentResolver.takePersistableUriPermission(tree, Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION)
            s.saveTree?.let { old -> if (old != tree.toString()) try { context.contentResolver.releasePersistableUriPermission(Uri.parse(old), Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION) } catch (_: Exception) { } }
            s.saveTree = tree.toString()
            folder = Files.folderLabel(context)
            app.receivedFiles.value++
        } catch (e: Exception) { toast("이 폴더는 쓸 수 없습니다: ${e.message}") }
    }
    val theme by app.themeMode.collectAsState()
    val permission = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { }
    val mediaPermission = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        screenshots = granted
        s.autoScreenshots = granted
        if (granted) SyncService.start(context) else toast("사진 접근을 허용해야 새 스크린샷을 찾을 수 있습니다.")
    }

    fun refreshService() {
        if (s.backgroundReceive || s.autoScreenshots) SyncService.start(context) else SyncService.stop(context)
    }

    ScreenColumn {
        DevicesSection(app, toast)

        SectionCard("주고받기") {
            ToggleRow("백그라운드에서도 받기", "앱을 닫아도 다른 기기에서 보낸 항목을 받아 바로 클립보드에 넣습니다. 알림창에 작은 상시 알림이 표시되고, 거기의 ‘클립보드 보내기’ 버튼으로 복사한 내용을 바로 보낼 수 있습니다.", background) { v ->
                background = v; s.backgroundReceive = v
                if (v && Build.VERSION.SDK_INT >= 33 && context.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED)
                    permission.launch(Manifest.permission.POST_NOTIFICATIONS)
                refreshService()
            }
            ToggleRow("새 스크린샷 자동 보내기", "스크린샷을 찍으면 저장되는 즉시 연결된 기기로 보냅니다. 사진 접근 권한이 필요합니다(‘모두 허용’을 골라 주세요).", screenshots) { v ->
                if (v && !ScreenshotWatcher.allowed(context)) { mediaPermission.launch(ScreenshotWatcher.permission); return@ToggleRow }
                screenshots = v; s.autoScreenshots = v
                refreshService()
            }
            if (background || screenshots) {
                val pm = context.getSystemService(PowerManager::class.java)
                if (!pm.isIgnoringBatteryOptimizations(context.packageName)) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        InfoTitle("배터리 제한 풀기", "삼성 기기는 배터리 최적화 때문에 연결이 끊길 수 있습니다. 앱 정보 → 배터리에서 ‘제한 없음’으로 바꾸면 안정적으로 동작합니다.", Modifier.weight(1f))
                        OutlinedButton(onClick = {
                            try { context.startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:" + context.packageName))) } catch (_: Exception) { }
                        }) { Text("앱 정보") }
                    }
                }
            }
            ToggleRow("받았을 때 알림", "앱을 보고 있지 않을 때 받은 항목을 알려 줍니다.", notifications) { notifications = it; s.notifications = it }
            ToggleRow("민감한 내용은 보내지 않기", "비밀번호 관리자처럼 ‘민감한 내용’이라고 표시해서 복사하는 앱의 내용은 다른 기기로 보내지도, 기록에 남기지도 않습니다.", sensitive) { sensitive = it; s.skipSensitive = it }
        }

        SectionCard("화면 모드") {
            val modes = listOf("light" to "밝게", "system" to "시스템 설정", "dark" to "어둡게")
            SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
                modes.forEachIndexed { i, (key, label) ->
                    SegmentedButton(
                        selected = theme == key,
                        onClick = { s.themeMode = key; app.themeMode.value = key },
                        shape = SegmentedButtonDefaults.itemShape(i, modes.size),
                    ) { Text(label) }
                }
            }
        }

        SectionCard("클립보드 기록") {
            ToggleRow("클립보드 기록 저장", "주고받은 텍스트와 이미지를 이 기기에 보관합니다. 고정한 항목은 개수와 상관없이 남습니다.", history) { history = it; s.saveHistory = it }
            LimitRow(Icons.Outlined.TextFields, "텍스트", s.historyTexts) { s.historyTexts = it; app.history.enforce() }
            LimitRow(Icons.Outlined.Image, "이미지", s.historyImages) { s.historyImages = it; app.history.enforce() }
        }

        SectionCard("받은 파일", info = "다른 기기에서 받은 파일을 저장할 폴더입니다. 다른 폴더를 고르면 그 폴더의 파일이 모두 파일 공유 화면의 목록에 나옵니다.") {
            Text("저장 위치: $folder")
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedButton(onClick = {
                    try { pickFolder.launch(Files.folderTree(context)) } catch (_: android.content.ActivityNotFoundException) { toast("폴더 선택 화면을 열지 못했습니다.") }
                }) { Text("변경") }
                if (s.saveTree != null) TextButton(onClick = {
                    s.saveTree?.let { old -> try { context.contentResolver.releasePersistableUriPermission(Uri.parse(old), Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION) } catch (_: Exception) { } }
                    s.saveTree = null
                    folder = Files.folderLabel(context)
                    app.receivedFiles.value++
                }) { Text("기본값") }
            }
        }

        SectionCard("시크릿 모드") {
            val secretClipboard by app.hidePreview.collectAsState()
            val secretFiles by app.hideFiles.collectAsState()
            ToggleRow("클립보드 시크릿 모드", "홈 화면에서 ‘최근 항목’ 칸을 없앱니다. 복사와 기록은 그대로 됩니다.", secretClipboard) { s.hidePreview = it; app.hidePreview.value = it }
            ToggleRow("파일 시크릿 모드", "파일 공유 화면에서 받은 파일 칸을 없애고, 상태 줄과 알림에도 파일 이름을 표시하지 않습니다. 파일은 그대로 저장되고, ‘받은 파일 폴더 열기’ 버튼은 그대로 남습니다.", secretFiles) { s.hideFiles = it; app.hideFiles.value = it }
        }

        SectionCard("업데이트") {
            Text("현재 버전 ${BuildConfig.VERSION_NAME}")
            val available by app.update.collectAsState()
            available?.let { r ->
                Row(verticalAlignment = androidx.compose.ui.Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text("새 버전 ${r.version}이(가) 있습니다", color = MaterialTheme.colorScheme.primary, fontWeight = FontWeight.Bold, modifier = Modifier.weight(1f))
                    Button(onClick = { app.updatePrompt.value = true }) { Text("업데이트") }
                }
            }
            ToggleRow("앱을 열 때 업데이트 확인", "새 버전이 나오면 화면 위쪽에 알려 줍니다. ‘나중에’를 누르면 그 버전은 다시 띄우지 않고, 위쪽의 업데이트 표시로만 알려 줍니다.", updates) { updates = it; s.checkUpdates = it }
            OutlinedButton(enabled = !checking, onClick = {
                checking = true
                scope.launch {
                    try {
                        val r = Updater.check(BuildConfig.VERSION_NAME)
                        if (r == null) toast("최신 버전을 사용 중입니다.") else { app.update.value = r; app.updatePrompt.value = true }
                    } catch (e: Exception) { toast("확인하지 못했습니다: ${e.message}") } finally { checking = false }
                }
            }) { Text("지금 확인") }
        }
        SectionCard("고급", info = "중계 서버(ntfy) 주소와, 서버가 요구할 때 쓰는 접근 토큰입니다. 내용은 기기에서 암호화되므로 서버는 내용을 볼 수 없습니다. 주소를 바꾸면 이 기기는 그룹에서 빠지고, 다른 기기들도 같은 주소로 다시 연결해야 합니다. 토큰만 바꿀 때는 그룹이 그대로입니다.") {
            OutlinedTextField(server, { server = it }, singleLine = true, label = { Text("서버 주소") }, modifier = Modifier.fillMaxWidth())
            OutlinedTextField(token, { token = it }, singleLine = true, label = { Text("접근 토큰 (없으면 비워 두기)") },
                visualTransformation = androidx.compose.ui.text.input.PasswordVisualTransformation(), modifier = Modifier.fillMaxWidth())
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedButton(onClick = {
                    scope.launch {
                        try {
                            val value = Group.checkServer(server)
                            val newToken = io.github.modkiserman.clipbridge.core.NtfyRelay.checkToken(token)
                            when {
                                value != app.state.currentGroup.server -> { app.sync.changeServer(value, newToken); toast("서버를 바꿨습니다.") }
                                newToken != app.state.currentToken -> { app.state.setToken(newToken); app.sync.reconnect(); toast("접근 토큰을 바꿨습니다.") }
                            }
                        } catch (e: Exception) { toast(e.message ?: "주소가 올바르지 않습니다.") }
                    }
                }) { Text("적용") }
                TextButton(onClick = { server = Group.DEFAULT_SERVER; token = "" }) { Text("기본값") }
            }
            Row(verticalAlignment = Alignment.CenterVertically) {
            InfoTitle("진단 기록", "전송이 느리거나 안 될 때 공유해 주세요. 보내고 받은 시간과 크기, 오류만 들어 있고 내용은 들어 있지 않습니다.", Modifier.weight(1f))
            OutlinedButton(onClick = {
                val send = Intent(Intent.ACTION_SEND).apply { type = "text/plain"; putExtra(Intent.EXTRA_TEXT, app.readLog().ifEmpty { "(기록 없음)" }) }
                context.startActivity(Intent.createChooser(send, "진단 기록 공유"))
            }) { Text("공유") }
            }
        }
        SectionCard("정보", info = "ClipBridge는 PC, 폰, 태블릿 사이에서 클립보드를 주고받는 오픈소스 앱입니다. 전송 내용은 그룹 키로 종단간 암호화됩니다.") {
            TextButton(onClick = { uri.openUri("https://github.com/" + Updater.REPOSITORY) }) { Text("github.com/" + Updater.REPOSITORY) }
        }
    }
}
