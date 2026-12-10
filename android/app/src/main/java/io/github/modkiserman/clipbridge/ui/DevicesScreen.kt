package io.github.modkiserman.clipbridge.ui

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Laptop
import androidx.compose.material.icons.filled.Smartphone
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import io.github.modkiserman.clipbridge.App
import io.github.modkiserman.clipbridge.Updater
import io.github.modkiserman.clipbridge.core.Group
import io.github.modkiserman.clipbridge.core.JoinRequest
import io.github.modkiserman.clipbridge.core.PairCode
import io.github.modkiserman.clipbridge.core.PairInvite
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

@Composable
fun DevicesScreen(app: App, toast: (String) -> Unit) {
    val scope = rememberCoroutineScope()
    val revision by app.revision.collectAsState()
    val members = remember(revision) { app.state.memberList }
    var showAdd by remember { mutableStateOf(false) }
    var showJoin by remember { mutableStateOf(false) }
    var rename by remember { mutableStateOf<String?>(null) }
    var removeTarget by remember { mutableStateOf<Pair<String, String>?>(null) }
    var confirmLeave by remember { mutableStateOf(false) }
    val uri = LocalUriHandler.current

    ScreenColumn {
        SectionCard("이 기기") {
            Text(app.state.displayName, style = MaterialTheme.typography.titleMedium)
            OutlinedButton(onClick = { rename = app.state.displayName }) { Text("이름 변경") }
        }
        SectionCard("연결된 기기") {
            Muted("같은 그룹의 기기끼리 클립보드를 주고받습니다. PC 없이 폰과 태블릿끼리도 연결할 수 있습니다.")
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Button(onClick = { showAdd = true }) { Text("기기 추가") }
                OutlinedButton(onClick = { showJoin = true }) { Text("코드 입력") }
            }
            if (members.isEmpty()) Muted("아직 연결된 기기가 없습니다.")
            members.forEach { (id, m) ->
                ListItem(
                    leadingContent = { Icon(if (m.platform == "windows") Icons.Filled.Laptop else Icons.Filled.Smartphone, contentDescription = null, tint = MaterialTheme.colorScheme.primary) },
                    headlineContent = { Text(m.name) },
                    supportingContent = { Text("${if (m.platform == "windows") "Windows" else "Android"} · 마지막 활동 ${ago(m.lastSeen)}") },
                    trailingContent = { TextButton(onClick = { removeTarget = id to m.name }) { Text("제거", color = Danger) } },
                    colors = ListItemDefaults.colors(containerColor = androidx.compose.ui.graphics.Color.Transparent),
                )
            }
            if (members.isNotEmpty()) TextButton(onClick = { confirmLeave = true }) { Text("이 기기를 그룹에서 빼기", color = Danger) }
        }
        SectionCard("PC용 프로그램") {
            Muted("Windows PC에서 아래 페이지의 ClipBridge.exe를 내려받아 실행하면 됩니다. 설치 없이 파일 하나로 동작합니다.")
            OutlinedButton(onClick = { uri.openUri(Updater.RELEASES_PAGE) }) { Text("GitHub에서 열기") }
        }
    }

    if (showAdd) AddDeviceDialog(app) { showAdd = false }
    if (showJoin) JoinDialog(app, toast) { showJoin = false }
    rename?.let { current ->
        var value by remember { mutableStateOf(current) }
        AlertDialog(
            onDismissRequest = { rename = null },
            title = { Text("이 기기의 이름") },
            text = { OutlinedTextField(value, { if (it.length <= 40) value = it }, singleLine = true, label = { Text("다른 기기에 표시될 이름") }) },
            confirmButton = { TextButton(onClick = { rename = null; scope.launch { try { app.sync.rename(value) } catch (e: Exception) { toast("이름을 알리지 못했습니다: ${e.message}") } } }) { Text("확인") } },
            dismissButton = { TextButton(onClick = { rename = null }) { Text("취소") } },
        )
    }
    removeTarget?.let { (id, name) ->
        AlertDialog(
            onDismissRequest = { removeTarget = null },
            title = { Text("‘$name’ 제거") },
            text = { Text("남은 기기들은 새 암호 키로 자동 전환되고, 제거된 기기는 더 이상 내용을 받을 수 없습니다.") },
            confirmButton = { TextButton(onClick = { removeTarget = null; scope.launch { try { app.sync.remove(id); toast("제거했습니다.") } catch (e: Exception) { toast("제거하지 못했습니다: ${e.message}") } } }) { Text("제거", color = Danger) } },
            dismissButton = { TextButton(onClick = { removeTarget = null }) { Text("취소") } },
        )
    }
    if (confirmLeave) AlertDialog(
        onDismissRequest = { confirmLeave = false },
        title = { Text("그룹에서 빼기") },
        text = { Text("이 기기를 현재 그룹에서 빼고 새 그룹을 시작합니다. 다시 연결하려면 코드를 다시 입력해야 합니다.") },
        confirmButton = { TextButton(onClick = { confirmLeave = false; scope.launch { try { app.sync.leave() } catch (e: Exception) { toast(e.message ?: "실패") } } }) { Text("빼기", color = Danger) } },
        dismissButton = { TextButton(onClick = { confirmLeave = false }) { Text("취소") } },
    )
}

@Composable
private fun BigCode(text: String) = Text(text, fontFamily = FontFamily.Monospace, fontWeight = FontWeight.Bold, fontSize = 44.sp, letterSpacing = 6.sp,
    color = MaterialTheme.colorScheme.primary, textAlign = TextAlign.Center, modifier = Modifier.fillMaxWidth())

@Composable
fun AddDeviceDialog(app: App, close: () -> Unit) {
    val scope = rememberCoroutineScope()
    val invite = remember { app.sync.invite() }
    val requests = remember { mutableStateListOf<JoinRequest>() }
    var info by remember { mutableStateOf("상대 기기에서 이 코드를 입력하면 여기에서 허용 여부를 묻습니다.") }
    var left by remember { mutableLongStateOf(invite.expiresAt - System.currentTimeMillis()) }
    var busy by remember { mutableStateOf(false) }

    DisposableEffect(Unit) {
        invite.start({ r -> scope.launch { requests.add(r) } }, { e -> scope.launch { info = "중계 서버 연결이 불안정합니다: $e" } })
        onDispose { invite.close() }
    }
    LaunchedEffect(Unit) { while (left > 0) { delay(1000); left = invite.expiresAt - System.currentTimeMillis() } }

    val request = requests.firstOrNull()
    AlertDialog(
        onDismissRequest = close,
        title = { Text(if (request == null) "기기 추가" else "연결 요청") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                if (request == null) {
                    Text("연결할 기기의 ClipBridge에서 ‘코드 입력’을 누르고 아래 코드를 입력하세요.")
                    BigCode(if (left > 0) PairCode.display(invite.code) else "만료")
                    Muted(if (left > 0) "${left / 60000}:${"%02d".format((left / 1000) % 60)} 남음" else "닫고 다시 ‘기기 추가’를 눌러 주세요.")
                    Muted(info)
                } else {
                    Text("‘${request.name}’(${if (request.platform == "windows") "Windows PC" else "Android"})이(가) 연결을 요청했습니다.")
                    Text("상대 기기 화면에 아래 숫자가 똑같이 보이면 허용을 누르세요.")
                    BigCode(request.sas)
                }
            }
        },
        confirmButton = {
            if (request != null) TextButton(enabled = !busy, onClick = {
                busy = true
                scope.launch {
                    try { invite.approve(request); info = "‘${request.name}’을(를) 연결했습니다." } catch (e: Exception) { info = "응답을 보내지 못했습니다: ${e.message}" }
                    requests.remove(request); busy = false
                }
            }) { Text("허용") } else TextButton(onClick = close) { Text("닫기") }
        },
        dismissButton = {
            if (request != null) TextButton(enabled = !busy, onClick = {
                busy = true
                scope.launch { try { invite.reject(request) } catch (_: Exception) { }; requests.remove(request); busy = false; info = "요청을 거부했습니다." }
            }) { Text("거부") }
        },
    )
}

@Composable
fun JoinDialog(app: App, toast: (String) -> Unit, close: () -> Unit) {
    val scope = rememberCoroutineScope()
    var code by remember { mutableStateOf("") }
    var server by remember { mutableStateOf(Group.DEFAULT_SERVER) }
    var advanced by remember { mutableStateOf(false) }
    var sas by remember { mutableStateOf<String?>(null) }
    var message by remember { mutableStateOf<String?>(null) }
    var job by remember { mutableStateOf<kotlinx.coroutines.Job?>(null) }
    val hasMembers = remember { app.state.memberList.isNotEmpty() }

    AlertDialog(
        onDismissRequest = { job?.cancel(); close() },
        title = { Text("코드 입력") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                if (sas == null) {
                    Text("상대 기기의 ‘기기 추가’ 화면에 보이는 4자리 코드를 입력하세요.")
                    OutlinedTextField(
                        value = code, onValueChange = { if (it.length <= 5) code = it.uppercase() }, singleLine = true, enabled = job == null,
                        textStyle = MaterialTheme.typography.headlineMedium.copy(fontFamily = FontFamily.Monospace, textAlign = TextAlign.Center),
                        keyboardOptions = KeyboardOptions(capitalization = KeyboardCapitalization.Characters, autoCorrectEnabled = false),
                        modifier = Modifier.fillMaxWidth(),
                    )
                    if (hasMembers) Muted("연결하면 이 기기는 상대 기기의 그룹으로 옮겨 가고, 지금 연결된 기기와는 끊어집니다.")
                    TextButton(onClick = { advanced = !advanced }) { Text("고급: 중계 서버 주소") }
                    if (advanced) OutlinedTextField(server, { server = it }, singleLine = true, label = { Text("서버") }, modifier = Modifier.fillMaxWidth())
                } else {
                    Text("상대 기기에 아래 숫자가 똑같이 보이는지 확인한 뒤, 상대 기기에서 ‘허용’을 눌러 주세요.")
                    BigCode(sas!!)
                }
                message?.let { Text(it, color = if (job == null) Danger else MaterialTheme.colorScheme.onSurfaceVariant) }
            }
        },
        confirmButton = {
            TextButton(enabled = job == null, onClick = {
                if (PairCode.normalize(code) == null) { message = "코드는 4자리 영문·숫자입니다."; return@TextButton }
                message = "상대 기기를 찾는 중…"
                job = scope.launch {
                    try {
                        app.sync.join(server, code) { n -> scope.launch { sas = n } }
                        toast("연결되었습니다.")
                        close()
                    } catch (e: kotlinx.coroutines.CancellationException) {
                        throw e
                    } catch (e: Exception) {
                        sas = null
                        message = e.message ?: "연결하지 못했습니다."
                    } finally { job = null }
                }
            }) { Text("연결") }
        },
        dismissButton = { TextButton(onClick = { job?.cancel(); close() }) { Text("닫기") } },
    )
}
