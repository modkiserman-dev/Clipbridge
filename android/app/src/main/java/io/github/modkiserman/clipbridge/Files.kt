package io.github.modkiserman.clipbridge

import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.provider.MediaStore
import android.provider.OpenableColumns
import androidx.core.content.FileProvider
import io.github.modkiserman.clipbridge.core.Clip
import io.github.modkiserman.clipbridge.core.NtfyRelay
import io.github.modkiserman.clipbridge.core.Protocol
import java.io.File
import java.io.IOException

/** Saves received files to Download/ClipBridge and reads files picked or shared for sending. */
object Files {
    const val FOLDER = "Download/ClipBridge"

    /** A received file, saved: where it is and how to open it. */
    data class Saved(val name: String, val uri: Uri, val mime: String)

    fun save(context: Context, clip: Clip): Saved {
        val name = Protocol.cleanFileName(clip.fileName)
        if (Build.VERSION.SDK_INT >= 29) {
            val resolver = context.contentResolver
            val values = ContentValues().apply {
                put(MediaStore.Downloads.DISPLAY_NAME, name)
                put(MediaStore.Downloads.MIME_TYPE, clip.mime)
                put(MediaStore.Downloads.RELATIVE_PATH, "$FOLDER/")
                put(MediaStore.Downloads.IS_PENDING, 1)
            }
            // MediaStore picks a free name ("report (1).pdf") when the file already exists.
            val uri = resolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values) ?: throw IOException("다운로드 폴더에 저장하지 못했습니다.")
            try {
                resolver.openOutputStream(uri)?.use { it.write(clip.data) } ?: throw IOException("파일을 쓰지 못했습니다.")
                resolver.update(uri, ContentValues().apply { put(MediaStore.Downloads.IS_PENDING, 0) }, null, null)
            } catch (e: Exception) {
                resolver.delete(uri, null, null)
                throw e
            }
            val saved = resolver.query(uri, arrayOf(MediaStore.Downloads.DISPLAY_NAME), null, null, null)?.use { if (it.moveToFirst()) it.getString(0) else null } ?: name
            return Saved(saved, uri, clip.mime)
        }
        // Android 9: the app's own Download folder (no storage permission needed), opened through the FileProvider.
        val dir = File(context.getExternalFilesDir(Environment.DIRECTORY_DOWNLOADS) ?: context.filesDir, "ClipBridge").apply { mkdirs() }
        val stem = name.substringBeforeLast('.', name)
        val ext = if (name.contains('.')) "." + name.substringAfterLast('.') else ""
        var file = File(dir, name)
        var n = 2
        while (file.exists()) file = File(dir, "$stem ($n)$ext").also { n++ }
        file.writeBytes(clip.data)
        return Saved(file.name, FileProvider.getUriForFile(context, context.packageName + ".files", file), clip.mime)
    }

    /** A file in Download/ClipBridge, for the received files list. */
    data class Received(val name: String, val uri: Uri, val mime: String, val size: Long, val time: Long)

    /** Files this app saved to Download/ClipBridge, newest first. */
    fun listReceived(context: Context, limit: Int = 200): List<Received> {
        val list = mutableListOf<Received>()
        if (Build.VERSION.SDK_INT >= 29) {
            val columns = arrayOf(MediaStore.Downloads._ID, MediaStore.Downloads.DISPLAY_NAME, MediaStore.Downloads.MIME_TYPE, MediaStore.Downloads.SIZE, MediaStore.Downloads.DATE_ADDED)
            // Without storage permission, MediaStore lists only the files this app saved itself.
            context.contentResolver.query(MediaStore.Downloads.EXTERNAL_CONTENT_URI, columns,
                MediaStore.Downloads.RELATIVE_PATH + " = ?", arrayOf("$FOLDER/"), MediaStore.Downloads.DATE_ADDED + " DESC")?.use {
                while (it.moveToNext() && list.size < limit) {
                    val uri = android.content.ContentUris.withAppendedId(MediaStore.Downloads.EXTERNAL_CONTENT_URI, it.getLong(0))
                    list += Received(it.getString(1) ?: "파일", uri, it.getString(2) ?: "application/octet-stream", it.getLong(3), it.getLong(4) * 1000)
                }
            }
            return list
        }
        val dir = File(context.getExternalFilesDir(Environment.DIRECTORY_DOWNLOADS) ?: context.filesDir, "ClipBridge")
        dir.listFiles()?.filter { it.isFile }?.sortedByDescending { it.lastModified() }?.take(limit)?.forEach { f ->
            val mime = android.webkit.MimeTypeMap.getSingleton().getMimeTypeFromExtension(f.extension.lowercase()) ?: "application/octet-stream"
            list += Received(f.name, FileProvider.getUriForFile(context, context.packageName + ".files", f), mime, f.length(), f.lastModified())
        }
        return list
    }

    fun openIntent(saved: Saved): Intent = Intent(Intent.ACTION_VIEW)
        .setDataAndType(saved.uri, saved.mime)
        .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK)

    /** Reads a picked or shared file. Throws with a readable message when it is empty or over the limit. */
    fun read(context: Context, uri: Uri): Triple<String, ByteArray, String> {
        val resolver = context.contentResolver
        var name: String? = null
        var size = -1L
        resolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE), null, null, null)?.use {
            if (it.moveToFirst()) {
                name = it.getString(0)
                if (!it.isNull(1)) size = it.getLong(1)
            }
        }
        val clean = Protocol.cleanFileName(name ?: uri.lastPathSegment)
        if (size > Protocol.MAX_DATA) throw IOException("$clean: ${"%.1f".format(size / 1048576.0)} MB라서 보낼 수 없습니다. 최대 14 MB입니다.")
        val data = resolver.openInputStream(uri)?.use {
            try { NtfyRelay.readLimited(it, Protocol.MAX_DATA.toLong()) } catch (e: Exception) { throw IOException("$clean: 14 MB보다 커서 보낼 수 없습니다.") }
        } ?: throw IOException("$clean: 파일을 읽지 못했습니다.")
        if (data.isEmpty()) throw IOException("$clean: 빈 파일입니다.")
        return Triple(Protocol.cleanMime(resolver.getType(uri)), data, clean)
    }
}
