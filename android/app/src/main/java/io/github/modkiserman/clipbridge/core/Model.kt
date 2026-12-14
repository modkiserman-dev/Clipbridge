package io.github.modkiserman.clipbridge.core

import org.json.JSONArray
import org.json.JSONObject

/** Group membership secret. Everything else is derived from [root]. */
data class Group(val server: String, val root: String) {
    val topic: String get() = "cb1-" + Crypto.b64(Crypto.hkdf(Crypto.fromB64(root), "ClipBridge/v1/topic").copyOf(24))
    val encKey: ByteArray get() = Crypto.hkdf(Crypto.fromB64(root), "ClipBridge/v1/enc")

    fun toJson(): JSONObject = JSONObject().put("v", 1).put("server", server).put("root", root)

    fun validate(): Group {
        require(Crypto.fromB64(root).size == 32) { "그룹 정보가 올바르지 않습니다." }
        checkServer(server)
        return this
    }

    companion object {
        const val DEFAULT_SERVER = "https://ntfy.sh"
        fun create(server: String = DEFAULT_SERVER) = Group(server, Crypto.b64(Crypto.random(32)))
        fun fromJson(o: JSONObject): Group {
            require(o.optInt("v") == 1) { "지원하지 않는 그룹 형식입니다." }
            return Group(o.getString("server"), o.getString("root")).validate()
        }

        fun checkServer(input: String): String {
            val uri = java.net.URI(input.trim().trimEnd('/'))
            require(uri.scheme == "https" && uri.host != null && uri.userInfo == null && uri.query == null && uri.fragment == null && (uri.path.isNullOrEmpty() || uri.path == "/")) {
                "서버 주소는 https://로 시작하는 주소여야 합니다."
            }
            return "https://" + uri.host + if (uri.port != -1 && uri.port != 443) ":" + uri.port else ""
        }
    }
}

/** A message on the group or pairing topic (camelCase JSON, unused fields omitted). */
data class Message(
    val type: String,
    val id: String? = null,
    val from: String? = null,
    val name: String? = null,
    val platform: String? = null,
    val pub: String? = null,
    val time: Long = 0,
    val mime: String? = null,
    val size: Long = 0,
    val sha: String? = null,
    val text: String? = null,
    val blob: Boolean? = null,
    val eph: String? = null,
    val keys: Map<String, String>? = null,
    val removed: List<String>? = null,
    val nonce: String? = null,
    val box: String? = null,
    /** On a hello: asks the others to answer with their own hello, so they show as online right away. */
    val ask: Boolean? = null,
    /** On a clip: the file name when the clip is a file (PDF and so on) rather than clipboard content. */
    val file: String? = null,
    /** On a large file's clip and on each of its "part" messages: how many parts the file was split into. */
    val parts: Int? = null,
    /** On a "part" message: which part (0-based) its attachment holds. */
    val part: Int? = null,
    /** On a clip: the device ids it is meant for. Missing means every device in the group. */
    val to: List<String>? = null,
) {
    fun toJson(): JSONObject {
        val o = JSONObject().put("type", type)
        id?.let { o.put("id", it) }
        from?.let { o.put("from", it) }
        name?.let { o.put("name", it) }
        platform?.let { o.put("platform", it) }
        pub?.let { o.put("pub", it) }
        o.put("time", time)
        mime?.let { o.put("mime", it) }
        o.put("size", size)
        sha?.let { o.put("sha", it) }
        text?.let { o.put("text", it) }
        blob?.let { o.put("blob", it) }
        eph?.let { o.put("eph", it) }
        keys?.let { k -> o.put("keys", JSONObject().also { j -> k.forEach { (a, b) -> j.put(a, b) } }) }
        removed?.let { r -> o.put("removed", JSONArray().also { a -> r.forEach { a.put(it) } }) }
        nonce?.let { o.put("nonce", it) }
        box?.let { o.put("box", it) }
        ask?.let { o.put("ask", it) }
        file?.let { o.put("file", it) }
        parts?.let { o.put("parts", it) }
        part?.let { o.put("part", it) }
        to?.let { r -> o.put("to", JSONArray().also { a -> r.forEach { a.put(it) } }) }
        return o
    }

    companion object {
        private fun JSONObject.str(key: String): String? = if (has(key) && !isNull(key)) getString(key) else null

        fun fromJson(o: JSONObject) = Message(
            type = o.optString("type"),
            id = o.str("id"), from = o.str("from"), name = o.str("name"), platform = o.str("platform"), pub = o.str("pub"),
            time = o.optLong("time"), mime = o.str("mime"), size = o.optLong("size"), sha = o.str("sha"), text = o.str("text"),
            blob = if (o.has("blob") && !o.isNull("blob")) o.getBoolean("blob") else null,
            eph = o.str("eph"),
            keys = o.optJSONObject("keys")?.let { k -> k.keys().asSequence().associateWith { k.getString(it) } },
            removed = o.optJSONArray("removed")?.let { a -> (0 until a.length()).map { a.getString(it) } },
            nonce = o.str("nonce"), box = o.str("box"),
            ask = if (o.has("ask") && !o.isNull("ask")) o.getBoolean("ask") else null,
            file = o.str("file"),
            parts = if (o.has("parts") && !o.isNull("parts")) o.getInt("parts") else null,
            part = if (o.has("part") && !o.isNull("part")) o.getInt("part") else null,
            to = o.optJSONArray("to")?.let { a -> (0 until a.length()).map { a.getString(it) } },
        )
    }
}

object Protocol {
    const val MAX_DATA = 14 * 1024 * 1024
    const val MAX_INLINE_TEXT = 2048
    const val MAX_PIXELS = 50_000_000L
    const val MSG_AAD = "ClipBridge/v1/msg"
    const val PAIR_AAD = "ClipBridge/v1/pair"
    fun blobAad(id: String) = "ClipBridge/v1/blob:$id"
    /** Files larger than [MAX_DATA] travel in parts of this size, each a separate encrypted attachment. */
    const val PART_SIZE = 8 * 1024 * 1024
    /** Largest file on a private relay server. On the public ntfy.sh, files stay within [MAX_DATA]. */
    const val MAX_FILE = 500L * 1024 * 1024
    fun maxFileFor(server: String): Long = if (server.trimEnd('/').equals(Group.DEFAULT_SERVER, ignoreCase = true)) MAX_DATA.toLong() else MAX_FILE
    fun partCount(size: Long): Int = ((size + PART_SIZE - 1) / PART_SIZE).toInt()
    fun partAad(id: String, part: Int) = "ClipBridge/v1/part:$id:$part"

    fun encode(m: Message, key: ByteArray, aad: String): String = Crypto.b64(Crypto.seal(key, m.toJson().toString().toByteArray(), aad))

    fun decode(text: String, key: ByteArray, aad: String): Message {
        require(text.length <= 8192) { "메시지가 너무 큽니다." }
        return Message.fromJson(JSONObject(String(Crypto.open(key, Crypto.fromB64(text.trim()), aad), Charsets.UTF_8)))
    }

    /** Checks clip content before it is shown or put on the clipboard. Files (with a name) may have any type. */
    fun validateContent(mime: String, raw: ByteArray, fileName: String? = null) {
        require(raw.isNotEmpty() && raw.size <= MAX_DATA) { "크기가 올바르지 않습니다. 최대 14 MiB입니다." }
        if (fileName != null) {
            require(cleanFileName(fileName) == fileName && cleanMime(mime) == mime) { "파일 이름이나 형식이 올바르지 않습니다." }
            return
        }
        val (w, h) = when (mime) {
            "text/plain" -> { Charsets.UTF_8.newDecoder().decode(java.nio.ByteBuffer.wrap(raw)); return }
            "image/png" -> pngSize(raw)
            "image/jpeg" -> jpegSize(raw)
            else -> throw IllegalArgumentException("PNG·JPEG 이미지와 텍스트만 지원합니다.")
        }
        require(w > 0 && h > 0 && w.toLong() * h <= MAX_PIXELS) { "이미지 해상도가 너무 큽니다." }
    }

    fun isImage(mime: String) = mime == "image/png" || mime == "image/jpeg"

    /** A safe file name: no folders, no characters Windows or Android refuse, at most 120 characters. Same rules as the PC app. */
    fun cleanFileName(name: String?): String {
        val base = (name ?: "").replace('\\', '/').substringAfterLast('/')
        val b = StringBuilder()
        for (c in base.trim()) if (!c.isISOControl() && "<>:\"/\\|?*".indexOf(c) < 0) b.append(c)
        var s = b.toString().trim().trimEnd('.', ' ')
        if (s.length > 120) {
            var ext = s.substringAfterLast('.', "").let { if (it.isEmpty()) "" else ".$it" }
            if (ext.length > 16 || ext.length >= s.length) ext = ""
            s = s.substring(0, 120 - ext.length).trimEnd('.', ' ') + ext
        }
        return if (s.isEmpty() || s.trim('.').isEmpty()) "파일" else s
    }

    /** A plain "type/subtype" content type, or application/octet-stream. */
    fun cleanMime(mime: String?): String {
        val m = (mime ?: "").trim().lowercase()
        val ok = m.length in 3..100 && m.count { it == '/' } == 1 && !m.startsWith("/") && !m.endsWith("/") &&
            m.all { (it in 'a'..'z') || (it in '0'..'9') || "/.+-_".indexOf(it) >= 0 }
        return if (ok) m else "application/octet-stream"
    }

    /** Identifies content regardless of who sent it, so a clip that comes back from another device is recognized. */
    fun echoKey(mime: String, data: ByteArray, fileName: String? = null): String {
        if (fileName == null && mime == "text/plain")
            return "t:" + Crypto.sha(String(data, Charsets.UTF_8).replace("\r\n", "\n").replace('\r', '\n').trimEnd().toByteArray())
        return (if (fileName == null) "b:" else "f:") + Crypto.sha(data)
    }

    /** Recognizes PNG and JPEG data by their signatures. */
    fun imageMime(raw: ByteArray): String? = when {
        raw.size > 8 && raw[0] == 137.toByte() && raw[1] == 80.toByte() && raw[2] == 78.toByte() && raw[3] == 71.toByte() -> "image/png"
        raw.size > 3 && raw[0] == 0xFF.toByte() && raw[1] == 0xD8.toByte() && raw[2] == 0xFF.toByte() -> "image/jpeg"
        else -> null
    }

    private fun pngSize(raw: ByteArray): Pair<Int, Int> {
        val sig = byteArrayOf(137.toByte(), 80, 78, 71, 13, 10, 26, 10)
        require(raw.size >= 24 && raw.copyOf(8).contentEquals(sig)) { "PNG 파일이 아닙니다." }
        return java.nio.ByteBuffer.wrap(raw, 16, 4).int to java.nio.ByteBuffer.wrap(raw, 20, 4).int
    }

    /** Reads the frame size from the first SOF marker of a JPEG. */
    fun jpegSize(raw: ByteArray): Pair<Int, Int> {
        fun u(i: Int) = raw[i].toInt() and 0xFF
        require(raw.size >= 4 && u(0) == 0xFF && u(1) == 0xD8) { "JPEG 파일이 아닙니다." }
        var i = 2
        while (i + 3 < raw.size) {
            if (u(i) != 0xFF) { i++; continue }
            val marker = u(i + 1)
            if (marker == 0xFF) { i++; continue }
            if (marker == 0xD8 || marker == 0x01 || marker in 0xD0..0xD7) { i += 2; continue }
            if (marker == 0xD9 || marker == 0xDA) break
            val length = (u(i + 2) shl 8) or u(i + 3)
            if (length < 2) break
            val sof = marker in 0xC0..0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC
            if (sof && i + 8 < raw.size) return ((u(i + 7) shl 8) or u(i + 8)) to ((u(i + 5) shl 8) or u(i + 6))
            i += 2 + length
        }
        throw IllegalArgumentException("JPEG 크기를 읽지 못했습니다.")
    }
}

/** [away]: the device said goodbye when it closed; cleared by its next message. */
data class Member(val name: String, val platform: String, val pub: String?, val lastSeen: Long, val away: Boolean = false)

/** Clip content after decryption. */
/**
 * Clipboard content or a file. A large file is not held in memory: [dataFile] is the file on disk
 * (the copy to send, or the received file in a temporary folder) and [data] is empty.
 */
class Clip(val id: String, val from: String, val fromName: String, val time: Long, val mime: String, val data: ByteArray, val fileName: String? = null, val dataFile: java.io.File? = null) {
    val isFile get() = fileName != null
    val isImage get() = !isFile && Protocol.isImage(mime)
    fun text() = String(data, Charsets.UTF_8)
}
