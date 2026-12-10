package io.github.modkiserman.clipbridge.core

import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.security.MessageDigest

enum class HistoryKind { Text, Image }

data class HistoryItem(val id: String, val kind: HistoryKind, val time: Long, val origin: String, val text: String?, val file: String?, val pinned: Boolean = false)

/** Keeps the latest texts and images (up to 50 each; pinned items are kept in addition). */
class History(private val dir: File) {
    companion object {
        const val MAX_PER_KIND = 50
        const val MAX_TEXT = 1_000_000
    }

    private val lock = Any()
    private val index = File(dir, "index.json")
    private var items = mutableListOf<HistoryItem>()
    private val listeners = mutableListOf<() -> Unit>()
    /** How many unpinned items of each kind to keep (0 to 50). */
    var limit: (HistoryKind) -> Int = { MAX_PER_KIND }

    init {
        dir.mkdirs()
        try {
            if (index.exists()) {
                val a = JSONArray(index.readText())
                for (i in 0 until a.length()) {
                    val o = a.getJSONObject(i)
                    items.add(HistoryItem(o.getString("id"), HistoryKind.valueOf(o.getString("kind")), o.getLong("time"), o.optString("origin"),
                        if (o.has("text")) o.getString("text") else null, if (o.has("file")) o.getString("file") else null, o.optBoolean("pinned")))
                }
            }
        } catch (_: Exception) { items = mutableListOf() }
        items.removeAll { it.kind == HistoryKind.Image && (it.file == null || !File(dir, it.file).exists()) }
    }

    fun addListener(l: () -> Unit) = synchronized(lock) { listeners.add(l) }
    fun removeListener(l: () -> Unit) = synchronized(lock) { listeners.remove(l) }
    private fun changed() = synchronized(lock) { listeners.toList() }.forEach { it() }

    fun items(kind: HistoryKind): List<HistoryItem> = synchronized(lock) {
        items.filter { it.kind == kind }.sortedWith(compareByDescending<HistoryItem> { it.pinned }.thenByDescending { it.time })
    }

    fun latest(): HistoryItem? = synchronized(lock) { items.maxByOrNull { it.time } }

    fun file(item: HistoryItem) = File(dir, item.file!!)

    fun mime(item: HistoryItem) = if (item.file?.endsWith(".jpg") == true) "image/jpeg" else "image/png"

    fun add(clip: Clip, origin: String = clip.fromName): HistoryItem? {
        val item: HistoryItem
        synchronized(lock) {
            val time = maxOf(Crypto.now(), (items.maxOfOrNull { it.time } ?: 0) + 1)
            if (!clip.isImage) {
                val text = clip.text()
                if (limit(HistoryKind.Text) <= 0) return null
                if (text.isBlank() || text.length > MAX_TEXT) return null
                val same = items.firstOrNull { it.kind == HistoryKind.Text && it.text == text }
                if (same != null) items.remove(same)
                item = HistoryItem(clip.id, HistoryKind.Text, time, origin, text, null, same?.pinned ?: false)
            } else {
                if (limit(HistoryKind.Image) <= 0) return null
                val name = MessageDigest.getInstance("SHA-256").digest(clip.data).joinToString("") { "%02x".format(it) }.take(32) + (if (clip.mime == "image/jpeg") ".jpg" else ".png")
                val same = items.firstOrNull { it.kind == HistoryKind.Image && it.file == name }
                if (same != null) items.remove(same) else File(dir, name).writeBytes(clip.data)
                item = HistoryItem(clip.id, HistoryKind.Image, time, origin, null, name, same?.pinned ?: false)
            }
            items.add(item)
            trim(item.kind)
            save()
        }
        changed()
        return item
    }

    private fun trim(kind: HistoryKind) {
        items.filter { it.kind == kind && !it.pinned }.sortedByDescending { it.time }.drop(limit(kind).coerceIn(0, MAX_PER_KIND)).forEach { delete(it) }
    }

    private fun delete(item: HistoryItem) {
        items.remove(item)
        if (item.file != null && items.none { it.file == item.file }) File(dir, item.file).delete()
    }

    fun remove(id: String) {
        synchronized(lock) { items.firstOrNull { it.id == id }?.let { delete(it); save() } ?: return }
        changed()
    }

    fun togglePin(id: String) {
        synchronized(lock) {
            val at = items.indexOfFirst { it.id == id }
            if (at < 0) return
            items[at] = items[at].copy(pinned = !items[at].pinned)
            trim(items[at].kind)
            save()
        }
        changed()
    }

    /** Applies a lowered limit right away. */
    fun enforce() {
        synchronized(lock) { trim(HistoryKind.Text); trim(HistoryKind.Image); save() }
        changed()
    }

    fun clear(kind: HistoryKind) {
        synchronized(lock) { items.filter { it.kind == kind && !it.pinned }.forEach { delete(it) }; save() }
        changed()
    }

    private fun save() {
        val a = JSONArray()
        for (i in items) {
            val o = JSONObject().put("id", i.id).put("kind", i.kind.name).put("time", i.time).put("origin", i.origin).put("pinned", i.pinned)
            i.text?.let { o.put("text", it) }
            i.file?.let { o.put("file", it) }
            a.put(o)
        }
        val temp = File(dir, "index.json.tmp")
        temp.writeText(a.toString())
        if (!temp.renameTo(index)) { index.delete(); temp.renameTo(index) }
    }
}
