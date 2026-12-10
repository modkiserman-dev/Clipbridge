package io.github.modkiserman.clipbridge

import android.Manifest
import android.content.ContentUris
import android.content.Context
import android.content.pm.PackageManager
import android.database.ContentObserver
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.provider.MediaStore
import io.github.modkiserman.clipbridge.core.NtfyRelay
import io.github.modkiserman.clipbridge.core.Protocol
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import java.util.concurrent.atomic.AtomicBoolean

/** Watches the photo library and sends each new screenshot to the group as soon as it is saved. */
class ScreenshotWatcher(private val app: App) {
    private val resolver = app.contentResolver
    private val pending = AtomicBoolean(false)
    private val lock = Mutex()
    private val handled = LinkedHashSet<Long>()
    private var baseline = Long.MAX_VALUE
    private var running = false
    private val observer = object : ContentObserver(Handler(Looper.getMainLooper())) {
        override fun onChange(selfChange: Boolean) = schedule()
    }

    fun start() {
        if (running || !allowed(app)) return
        running = true
        app.scope.launch(Dispatchers.IO) {
            lock.withLock { baseline = newestId() }
            resolver.registerContentObserver(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, true, observer)
            app.log("스크린샷 자동 보내기 시작")
        }
    }

    fun stop() {
        if (!running) return
        running = false
        try { resolver.unregisterContentObserver(observer) } catch (_: Exception) { }
    }

    private fun schedule() {
        if (!running || pending.getAndSet(true)) return
        app.scope.launch(Dispatchers.IO) {
            delay(800) // Let the screenshot finish writing.
            pending.set(false)
            try { check() } catch (e: Exception) { app.log("스크린샷 확인 실패: ${e.message}") }
        }
    }

    private fun newestId(): Long =
        resolver.query(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, arrayOf(MediaStore.Images.Media._ID), null, null, MediaStore.Images.Media._ID + " DESC")?.use {
            if (it.moveToFirst()) it.getLong(0) else 0L
        } ?: 0L

    private suspend fun check() = lock.withLock {
        if (!app.settings.autoScreenshots || !allowed(app)) return@withLock
        val path = if (Build.VERSION.SDK_INT >= 29) MediaStore.Images.Media.RELATIVE_PATH else @Suppress("DEPRECATION") MediaStore.Images.Media.DATA
        var selection = MediaStore.Images.Media._ID + " > ?"
        if (Build.VERSION.SDK_INT >= 29) selection += " AND " + MediaStore.Images.Media.IS_PENDING + " = 0"
        val rows = mutableListOf<Triple<Long, String, String>>()
        resolver.query(
            MediaStore.Images.Media.EXTERNAL_CONTENT_URI,
            arrayOf(MediaStore.Images.Media._ID, MediaStore.Images.Media.DISPLAY_NAME, path),
            selection, arrayOf(baseline.toString()), MediaStore.Images.Media._ID + " ASC",
        )?.use { c -> while (c.moveToNext()) rows.add(Triple(c.getLong(0), c.getString(1) ?: "", c.getString(2) ?: "")) }
        for ((id, name, folder) in rows) {
            if (!handled.add(id)) continue
            if (handled.size > 200) handled.remove(handled.first())
            if (!folder.contains("screenshot", ignoreCase = true) && !name.startsWith("screenshot", ignoreCase = true)) continue
            val uri = ContentUris.withAppendedId(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, id)
            var bytes: ByteArray? = null
            for (attempt in 0 until 3) {
                bytes = try { resolver.openInputStream(uri)?.use { NtfyRelay.readLimited(it, Protocol.MAX_DATA.toLong()) } } catch (_: Exception) { null }
                if (bytes != null && bytes.isNotEmpty()) break
                delay(700)
            }
            val data = bytes ?: continue
            val detected = Protocol.imageMime(data)
            val (mime, content) = if (detected != null) detected to data else try { "image/png" to ClipboardBridge.toPng(data) } catch (_: Exception) { continue }
            app.log("새 스크린샷: $name ${content.size / 1024} KB")
            app.share(mime, content, "이 기기 스크린샷")
        }
    }

    companion object {
        val permission: String get() = if (Build.VERSION.SDK_INT >= 33) Manifest.permission.READ_MEDIA_IMAGES else Manifest.permission.READ_EXTERNAL_STORAGE
        fun allowed(context: Context) = context.checkSelfPermission(permission) == PackageManager.PERMISSION_GRANTED
    }
}
