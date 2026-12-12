package io.github.modkiserman.clipbridge

import android.app.DownloadManager
import android.content.ActivityNotFoundException
import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.provider.DocumentsContract
import android.provider.MediaStore
import android.provider.OpenableColumns
import androidx.core.content.FileProvider
import io.github.modkiserman.clipbridge.core.Clip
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
        val tree = folderTree(context)
        if (tree != null) {
            // The folder chosen in the settings. If it is gone or no longer allowed, the default folder is used.
            try { return saveToTree(context, tree, name, clip) } catch (e: Exception) { App.of(context).log("선택한 폴더에 저장하지 못해 기본 폴더에 저장합니다: ${e.message}") }
        }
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
                resolver.openOutputStream(uri)?.use { out -> write(clip, out) } ?: throw IOException("파일을 쓰지 못했습니다.")
                resolver.update(uri, ContentValues().apply { put(MediaStore.Downloads.IS_PENDING, 0) }, null, null)
            } catch (e: Exception) {
                resolver.delete(uri, null, null)
                throw e
            }
            clip.dataFile?.delete()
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
        file.outputStream().use { write(clip, it) }
        clip.dataFile?.delete()
        return Saved(file.name, FileProvider.getUriForFile(context, context.packageName + ".files", file), clip.mime)
    }

    /** The folder chosen in the settings (a document tree this app may write to), or null for Download/ClipBridge. */
    fun folderTree(context: Context): Uri? = App.of(context).settings.saveTree?.let(Uri::parse)

    private fun treeFolder(tree: Uri): Uri = DocumentsContract.buildDocumentUriUsingTree(tree, DocumentsContract.getTreeDocumentId(tree))

    /** A readable name for the save folder, for the settings screen. */
    fun folderLabel(context: Context): String {
        val tree = folderTree(context) ?: return "다운로드/ClipBridge (기본)"
        val id = try { DocumentsContract.getTreeDocumentId(tree) } catch (_: Exception) { return tree.toString() }
        val volume = id.substringBefore(':')
        val path = id.substringAfter(':', "")
        return (if (volume == "primary") "내장 저장공간" else "SD 카드") + if (path.isEmpty()) "" else "/$path"
    }

    private fun saveToTree(context: Context, tree: Uri, name: String, clip: Clip): Saved {
        val resolver = context.contentResolver
        // The type is taken from the name's extension, so the storage does not add a second one ("a.csv.txt").
        val type = android.webkit.MimeTypeMap.getSingleton().getMimeTypeFromExtension(name.substringAfterLast('.', "").lowercase()) ?: "application/octet-stream"
        val uri = DocumentsContract.createDocument(resolver, treeFolder(tree), type, name) ?: throw IOException("파일을 만들지 못했습니다.")
        try {
            resolver.openOutputStream(uri)?.use { out -> write(clip, out) } ?: throw IOException("파일을 쓰지 못했습니다.")
        } catch (e: Exception) {
            try { DocumentsContract.deleteDocument(resolver, uri) } catch (_: Exception) { }
            throw e
        }
        clip.dataFile?.delete()
        val saved = resolver.query(uri, arrayOf(DocumentsContract.Document.COLUMN_DISPLAY_NAME), null, null, null)?.use { if (it.moveToFirst()) it.getString(0) else null } ?: name
        return Saved(saved, uri, clip.mime)
    }

    /** Writes a received file's content: from memory, or streamed from the temporary file a large file was put together in. */
    private fun write(clip: Clip, out: java.io.OutputStream) {
        val source = clip.dataFile
        if (source == null) out.write(clip.data) else source.inputStream().use { it.copyTo(out, 1 shl 16) }
    }

    /** A file in Download/ClipBridge, for the received files list. */
    data class Received(val name: String, val uri: Uri, val mime: String, val size: Long, val time: Long)

    /** Files this app saved to Download/ClipBridge, newest first. */
    fun listReceived(context: Context, limit: Int = 200): List<Received> {
        val list = mutableListOf<Received>()
        val tree = folderTree(context)
        if (tree != null) {
            // Everything in the chosen folder (not only what ClipBridge saved), newest first.
            val id = DocumentsContract.getTreeDocumentId(tree)
            val columns = arrayOf(DocumentsContract.Document.COLUMN_DOCUMENT_ID, DocumentsContract.Document.COLUMN_DISPLAY_NAME,
                DocumentsContract.Document.COLUMN_MIME_TYPE, DocumentsContract.Document.COLUMN_SIZE, DocumentsContract.Document.COLUMN_LAST_MODIFIED)
            context.contentResolver.query(DocumentsContract.buildChildDocumentsUriUsingTree(tree, id), columns, null, null, null)?.use {
                while (it.moveToNext()) {
                    val mime = it.getString(2) ?: "application/octet-stream"
                    val name = it.getString(1) ?: continue
                    if (mime == DocumentsContract.Document.MIME_TYPE_DIR || name.startsWith(".")) continue
                    list += Received(name, DocumentsContract.buildDocumentUriUsingTree(tree, it.getString(0)), mime, it.getLong(3), it.getLong(4))
                }
            }
            return list.sortedByDescending { it.time }.take(limit)
        }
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

    /**
     * Opens Download/ClipBridge in the system file manager (Download when nothing was received yet). Where the file
     * manager cannot open a folder directly, opens the system Downloads screen. Returns false when nothing opened.
     */
    fun openFolder(context: Context, hasFiles: Boolean): Boolean {
        val intents = mutableListOf<Intent>()
        val tree = folderTree(context)
        if (tree != null) {
            val folder = DocumentsContract.buildDocumentUri(tree.authority, DocumentsContract.getTreeDocumentId(tree))
            intents += Intent(Intent.ACTION_VIEW).setDataAndType(folder, DocumentsContract.Document.MIME_TYPE_DIR)
        } else if (Build.VERSION.SDK_INT >= 29) {
            val folder = DocumentsContract.buildDocumentUri("com.android.externalstorage.documents", "primary:" + if (hasFiles) FOLDER else "Download")
            intents += Intent(Intent.ACTION_VIEW).setDataAndType(folder, DocumentsContract.Document.MIME_TYPE_DIR)
        }
        intents += Intent(DownloadManager.ACTION_VIEW_DOWNLOADS)
        for (intent in intents) {
            try { context.startActivity(intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)); return true }
            catch (_: ActivityNotFoundException) { } catch (_: SecurityException) { }
        }
        return false
    }

    private val thumbnails = object : android.util.LruCache<String, android.graphics.Bitmap>(16 * 1024 * 1024) {
        override fun sizeOf(key: String, value: android.graphics.Bitmap) = value.byteCount
    }

    /** A preview of a received file like the file manager's: photo, video frame or first PDF page, at most [px] pixels on its longer side. */
    fun thumbnail(context: Context, file: Received, px: Int): android.graphics.Bitmap? {
        val key = "${file.uri}|${file.time}|${file.size}|$px"
        thumbnails.get(key)?.let { return it }
        val bitmap = try {
            when {
                file.mime.startsWith("image/") -> android.graphics.ImageDecoder.decodeBitmap(android.graphics.ImageDecoder.createSource(context.contentResolver, file.uri)) { decoder, info, _ ->
                    val scale = px.toFloat() / maxOf(info.size.width, info.size.height)
                    if (scale < 1f) decoder.setTargetSize(maxOf(1, (info.size.width * scale).toInt()), maxOf(1, (info.size.height * scale).toInt()))
                    decoder.allocator = android.graphics.ImageDecoder.ALLOCATOR_SOFTWARE
                }
                file.mime.startsWith("video/") -> {
                    val retriever = android.media.MediaMetadataRetriever()
                    try {
                        retriever.setDataSource(context, file.uri)
                        retriever.getScaledFrameAtTime(-1, android.media.MediaMetadataRetriever.OPTION_CLOSEST_SYNC, px, px)
                    } finally { retriever.release() }
                }
                file.mime == "application/pdf" -> context.contentResolver.openFileDescriptor(file.uri, "r")?.use { fd ->
                    val renderer = android.graphics.pdf.PdfRenderer(fd)
                    try {
                        val page = renderer.openPage(0)
                        try {
                            val scale = px.toFloat() / maxOf(page.width, page.height)
                            val bitmap = android.graphics.Bitmap.createBitmap(maxOf(1, (page.width * scale).toInt()), maxOf(1, (page.height * scale).toInt()), android.graphics.Bitmap.Config.ARGB_8888)
                            bitmap.eraseColor(android.graphics.Color.WHITE) // PDF pages are drawn on a transparent background.
                            page.render(bitmap, null, null, android.graphics.pdf.PdfRenderer.Page.RENDER_MODE_FOR_DISPLAY)
                            bitmap
                        } finally { page.close() }
                    } finally { renderer.close() }
                }
                else -> null
            }
        } catch (_: Throwable) { null } ?: return null
        thumbnails.put(key, bitmap)
        return bitmap
    }

    fun openIntent(saved: Saved): Intent = Intent(Intent.ACTION_VIEW)
        .setDataAndType(saved.uri, saved.mime)
        .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK)

    /** A picked or shared file, read for sending: small ones in [data], large ones copied to [file] in the cache folder. */
    class Picked(val mime: String, val data: ByteArray, val name: String?, val file: File? = null)

    fun megabytes(size: Long) = "%.1f".format(size / 1048576.0)

    /**
     * Reads a picked or shared file. Up to [Protocol.MAX_DATA] it is read into memory; larger ones, up to [max],
     * are copied to a temporary file so they are never held whole in memory. Throws with a readable message when
     * it is empty or over the limit.
     */
    fun read(context: Context, uri: Uri, max: Long = Protocol.MAX_DATA.toLong()): Picked {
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
        fun tooBig(): IOException = IOException("$clean: ${if (size > 0) megabytes(size) + " MB라서 " else ""}보낼 수 없습니다. 최대 ${max / 1048576} MB입니다." +
            if (max <= Protocol.MAX_DATA) " 설정의 개인 중계 서버를 쓰면 500 MB까지 보낼 수 있습니다." else "")
        if (size > max) throw tooBig()
        val mime = Protocol.cleanMime(resolver.getType(uri))
        val input = resolver.openInputStream(uri) ?: throw IOException("$clean: 파일을 읽지 못했습니다.")
        return input.use { stream ->
            // Read up to the in-memory limit; if the file goes on, it is a large file and the rest goes to a temporary file.
            val head = ByteArray(Protocol.MAX_DATA + 1)
            var n = 0
            while (n < head.size) { val r = stream.read(head, n, head.size - n); if (r < 0) break; n += r }
            if (n == 0) throw IOException("$clean: 빈 파일입니다.")
            if (n <= Protocol.MAX_DATA) return Picked(mime, head.copyOf(n), clean)
            if (max <= Protocol.MAX_DATA) throw tooBig()
            val dir = File(context.cacheDir, "outgoing").apply { mkdirs() }
            val temp = File.createTempFile("send", ".tmp", dir)
            try {
                var total = n.toLong()
                temp.outputStream().use { out ->
                    out.write(head, 0, n)
                    val buffer = ByteArray(1 shl 16)
                    while (true) {
                        val r = stream.read(buffer)
                        if (r < 0) break
                        total += r
                        if (total > max) throw tooBig()
                        out.write(buffer, 0, r)
                    }
                }
                return Picked(mime, ByteArray(0), clean, temp)
            } catch (e: Exception) {
                temp.delete()
                throw e
            }
        }
    }

    /** Removes temporary copies left by sends that were cut off. */
    fun cleanOutgoing(context: Context) {
        try { File(context.cacheDir, "outgoing").listFiles()?.forEach { it.delete() } } catch (_: Exception) { }
    }
}
