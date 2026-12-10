package io.github.modkiserman.clipbridge

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.BackHandler
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.foundation.layout.*
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import io.github.modkiserman.clipbridge.ui.*
import kotlinx.coroutines.launch

enum class Page(val title: String, val icon: ImageVector) {
    Home("홈", Icons.Filled.Home),
    History("클립보드 기록", Icons.Filled.History),
    Settings("설정", Icons.Filled.Settings),
}

class MainActivity : ComponentActivity() {
    private var page = mutableStateOf(Page.Home)
    private val clipListener = android.content.ClipboardManager.OnPrimaryClipChangedListener { capture() }

    /** Android only lets the app in front read the clipboard, so new copies are sent whenever ClipBridge is in front. */
    private fun capture() {
        val app = App.of(this)
        app.scope.launch { app.captureClipboard(manual = false) }
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (hasFocus) capture()
    }

    override fun onResume() {
        super.onResume()
        App.of(this).clipboard.addListener(clipListener)
    }

    override fun onPause() {
        App.of(this).clipboard.removeListener(clipListener)
        super.onPause()
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        enableEdgeToEdge()
        super.onCreate(savedInstanceState)
        handle(intent)
        val app = App.of(this)
        if (app.settings.checkUpdates) app.scope.launch {
            try {
                val r = Updater.check(BuildConfig.VERSION_NAME)
                if (r != null && r.tag != app.settings.skippedVersion) app.update.value = r
            } catch (_: Exception) { }
        }
        if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED)
            requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), 1)
        setContent { ClipBridgeTheme(app) { Shell(app, page) } }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handle(intent)
    }

    private fun handle(intent: Intent?) {
        intent?.getStringExtra(EXTRA_PAGE)?.let { p -> (Page.entries.firstOrNull { it.name.equals(p, true) } ?: Page.Settings.takeIf { p.equals("devices", true) })?.let { page.value = it } }
    }

    companion object { const val EXTRA_PAGE = "page" }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun Shell(app: App, page: MutableState<Page>) {
    val wide = LocalConfiguration.current.screenWidthDp >= 840
    val drawer = rememberDrawerState(DrawerValue.Closed)
    val scope = rememberCoroutineScope()
    val snackbar = remember { SnackbarHostState() }
    val toast: (String) -> Unit = { msg -> scope.launch { snackbar.currentSnackbarData?.dismiss(); snackbar.showSnackbar(msg) } }

    BackHandler(enabled = drawer.isOpen || page.value != Page.Home) {
        if (drawer.isOpen) scope.launch { drawer.close() } else page.value = Page.Home
    }

    val items: @Composable ColumnScope.() -> Unit = {
        Row(Modifier.padding(horizontal = 24.dp, vertical = 20.dp), verticalAlignment = androidx.compose.ui.Alignment.CenterVertically) {
            androidx.compose.foundation.Image(androidx.compose.ui.res.painterResource(R.drawable.logo), contentDescription = null, modifier = Modifier.size(40.dp))
            Spacer(Modifier.width(12.dp))
            Text("ClipBridge", style = MaterialTheme.typography.headlineSmall, fontWeight = FontWeight.Bold, fontFamily = androidx.compose.ui.text.font.FontFamily.Serif)
        }
        Page.entries.forEach { p ->
            NavigationDrawerItem(
                label = { Text(p.title) },
                icon = { Icon(p.icon, contentDescription = null) },
                selected = page.value == p,
                onClick = { page.value = p; scope.launch { drawer.close() } },
                modifier = Modifier.padding(horizontal = 12.dp),
            )
        }
        Spacer(Modifier.weight(1f))
        StatusLine(app, Modifier.padding(horizontal = 28.dp, vertical = 16.dp))
    }

    val content: @Composable () -> Unit = {
        Scaffold(
            topBar = {
                TopAppBar(
                    title = { Text(page.value.title) },
                    navigationIcon = {
                        if (!wide) IconButton(onClick = { scope.launch { drawer.open() } }) { Icon(Icons.Filled.Menu, contentDescription = "메뉴") }
                    },
                )
            },
            snackbarHost = { SnackbarHost(snackbar) },
        ) { padding ->
            Box(Modifier.padding(padding).fillMaxSize()) {
                when (page.value) {
                    Page.Home -> HomeScreen(app, toast) { page.value = it }
                    Page.History -> HistoryScreen(app, toast)
                    Page.Settings -> SettingsScreen(app, toast)
                }
            }
        }
    }

    if (wide) {
        PermanentNavigationDrawer(drawerContent = { PermanentDrawerSheet(Modifier.width(280.dp)) { items() } }) { content() }
    } else {
        ModalNavigationDrawer(drawerState = drawer, drawerContent = { ModalDrawerSheet { items() } }) { content() }
    }
}
