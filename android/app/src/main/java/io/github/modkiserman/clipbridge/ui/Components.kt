package io.github.modkiserman.clipbridge.ui

import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Laptop
import androidx.compose.material.icons.filled.Smartphone
import androidx.compose.material.icons.outlined.Info
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import io.github.modkiserman.clipbridge.App
import io.github.modkiserman.clipbridge.core.SyncStatus

@Composable
fun SectionCard(title: String? = null, modifier: Modifier = Modifier, info: String? = null, content: @Composable ColumnScope.() -> Unit) {
    ElevatedCard(modifier.fillMaxWidth()) {
        Column(Modifier.padding(20.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            if (title != null) InfoTitle(title, info, style = MaterialTheme.typography.titleMedium.copy(fontWeight = FontWeight.Bold))
            content()
        }
    }
}

/** A title with an ⓘ button that shows the longer explanation only when tapped. */
@Composable
fun InfoTitle(title: String, info: String?, modifier: Modifier = Modifier, style: androidx.compose.ui.text.TextStyle = MaterialTheme.typography.bodyLarge) {
    var open by remember { mutableStateOf(false) }
    Row(modifier, verticalAlignment = Alignment.CenterVertically) {
        Text(title, style = style)
        if (info != null) IconButton(onClick = { open = true }, modifier = Modifier.size(32.dp)) {
            Icon(Icons.Outlined.Info, contentDescription = "설명 보기", modifier = Modifier.size(18.dp), tint = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
    if (open && info != null) AlertDialog(
        onDismissRequest = { open = false },
        title = { Text(title) },
        text = { Text(info) },
        confirmButton = { TextButton(onClick = { open = false }) { Text("확인") } },
    )
}

/** Connected devices shown like app icons: green when online, red when not, name underneath. */
@Composable
fun DeviceTiles(app: App) {
    val revision by app.revision.collectAsState()
    val status by app.sync.status.collectAsState()
    var tick by remember { mutableIntStateOf(0) }
    LaunchedEffect(Unit) { while (true) { kotlinx.coroutines.delay(30_000); tick++ } } // Online/offline also changes with time.
    val members = remember(revision, status, tick) { app.state.memberList.sortedBy { it.second.name } }
    Row(horizontalArrangement = Arrangement.spacedBy(4.dp), modifier = Modifier.horizontalScroll(rememberScrollState())) {
        members.forEach { (_, m) ->
            val online = remember(revision, status, tick) { app.sync.isOnline(m) }
            Column(Modifier.width(80.dp).padding(vertical = 4.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                Icon(
                    if (m.platform == "windows") Icons.Filled.Laptop else Icons.Filled.Smartphone,
                    contentDescription = if (online) "연결됨" else "연결 끊김",
                    tint = if (online) Online else Danger,
                    modifier = Modifier.size(36.dp),
                )
                Spacer(Modifier.height(4.dp))
                Text(m.name, style = MaterialTheme.typography.labelMedium, maxLines = 1, overflow = TextOverflow.Ellipsis, textAlign = TextAlign.Center)
            }
        }
    }
}

@Composable
fun Muted(text: String) = Text(text, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)

@Composable
fun StatusLine(app: App, modifier: Modifier = Modifier) {
    val s by app.sync.status.collectAsState()
    val color = when (s.status) { SyncStatus.Online -> Online; SyncStatus.Connecting -> Warning; else -> Danger }
    val label = when (s.status) { SyncStatus.Online -> "연결됨"; SyncStatus.Connecting -> "연결 중…"; else -> "오프라인" }
    Row(modifier, verticalAlignment = Alignment.CenterVertically) {
        Text("●", color = color)
        Spacer(Modifier.width(6.dp))
        Text(label, style = MaterialTheme.typography.bodyMedium)
    }
}

@Composable
fun ScreenColumn(content: @Composable ColumnScope.() -> Unit) {
    Column(
        Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(16.dp),
        verticalArrangement = Arrangement.spacedBy(14.dp),
        content = content,
    )
}
