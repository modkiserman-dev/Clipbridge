package io.github.modkiserman.clipbridge

import android.app.Application
import android.app.NotificationChannel
import android.app.NotificationManager
import android.content.Context
import android.os.Build
import android.provider.Settings as SystemSettings
import android.util.Log
import androidx.lifecycle.DefaultLifecycleObserver
import androidx.lifecycle.LifecycleOwner
import androidx.lifecycle.ProcessLifecycleOwner
import io.github.modkiserman.clipbridge.core.*
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch

class App : Application() {
    val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main)
    lateinit var settings: AppSettings private set
    lateinit var state: DeviceState private set
    lateinit var history: History private set
    lateinit var sync: Sync private set
    lateinit var clipboard: ClipboardBridge private set

    /** Bumped whenever members, group or history change, so the UI can recompose. */
    private val _revision = MutableStateFlow(0)
    val revision: StateFlow<Int> = _revision
    private val _latest = MutableStateFlow<HistoryItem?>(null)
    val latest: StateFlow<HistoryItem?> = _latest
    val update = MutableStateFlow<Release?>(null)

    @Volatile var inForeground = false
        private set
    private var stopJob: Job? = null

    override fun onCreate() {
        super.onCreate()
        instance = this
        settings = AppSettings(this)
        history = History(filesDir.resolve("history"))
        state = try {
            DeviceState(KeystoreStore(this), defaultName())
        } catch (e: Exception) {
            Log.w(TAG, "Stored state unreadable, starting fresh", e)
            getSharedPreferences(KeystoreStore.PREFS, MODE_PRIVATE).edit().clear().commit()
            DeviceState(KeystoreStore(this), defaultName())
        }
        sync = Sync(NtfyRelay("ClipBridge-Android/" + BuildConfig.VERSION_NAME), state, "android") { Log.i(TAG, it) }
        clipboard = ClipboardBridge(this)
        _latest.value = history.latest()
        state.addListener { _revision.value++ }
        history.addListener { _revision.value++; _latest.value = history.latest() }
        sync.onReceived = { clip, live -> onReceived(clip, live) }
        createChannels()

        ProcessLifecycleOwner.get().lifecycle.addObserver(object : DefaultLifecycleObserver {
            override fun onStart(owner: LifecycleOwner) {
                inForeground = true
                stopJob?.cancel()
                sync.start()
            }

            override fun onStop(owner: LifecycleOwner) {
                inForeground = false
                if (!settings.backgroundReceive) stopJob = scope.launch { delay(30_000); if (!inForeground && !settings.backgroundReceive) sync.stop() }
            }
        })
        if (settings.backgroundReceive) SyncService.start(this)
    }

    private fun defaultName(): String {
        val custom = try { SystemSettings.Global.getString(contentResolver, SystemSettings.Global.DEVICE_NAME) } catch (_: Exception) { null }
        return Crypto.cleanName(custom ?: Build.MODEL, "Android")
    }

    private suspend fun onReceived(clip: Clip, live: Boolean) {
        val item = if (settings.saveHistory) history.add(clip) else null
        if (!live) return
        val copied = try { clipboard.write(clip, item); true } catch (e: Exception) { Log.w(TAG, "clipboard write failed", e); false }
        if (!inForeground && settings.notifications) Notifications.received(this, clip, copied)
    }

    private fun createChannels() {
        val nm = getSystemService(NotificationManager::class.java)
        nm.createNotificationChannel(NotificationChannel(CHANNEL_SERVICE, "백그라운드 수신", NotificationManager.IMPORTANCE_MIN).apply {
            description = "다른 기기에서 보낸 항목을 받기 위해 연결을 유지합니다."
            setShowBadge(false)
        })
        nm.createNotificationChannel(NotificationChannel(CHANNEL_RECEIVED, "받은 항목", NotificationManager.IMPORTANCE_DEFAULT).apply {
            description = "다른 기기에서 텍스트나 이미지가 도착하면 알려 줍니다."
        })
    }

    companion object {
        const val TAG = "ClipBridge"
        const val CHANNEL_SERVICE = "service"
        const val CHANNEL_RECEIVED = "received"
        lateinit var instance: App private set
        fun of(context: Context) = context.applicationContext as App
    }
}

class AppSettings(context: Context) {
    private val prefs = context.getSharedPreferences("settings", Context.MODE_PRIVATE)
    var backgroundReceive: Boolean
        get() = prefs.getBoolean("background", false)
        set(v) = prefs.edit().putBoolean("background", v).apply()
    var notifications: Boolean
        get() = prefs.getBoolean("notifications", true)
        set(v) = prefs.edit().putBoolean("notifications", v).apply()
    var saveHistory: Boolean
        get() = prefs.getBoolean("history", true)
        set(v) = prefs.edit().putBoolean("history", v).apply()
    var checkUpdates: Boolean
        get() = prefs.getBoolean("updates", true)
        set(v) = prefs.edit().putBoolean("updates", v).apply()
    var skippedVersion: String?
        get() = prefs.getString("skipped", null)
        set(v) = prefs.edit().putString("skipped", v).apply()
}
