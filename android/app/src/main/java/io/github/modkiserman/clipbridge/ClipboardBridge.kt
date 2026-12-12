package io.github.modkiserman.clipbridge

import android.content.ClipData
import android.content.ClipDescription
import android.content.ClipboardManager
import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.net.Uri
import android.os.Build
import android.os.PersistableBundle
import androidx.core.content.FileProvider
import io.github.modkiserman.clipbridge.core.Clip
import io.github.modkiserman.clipbridge.core.HistoryItem
import io.github.modkiserman.clipbridge.core.HistoryKind
import io.github.modkiserman.clipbridge.core.NtfyRelay
import io.github.modkiserman.clipbridge.core.Protocol
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.IOException

/** Reads and writes the Android clipboard (text and PNG images via a FileProvider URI). */
class ClipboardBridge(private val context: Context) {
    private val manager get() = context.getSystemService(ClipboardManager::class.java)
    private val authority = context.packageName + ".files"

    private fun uriFor(file: File): Uri = FileProvider.getUriForFile(context, authority, file)

    /** Puts a received clip on the clipboard. Images use the history file when there is one, otherwise a cache copy. */
    suspend fun write(clip: Clip, item: HistoryItem?) = withContext(Dispatchers.IO) {
        if (clip.isImage) {
            val file = if (item?.file != null) App.of(context).history.file(item) else cacheFile(clip.id + if (clip.mime == "image/jpeg") ".jpg" else ".png", clip.data)
            setImage(file)
        } else setText(clip.text())
    }

    suspend fun copy(item: HistoryItem) = withContext(Dispatchers.IO) {
        if (item.kind == HistoryKind.Image) setImage(App.of(context).history.file(item)) else setText(item.text ?: "")
    }

    private fun cacheFile(name: String, data: ByteArray): File {
        val dir = File(context.cacheDir, "clips").apply { mkdirs() }
        dir.listFiles()?.filter { it.lastModified() < System.currentTimeMillis() - 86_400_000 }?.forEach { it.delete() }
        return File(dir, name).apply { writeBytes(data) }
    }

    private fun setText(text: String) {
        val clip = ClipData.newPlainText("ClipBridge", text)
        mark(clip)
        withMain { manager.setPrimaryClip(clip) }
    }

    private fun setImage(file: File) {
        val clip = ClipData.newUri(context.contentResolver, "ClipBridge 이미지", uriFor(file))
        mark(clip)
        withMain { manager.setPrimaryClip(clip) }
    }

    /** Hide our own copies from the system "copied" preview text on Android 13+, and from our own auto-send. */
    private fun mark(clip: ClipData) {
        clip.description.extras = PersistableBundle().apply {
            putBoolean(OWN_KEY, true)
            if (Build.VERSION.SDK_INT >= 33) putBoolean(ClipDescription.EXTRA_IS_SENSITIVE, false)
        }
    }

    private fun withMain(block: () -> Unit) {
        val main = android.os.Handler(android.os.Looper.getMainLooper())
        if (android.os.Looper.myLooper() == android.os.Looper.getMainLooper()) block() else main.post(block)
    }

    /** When the current clipboard content was copied (0 if unknown). Reading this does not show Android's "pasted" notice. */
    fun timestamp(): Long = try { manager.primaryClipDescription?.timestamp ?: 0L } catch (_: Exception) { 0L }

    fun addListener(listener: ClipboardManager.OnPrimaryClipChangedListener) = manager.addPrimaryClipChangedListener(listener)
    fun removeListener(listener: ClipboardManager.OnPrimaryClipChangedListener) = manager.removePrimaryClipChangedListener(listener)

    /** True when the clipboard currently holds something ClipBridge put there itself. */
    fun holdsOwn(): Boolean = try { manager.primaryClipDescription?.extras?.getBoolean(OWN_KEY) == true } catch (_: Exception) { false }

    /**
     * True when the app that copied marked the content as sensitive, as password managers do
     * (ClipDescription.EXTRA_IS_SENSITIVE; Android itself then hides it in the copy preview).
     */
    fun isSensitive(): Boolean = try { manager.primaryClipDescription?.extras?.getBoolean("android.content.extra.IS_SENSITIVE") == true } catch (_: Exception) { false }

    /** Reads the current clipboard. Only works while one of our activities has focus (Android 10+). */
    suspend fun read(): Pair<String, ByteArray>? = withContext(Dispatchers.IO) {
        val clip = manager.primaryClip ?: return@withContext null
        if (clip.itemCount == 0) return@withContext null
        val item = clip.getItemAt(0)
        item.uri?.let { uri ->
            val type = context.contentResolver.getType(uri)
            if (type != null && type.startsWith("image/")) return@withContext readImage(uri)
        }
        val text = item.coerceToText(context)?.toString()
        if (text.isNullOrEmpty()) null else "text/plain" to text.toByteArray()
    }

    /** Reads an image as it is when it is a PNG or JPEG (no re-encoding, so it stays small); other formats become PNG. */
    fun readImage(uri: Uri): Pair<String, ByteArray> {
        val bytes = context.contentResolver.openInputStream(uri)?.let { NtfyRelay.readLimited(it, Protocol.MAX_DATA.toLong()) }
            ?: throw IOException("이미지를 읽지 못했습니다.")
        Protocol.imageMime(bytes)?.let { return it to bytes }
        return "image/png" to toPng(bytes)
    }

    companion object {
        const val OWN_KEY = "io.github.modkiserman.clipbridge.own"

        fun toPng(bytes: ByteArray): ByteArray {
            val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
            BitmapFactory.decodeByteArray(bytes, 0, bytes.size, bounds)
            if (bounds.outWidth <= 0 || bounds.outHeight <= 0) throw IOException("지원하지 않는 이미지입니다.")
            if (bounds.outWidth.toLong() * bounds.outHeight > Protocol.MAX_PIXELS) throw IOException("이미지 해상도가 너무 큽니다.")
            if (bytes.size > 8 && bytes[0] == 137.toByte() && bytes[1] == 80.toByte() && bytes[2] == 78.toByte()) return bytes
            val bitmap = BitmapFactory.decodeByteArray(bytes, 0, bytes.size) ?: throw IOException("이미지를 읽지 못했습니다.")
            try {
                val out = ByteArrayOutputStream()
                if (!bitmap.compress(Bitmap.CompressFormat.PNG, 100, out)) throw IOException("이미지를 변환하지 못했습니다.")
                if (out.size() > Protocol.MAX_DATA) throw IOException("이미지가 너무 큽니다. 최대 14 MiB입니다.")
                return out.toByteArray()
            } finally { bitmap.recycle() }
        }

        /** Downscaled bitmap for previews. */
        fun thumbnail(file: File, max: Int): Bitmap? = try {
            val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
            BitmapFactory.decodeFile(file.path, bounds)
            var sample = 1
            while (maxOf(bounds.outWidth, bounds.outHeight) / (sample * 2) >= max) sample *= 2
            BitmapFactory.decodeFile(file.path, BitmapFactory.Options().apply { inSampleSize = sample })
        } catch (_: Exception) { null }
    }
}
