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
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.unit.dp
import io.github.modkiserman.clipbridge.App
import io.github.modkiserman.clipbridge.BuildConfig
import io.github.modkiserman.clipbridge.SyncService
import io.github.modkiserman.clipbridge.Updater
import io.github.modkiserman.clipbridge.core.Group
import kotlinx.coroutines.launch

@Composable
private fun ToggleRow(title: String, description: String, checked: Boolean, onChange: (Boolean) -> Unit) {
    Row(Modifier.fillMaxWidth().padding(vertical = 4.dp), verticalAlignment = Alignment.CenterVertically) {
        Column(Modifier.weight(1f)) {
            Text(title, style = MaterialTheme.typography.bodyLarge)
            Muted(description)
        }
        Spacer(Modifier.width(12.dp))
        Switch(checked = checked, onCheckedChange = onChange)
    }
}

@Composable
fun SettingsScreen(app: App, toast: (String) -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val uri = LocalUriHandler.current
    val s = app.settings
    var background by remember { mutableStateOf(s.backgroundReceive) }
    var notifications by remember { mutableStateOf(s.notifications) }
    var history by remember { mutableStateOf(s.saveHistory) }
    var updates by remember { mutableStateOf(s.checkUpdates) }
    var server by remember { mutableStateOf(app.state.currentGroup.server) }
    var checking by remember { mutableStateOf(false) }
    val permission = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { }

    ScreenColumn {
        SectionCard("받기") {
            ToggleRow("백그라운드에서도 받기", "앱을 닫아도 다른 기기에서 보낸 항목을 받아 바로 클립보드에 넣습니다. 알림창에 작은 상시 알림이 표시되고 배터리를 조금 더 씁니다.", background) { v ->
                background = v; s.backgroundReceive = v
                if (v) {
                    if (Build.VERSION.SDK_INT >= 33 && context.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED)
                        permission.launch(Manifest.permission.POST_NOTIFICATIONS)
                    SyncService.start(context)
                } else SyncService.stop(context)
            }
            if (background) {
                val pm = context.getSystemService(PowerManager::class.java)
                if (!pm.isIgnoringBatteryOptimizations(context.packageName)) {
                    Muted("삼성 기기는 배터리 최적화 때문에 연결이 끊길 수 있습니다. ‘제한 없음’으로 바꾸면 안정적으로 받습니다.")
                    OutlinedButton(onClick = {
                        try { context.startActivity(Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:" + context.packageName))) } catch (_: Exception) { }
                    }) { Text("배터리 설정 열기") }
                }
            }
            ToggleRow("받았을 때 알림", "앱을 보고 있지 않을 때 받은 항목을 알려 줍니다.", notifications) { notifications = it; s.notifications = it }
            ToggleRow("클립보드 기록 저장", "텍스트와 이미지를 각각 최근 50개까지 이 기기에 보관합니다.", history) { history = it; s.saveHistory = it }
        }
        SectionCard("업데이트") {
            Text("현재 버전 ${BuildConfig.VERSION_NAME}")
            ToggleRow("앱을 열 때 업데이트 확인", "새 버전이 나오면 홈 화면에 알려 줍니다.", updates) { updates = it; s.checkUpdates = it }
            OutlinedButton(enabled = !checking, onClick = {
                checking = true
                scope.launch {
                    try {
                        val r = Updater.check(BuildConfig.VERSION_NAME)
                        if (r == null) toast("최신 버전을 사용 중입니다.") else { app.update.value = r; toast("새 버전 ${r.version}이(가) 있습니다. 홈에서 받을 수 있습니다.") }
                    } catch (e: Exception) { toast("확인하지 못했습니다: ${e.message}") } finally { checking = false }
                }
            }) { Text("지금 확인") }
        }
        SectionCard("고급") {
            Muted("중계 서버(ntfy) 주소입니다. 내용은 기기에서 암호화되므로 서버는 내용을 볼 수 없습니다. 바꾸면 이 기기는 그룹에서 빠지고, 다른 기기들도 같은 주소로 다시 연결해야 합니다.")
            OutlinedTextField(server, { server = it }, singleLine = true, label = { Text("서버 주소") }, modifier = Modifier.fillMaxWidth())
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                OutlinedButton(onClick = {
                    scope.launch {
                        try {
                            val value = Group.checkServer(server)
                            if (value != app.state.currentGroup.server) { app.sync.changeServer(value); toast("서버를 바꿨습니다.") }
                        } catch (e: Exception) { toast(e.message ?: "주소가 올바르지 않습니다.") }
                    }
                }) { Text("적용") }
                TextButton(onClick = { server = Group.DEFAULT_SERVER }) { Text("기본값") }
            }
        }
        SectionCard("정보") {
            Muted("ClipBridge는 PC, 폰, 태블릿 사이에서 클립보드를 주고받는 오픈소스 앱입니다. 전송 내용은 그룹 키로 종단간 암호화됩니다.")
            TextButton(onClick = { uri.openUri("https://github.com/" + Updater.REPOSITORY) }) { Text("github.com/" + Updater.REPOSITORY) }
        }
    }
}
