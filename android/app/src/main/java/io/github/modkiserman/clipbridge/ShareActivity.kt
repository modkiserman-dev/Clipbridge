package io.github.modkiserman.clipbridge

import android.content.Intent
import android.net.Uri
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.core.content.IntentCompat
import io.github.modkiserman.clipbridge.ui.ClipBridgeTheme
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** Receives a shared image or text, sends it to the group right away and closes. */
class ShareActivity : ComponentActivity() {
    private enum class Phase { Sending, Done, Failed, NoDevices }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val app = App.of(this)
        app.sync.start()
        val share = intent
        setContent {
            ClipBridgeTheme(app) {
                var phase by remember { mutableStateOf(if (app.state.memberList.isEmpty()) Phase.NoDevices else Phase.Sending) }
                var error by remember { mutableStateOf("") }
                var attempt by remember { mutableIntStateOf(0) }
                LaunchedEffect(attempt) {
                    if (phase == Phase.NoDevices) return@LaunchedEffect
                    phase = Phase.Sending
                    try {
                        val items = withContext(Dispatchers.IO) { read(share) }
                        for (item in items.filter { it.file == null }) {
                            val mime = item.mime; val data = item.data; val fileName = item.name
                            val id = java.util.UUID.randomUUID().toString()
                            if (attempt == 0 && app.settings.saveHistory && fileName == null) app.history.add(io.github.modkiserman.clipbridge.core.Clip(id, app.state.deviceId, app.state.displayName, io.github.modkiserman.clipbridge.core.Crypto.now(), mime, data), "이 기기")
                            app.sync.send(mime, data, id, fileName)
                        }
                        // Large files go to the app's send queue last, which sends them in parts even after this window closes.
                        for (item in items.filter { it.file != null }) if (!app.share(item)) throw IllegalStateException(app.sendStatus.value)
                        phase = Phase.Done
                        delay(900)
                        finish()
                    } catch (e: Exception) {
                        error = e.message ?: "인터넷 연결을 확인해 주세요."
                        phase = Phase.Failed
                    }
                }
                Surface(shape = MaterialTheme.shapes.extraLarge, tonalElevation = 6.dp, modifier = Modifier.widthIn(min = 280.dp, max = 400.dp)) {
                    Column(Modifier.padding(24.dp), verticalArrangement = Arrangement.spacedBy(12.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                        when (phase) {
                            Phase.Sending -> { CircularProgressIndicator(); Text("암호화해서 보내는 중…") }
                            Phase.Done -> Text("✓ 보냈습니다", style = MaterialTheme.typography.titleLarge, fontWeight = FontWeight.Bold)
                            Phase.Failed -> {
                                Text("보내지 못했습니다", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.Bold)
                                Text(error)
                                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                                    Button(onClick = { attempt++ }) { Text("다시 시도") }
                                    TextButton(onClick = { finish() }) { Text("닫기") }
                                }
                            }
                            Phase.NoDevices -> {
                                Text("연결된 기기가 없습니다", style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.Bold)
                                Text("먼저 ClipBridge에서 다른 기기를 연결해 주세요.")
                                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                                    Button(onClick = {
                                        startActivity(Intent(this@ShareActivity, MainActivity::class.java).putExtra(MainActivity.EXTRA_PAGE, Page.Settings.name))
                                        finish()
                                    }) { Text("기기 연결하기") }
                                    TextButton(onClick = { finish() }) { Text("닫기") }
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    /** What was shared: one image goes to the other clipboards, other files (PDF and so on) or several items go as files. */
    private fun max() = io.github.modkiserman.clipbridge.core.Protocol.maxFileFor(App.of(this).state.currentGroup.server)

    private fun read(share: Intent): List<Files.Picked> {
        val type = share.type ?: ""
        if (share.action == Intent.ACTION_SEND_MULTIPLE) {
            val uris = IntentCompat.getParcelableArrayListExtra(share, Intent.EXTRA_STREAM, Uri::class.java)
                ?: share.clipData?.let { c -> ArrayList((0 until c.itemCount).mapNotNull { c.getItemAt(it).uri }) } ?: arrayListOf()
            require(uris.isNotEmpty()) { "보낼 파일이 없습니다." }
            return uris.map { Files.read(this, it, max()) }
        }
        val stream = IntentCompat.getParcelableExtra(share, Intent.EXTRA_STREAM, Uri::class.java) ?: share.clipData?.takeIf { it.itemCount > 0 }?.getItemAt(0)?.uri
        if (stream != null) {
            if (type.startsWith("image/")) {
                val (m, d) = App.of(this).clipboard.readImage(stream)
                return listOf(Files.Picked(m, d, null))
            }
            return listOf(Files.read(this, stream, max()))
        }
        val text = share.getCharSequenceExtra(Intent.EXTRA_TEXT)?.toString()
        if (!text.isNullOrEmpty()) return listOf(Files.Picked("text/plain", text.toByteArray(), null))
        throw IllegalArgumentException("텍스트, 이미지나 파일을 공유해 주세요.")
    }
}
