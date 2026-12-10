package io.github.modkiserman.clipbridge

import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.IBinder
import androidx.core.app.ServiceCompat
import io.github.modkiserman.clipbridge.core.SyncStatus
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.launch

/** Foreground service that keeps the sync connection open in the background and watches for new screenshots. */
class SyncService : Service() {
    private var watcher: Job? = null
    private var screenshots: ScreenshotWatcher? = null

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val app = App.of(this)
        if (!app.settings.backgroundReceive && !app.settings.autoScreenshots) { stopSelf(); return START_NOT_STICKY }
        val type = if (Build.VERSION.SDK_INT >= 34) ServiceInfo.FOREGROUND_SERVICE_TYPE_SPECIAL_USE else 0
        ServiceCompat.startForeground(this, Notifications.SERVICE_ID, Notifications.service(this, "연결 중"), type)
        app.sync.start()
        if (app.settings.autoScreenshots && ScreenshotWatcher.allowed(this)) {
            if (screenshots == null) screenshots = ScreenshotWatcher(app).also { it.start() }
        } else { screenshots?.stop(); screenshots = null }
        watcher?.cancel()
        watcher = app.scope.launch {
            app.sync.status.collectLatest { s ->
                val text = when (s.status) { SyncStatus.Online -> "다른 기기에서 보낸 항목을 받을 수 있습니다."; SyncStatus.Connecting -> "연결 중"; else -> s.text }
                androidx.core.app.NotificationManagerCompat.from(this@SyncService).let {
                    try { it.notify(Notifications.SERVICE_ID, Notifications.service(this@SyncService, text)) } catch (_: SecurityException) { }
                }
            }
        }
        return START_STICKY
    }

    override fun onDestroy() {
        screenshots?.stop()
        watcher?.cancel()
        super.onDestroy()
    }

    companion object {
        fun start(context: Context) {
            try { context.startForegroundService(Intent(context, SyncService::class.java)) } catch (_: Exception) { }
        }

        fun stop(context: Context) {
            context.stopService(Intent(context, SyncService::class.java))
        }
    }
}

class BootReceiver : android.content.BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val s = App.of(context).settings
        if (s.backgroundReceive || s.autoScreenshots) SyncService.start(context)
    }
}
