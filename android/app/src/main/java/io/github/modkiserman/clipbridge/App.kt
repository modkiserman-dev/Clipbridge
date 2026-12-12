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
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import java.io.File
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.UUID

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
    /** Whether the update popup is showing. Once dismissed for a version, only a small badge reminds of it. */
    val updatePrompt = MutableStateFlow(false)
    /** "system", "light" or "dark"; the UI recomposes when it changes. */
    val themeMode = MutableStateFlow("system")
    /** Clipboard secret mode: the home screen leaves out the latest item. */
    val hidePreview = MutableStateFlow(false)
    /** Files secret mode: the files screen leaves out the received files list, and file names stay out of status lines. */
    val hideFiles = MutableStateFlow(false)
    /** Short text about automatic sending, shown on the home screen. */
    val sendStatus = MutableStateFlow("이 기기에서 보낸 항목은 연결된 모든 기기로 바로 갑니다.")
    /** Bumped when a file is saved to Download/ClipBridge, so the received files list reloads. */
    val receivedFiles = MutableStateFlow(0)
    private val outbox = Channel<Clip>(Channel.UNLIMITED)
    @Volatile private var queued = 0
    private val logFile by lazy { File(filesDir, "log.txt") }

    @Volatile var inForeground = false
        private set
    private var stopJob: Job? = null

    override fun onCreate() {
        super.onCreate()
        instance = this
        settings = AppSettings(this)
        history = History(filesDir.resolve("history"))
        history.limit = { if (it == HistoryKind.Text) settings.historyTexts else settings.historyImages }
        themeMode.value = settings.themeMode
        hidePreview.value = settings.hidePreview
        hideFiles.value = settings.hideFiles
        state = try {
            DeviceState(KeystoreStore(this), defaultName())
        } catch (e: Exception) {
            Log.w(TAG, "Stored state unreadable, starting fresh", e)
            getSharedPreferences(KeystoreStore.PREFS, MODE_PRIVATE).edit().clear().commit()
            DeviceState(KeystoreStore(this), defaultName())
        }
        sync = Sync(NtfyRelay("ClipBridge-Android/" + BuildConfig.VERSION_NAME) { state.currentToken }, state, "android") { log(it) }
        sync.hideNames = { settings.hideFiles }
        clipboard = ClipboardBridge(this)
        _latest.value = history.latest()
        state.addListener { _revision.value++ }
        history.addListener { _revision.value++; _latest.value = history.latest() }
        sync.onReceived = { clip, live -> onReceived(clip, live) }
        sync.incomingDir = File(cacheDir, "incoming")
        sync.onReceiving = { sendStatus.value = it }
        Files.cleanOutgoing(this)
        createChannels()

        ProcessLifecycleOwner.get().lifecycle.addObserver(object : DefaultLifecycleObserver {
            override fun onStart(owner: LifecycleOwner) {
                inForeground = true
                stopJob?.cancel()
                sync.start()
            }

            override fun onStop(owner: LifecycleOwner) {
                inForeground = false
                if (!settings.backgroundReceive && !settings.autoScreenshots) stopJob = scope.launch { delay(30_000); if (!inForeground && !settings.backgroundReceive && !settings.autoScreenshots) sync.stop() }
            }
        })
        if (settings.backgroundReceive || settings.autoScreenshots) SyncService.start(this)
        scope.launch(Dispatchers.IO) { sendLoop() }
    }

    /** Writes a line to the diagnostic log (kept small) and to logcat. */
    fun log(message: String) {
        Log.i(TAG, message)
        try {
            synchronized(logFile) {
                if (logFile.length() > 200_000) logFile.writeText(logFile.readLines().takeLast(400).joinToString("\n", postfix = "\n"))
                logFile.appendText(SimpleDateFormat("MM-dd HH:mm:ss", Locale.KOREA).format(Date()) + " " + message + "\n")
            }
        } catch (_: Exception) { }
    }

    fun readLog(): String = try { synchronized(logFile) { if (logFile.exists()) logFile.readText().takeLast(30_000) else "" } } catch (_: Exception) { "" }

    /**
     * Shares something this device copied or captured: keeps it in the history right away and
     * queues it, so items made during a slow upload are never dropped.
     */
    fun share(mime: String, data: ByteArray, origin: String = "이 기기", fileName: String? = null): Boolean {
        try { Protocol.validateContent(mime, data, fileName) } catch (e: Exception) { sendStatus.value = "보내지 않음: ${e.message}"; return false }
        val clip = Clip(UUID.randomUUID().toString(), state.deviceId, state.displayName, Crypto.now(), mime, data, fileName)
        if (settings.saveHistory && !clip.isFile) history.add(clip, origin)
        if (state.memberList.isEmpty()) { sendStatus.value = "연결된 기기가 없어 기록에만 저장했습니다."; return false }
        synchronized(this) { queued++ }
        outbox.trySend(clip)
        return true
    }

    /**
     * Sends what is on the clipboard now. Android lets an app read the clipboard only while it is in front,
     * so this runs when ClipBridge comes to the front, while it stays there, and from the notification button.
     * Returns a message for the user when [manual], otherwise null.
     */
    suspend fun captureClipboard(manual: Boolean): String? {
        val stamp = clipboard.timestamp()
        if (!manual && stamp != 0L && stamp == settings.lastClipboardStamp) return null
        if (clipboard.holdsOwn()) { settings.lastClipboardStamp = stamp; return if (manual) "ClipBridge가 받아서 넣은 항목이라 다시 보내지 않았습니다." else null }
        // Passwords and the like, marked by the app that copied them, are not sent or kept in the history.
        if (settings.skipSensitive && clipboard.isSensitive()) {
            settings.lastClipboardStamp = stamp
            sendStatus.value = "민감한 내용(비밀번호 등)이라 보내지 않았습니다."
            return if (manual) sendStatus.value else null
        }
        val content = try { clipboard.read() } catch (e: Exception) { return if (manual) "클립보드를 읽지 못했습니다: ${e.message}" else null }
        settings.lastClipboardStamp = stamp
        if (content == null) return if (manual) "클립보드에 텍스트나 이미지가 없습니다." else null
        val hash = Crypto.sha(content.second)
        if (!manual && hash == settings.lastClipboardHash) return null
        // What just arrived from another device is not sent back, even when the system re-copies it without our mark.
        if (sync.justReceived(content.first, content.second)) {
            settings.lastClipboardHash = hash
            return if (manual) "다른 기기에서 방금 받은 항목이라 다시 보내지 않았습니다." else null
        }
        settings.lastClipboardHash = hash
        log("클립보드 자동 보내기: ${content.first} ${content.second.size / 1024} KB")
        return if (share(content.first, content.second)) "연결된 기기로 보내는 중입니다." else sendStatus.value
    }

    /** Queues a picked file; a large one is sent in parts from its temporary copy, which is deleted afterwards. */
    fun share(picked: Files.Picked): Boolean {
        val file = picked.file ?: return share(picked.mime, picked.data, fileName = picked.name)
        if (state.memberList.isEmpty()) { file.delete(); sendStatus.value = "연결된 기기가 없습니다."; return false }
        val clip = Clip(UUID.randomUUID().toString(), state.deviceId, state.displayName, Crypto.now(), picked.mime, ByteArray(0), picked.name ?: "파일", file)
        synchronized(this) { queued++ }
        outbox.trySend(clip)
        return true
    }

    /** Reads picked or shared files and queues them for every connected device. Returns a message for the user. */
    suspend fun shareFiles(uris: List<android.net.Uri>): String = kotlinx.coroutines.withContext(Dispatchers.IO) {
        if (state.memberList.isEmpty()) return@withContext "연결된 기기가 없습니다."
        val problems = mutableListOf<String>()
        var count = 0
        for (uri in uris) {
            try {
                val picked = Files.read(this@App, uri, Protocol.maxFileFor(state.currentGroup.server))
                if (share(picked)) count++ else problems += sendStatus.value
            } catch (e: Exception) { problems += e.message ?: "파일을 읽지 못했습니다." }
        }
        when {
            problems.isEmpty() -> "파일 ${count}개를 보내는 중입니다."
            count == 0 -> problems.distinct().joinToString("\n")
            else -> "${count}개는 보내는 중이고, 일부는 보내지 못했습니다.\n" + problems.distinct().joinToString("\n")
        }
    }

    /** True while a large file is being sent, so the screen can offer to cancel it. */
    val sendingLarge = MutableStateFlow(false)
    @Volatile private var cancelSend = false

    /** Stops the large file being sent and the one arriving now. Parts already uploaded expire on the server. */
    fun cancelTransfer() {
        if (sendingLarge.value) cancelSend = true
        sync.cancelReceiving()
    }

    private suspend fun sendLoop() {
        for (clip in outbox) {
            val waiting = synchronized(this) { queued } - 1
            val kind = if (clip.isFile) "파일" else if (clip.isImage) "이미지" else "텍스트"
            sendStatus.value = "$kind 보내는 중…" + if (waiting > 0) " (대기 ${waiting}개)" else ""
            var error: Exception? = null
            var cancelled = false
            if (clip.dataFile != null) { cancelSend = false; sendingLarge.value = true }
            for (attempt in 0 until 3) {
                try {
                    val file = clip.dataFile
                    if (file != null) sync.sendFile(file, clip.mime, clip.fileName!!, clip.id, cancelled = { cancelSend }) { part ->
                        if (!cancelSend) sendStatus.value = "큰 파일 보내는 중… ${if (settings.hideFiles) "" else clip.fileName + " "}($part)" + if (waiting > 0) " (대기 ${waiting}개)" else ""
                    } else sync.send(clip.mime, clip.data, clip.id, clip.fileName)
                    error = null; break
                } catch (_: TransferCancelled) {
                    cancelled = true; error = null; break
                } catch (e: Exception) {
                    error = e; log("보내기 실패: ${e.message}")
                    delay(2000L + attempt * 3000L)
                    if (clip.dataFile != null && cancelSend) { cancelled = true; error = null; break }
                }
            }
            if (clip.dataFile != null) sendingLarge.value = false
            synchronized(this) { queued-- }
            clip.dataFile?.delete()
            val time = SimpleDateFormat("HH:mm:ss", Locale.KOREA).format(Date())
            if (cancelled) log("큰 파일 보내기를 취소했습니다.")
            sendStatus.value = when {
                cancelled -> "파일 보내기를 취소했습니다" + if (settings.hideFiles) "." else ": ${clip.fileName}"
                error == null -> "$time ${kind}을(를) 보냈습니다."
                else -> "보내지 못했습니다: ${error.message}"
            }
        }
    }

    private fun defaultName(): String {
        val custom = try { SystemSettings.Global.getString(contentResolver, SystemSettings.Global.DEVICE_NAME) } catch (_: Exception) { null }
        return Crypto.cleanName(custom ?: Build.MODEL, "Android")
    }

    private suspend fun onReceived(clip: Clip, live: Boolean) {
        if (clip.isFile) {
            // Files are saved to Download/ClipBridge, never put on the clipboard; ones sent while this device was off are saved too.
            val saved = try { kotlinx.coroutines.withContext(Dispatchers.IO) { Files.save(this@App, clip) } } catch (e: Exception) { log("파일 저장 실패: ${e.message}"); return }
            log("파일 저장: ${saved.name}")
            receivedFiles.value++
            val time = SimpleDateFormat("HH:mm:ss", Locale.KOREA).format(Date())
            sendStatus.value = "$time 파일을 받았습니다" + if (settings.hideFiles) "." else ": ${saved.name}"
            if (settings.notifications) Notifications.fileReceived(this, clip.fromName, saved, settings.hideFiles)
            return
        }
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
        // A channel's badge setting cannot be changed once created, so the old one (which put a count
        // on the app icon for every received item) is replaced by a new channel without badges.
        nm.deleteNotificationChannel("received")
        nm.createNotificationChannel(NotificationChannel(CHANNEL_RECEIVED, "받은 항목", NotificationManager.IMPORTANCE_DEFAULT).apply {
            description = "다른 기기에서 텍스트나 이미지가 도착하면 알려 줍니다."
            setShowBadge(false)
        })
    }

    companion object {
        const val TAG = "ClipBridge"
        const val CHANNEL_SERVICE = "service"
        const val CHANNEL_RECEIVED = "received_quiet"
        lateinit var instance: App private set
        fun of(context: Context) = context.applicationContext as App
    }
}

class AppSettings(context: Context) {
    private val prefs = context.getSharedPreferences("settings", Context.MODE_PRIVATE)
    var backgroundReceive: Boolean
        get() = prefs.getBoolean("background", true)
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
    var autoScreenshots: Boolean
        get() = prefs.getBoolean("screenshots", false)
        set(v) = prefs.edit().putBoolean("screenshots", v).apply()
    var themeMode: String
        get() = prefs.getString("theme", "system") ?: "system"
        set(v) = prefs.edit().putString("theme", v).apply()
    var hidePreview: Boolean
        get() = prefs.getBoolean("hidePreview", false)
        set(v) = prefs.edit().putBoolean("hidePreview", v).apply()
    var hideFiles: Boolean
        get() = prefs.getBoolean("hideFiles", false)
        set(v) = prefs.edit().putBoolean("hideFiles", v).apply()
    /** Do not send what password managers and similar apps mark as sensitive. */
    var skipSensitive: Boolean
        get() = prefs.getBoolean("skipSensitive", true)
        set(v) = prefs.edit().putBoolean("skipSensitive", v).apply()
    /** The folder received files are saved to (a document tree URI), or null for Download/ClipBridge. */
    var saveTree: String?
        get() = prefs.getString("saveTree", null)
        set(v) = prefs.edit().putString("saveTree", v).apply()
    var historyTexts: Int
        get() = prefs.getInt("historyTexts", History.MAX_PER_KIND)
        set(v) = prefs.edit().putInt("historyTexts", v.coerceIn(0, History.MAX_PER_KIND)).apply()
    var historyImages: Int
        get() = prefs.getInt("historyImages", History.MAX_PER_KIND)
        set(v) = prefs.edit().putInt("historyImages", v.coerceIn(0, History.MAX_PER_KIND)).apply()
    var lastClipboardStamp: Long
        get() = prefs.getLong("lastClipStamp", 0L)
        set(v) = prefs.edit().putLong("lastClipStamp", v).apply()
    /** Hash of the last clipboard content sent automatically, so reopening the app does not send it again. */
    var lastClipboardHash: String?
        get() = prefs.getString("lastClip", null)
        set(v) = prefs.edit().putString("lastClip", v).apply()
    var skippedVersion: String?
        get() = prefs.getString("skipped", null)
        set(v) = prefs.edit().putString("skipped", v).apply()
}
