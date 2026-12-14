package io.github.modkiserman.clipbridge.core

import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.runInterruptible
import kotlinx.coroutines.withContext
import org.json.JSONObject
import java.io.BufferedReader
import java.io.ByteArrayOutputStream
import java.io.FileNotFoundException
import java.io.IOException
import java.io.InputStream
import java.io.InputStreamReader
import java.net.HttpURLConnection
import java.net.URL
import java.net.URLEncoder

class RelayEvent(val id: String, val message: String, val attachmentUrl: String?, val attachmentSize: Long)

/** Transport for encrypted messages: [NtfyRelay] in the app, [MemoryRelay] in tests. */
interface Relay {
    suspend fun publish(server: String, topic: String, message: String, attachment: ByteArray?)
    /** Streams messages until the connection ends or the coroutine is cancelled. */
    suspend fun subscribe(server: String, topic: String, since: String, onEvent: suspend (RelayEvent) -> Unit)
    suspend fun poll(server: String, topic: String, since: String): List<RelayEvent>
    suspend fun download(server: String, url: String, max: Long): ByteArray
}

/** [token] gives the access token for servers that require one; it is read before every request, so a changed token applies at once. */
class NtfyRelay(private val userAgent: String, private val token: () -> String? = { null }) : Relay {
    private fun open(url: String, method: String, readTimeout: Int): HttpURLConnection =
        (URL(url).openConnection() as HttpURLConnection).apply {
            instanceFollowRedirects = false
            connectTimeout = 15_000
            this.readTimeout = readTimeout
            requestMethod = method
            setRequestProperty("User-Agent", userAgent)
            token()?.takeIf { it.isNotEmpty() }?.let { setRequestProperty("Authorization", "Bearer $it") }
        }

    /** The server's refusal, with what to do about it. */
    private fun refused(code: Int): IOException? =
        if (code == 401 || code == 403) IOException("중계 서버가 접근을 거부했습니다. 설정 → 고급의 접근 토큰을 확인해 주세요.") else null

    private fun topicUrl(server: String, topic: String) = server.trimEnd('/') + "/" + topic

    override suspend fun publish(server: String, topic: String, message: String, attachment: ByteArray?) = withContext(Dispatchers.IO) {
        val c = open(topicUrl(server, topic), if (attachment == null) "POST" else "PUT", if (attachment == null) 20_000 else 300_000)
        try {
            c.doOutput = true
            c.setRequestProperty("Firebase", "no")
            val body: ByteArray
            if (attachment == null) {
                body = message.toByteArray(Charsets.US_ASCII)
                c.setRequestProperty("Content-Type", "text/plain")
            } else {
                body = attachment
                c.setRequestProperty("Content-Type", "application/octet-stream")
                c.setRequestProperty("Filename", "clip.bin")
                c.setRequestProperty("Message", message)
            }
            c.setFixedLengthStreamingMode(body.size)
            runInterruptible { c.outputStream.use { it.write(body) } }
            when (val code = c.responseCode) {
                in 200..299 -> Unit
                401, 403 -> throw refused(code)!!
                413 -> throw IOException("서버가 허용하는 크기를 넘었습니다.")
                429 -> throw IOException("중계 서버의 사용 한도에 걸렸습니다. 잠시 후 다시 시도해 주세요.")
                else -> throw IOException("중계 서버 오류 ($code)")
            }
        } finally { c.disconnect() }
    }

    private fun parse(line: String): RelayEvent? {
        val o = JSONObject(line)
        if (o.optString("event") != "message") return null
        val a = o.optJSONObject("attachment")
        return RelayEvent(o.getString("id"), o.optString("message"), a?.optString("url")?.takeIf { it.isNotEmpty() }, a?.optLong("size") ?: 0)
    }

    override suspend fun subscribe(server: String, topic: String, since: String, onEvent: suspend (RelayEvent) -> Unit): Unit = coroutineScope {
        // ntfy sends a keepalive every 45 seconds, so a silent connection is dead after 2 minutes.
        val c = open(topicUrl(server, topic) + "/json?since=" + URLEncoder.encode(since, "UTF-8"), "GET", 120_000)
        // A blocked socket read ignores thread interrupts, so closing the connection is what ends it on cancel.
        // This runs as soon as cancelling starts: waiting for the read to return took until the next keepalive.
        val closer = launch(start = CoroutineStart.UNDISPATCHED) {
            try { awaitCancellation() } finally {
                withContext(Dispatchers.IO + NonCancellable) { try { c.disconnect() } catch (_: Exception) { } }
            }
        }
        try {
            val code = withContext(Dispatchers.IO) { runInterruptible { c.responseCode } }
            if (code != 200) throw refused(code) ?: IOException("중계 서버 오류 ($code)")
            val reader = BufferedReader(InputStreamReader(c.inputStream, Charsets.UTF_8))
            while (true) {
                val line = withContext(Dispatchers.IO) { runInterruptible { reader.readLine() } } ?: break
                if (line.isEmpty() || line.length > 64 * 1024) continue
                val event = try { parse(line) } catch (_: Exception) { null } ?: continue
                onEvent(event)
            }
        } catch (e: IOException) {
            ensureActive() // A read ended by cancelling is a cancellation, not a connection problem.
            throw e
        } finally {
            closer.cancel()
        }
    }

    override suspend fun poll(server: String, topic: String, since: String): List<RelayEvent> = withContext(Dispatchers.IO) {
        val c = open(topicUrl(server, topic) + "/json?poll=1&since=" + URLEncoder.encode(since, "UTF-8"), "GET", 30_000)
        try {
            if (c.responseCode != 200) throw refused(c.responseCode) ?: IOException("중계 서버 오류 (${c.responseCode})")
            String(readLimited(c.inputStream, 4L * 1024 * 1024), Charsets.UTF_8).split('\n')
                .filter { it.isNotEmpty() && it.length <= 64 * 1024 }
                .mapNotNull { try { parse(it) } catch (_: Exception) { null } }
        } finally { c.disconnect() }
    }

    override suspend fun download(server: String, url: String, max: Long): ByteArray = withContext(Dispatchers.IO) {
        val u = URL(url)
        if (u.protocol != "https" || !u.host.equals(URL(server).host, ignoreCase = true)) throw IOException("첨부 파일 주소가 올바르지 않습니다.")
        val c = open(url, "GET", 120_000)
        try {
            when (c.responseCode) {
                200 -> runInterruptible { readLimited(c.inputStream, max) }
                404 -> throw FileNotFoundException("첨부 파일이 만료되었습니다. 보낸 지 오래되어 서버에서 지워졌습니다.")
                401, 403 -> throw refused(c.responseCode)!!
                else -> throw IOException("첨부 파일을 받지 못했습니다 (${c.responseCode})")
            }
        } finally { c.disconnect() }
    }

    companion object {
        /** Checks a token typed in the settings: printable ASCII without spaces, so it is safe in an HTTP header. Null when empty. */
        fun checkToken(value: String?): String? {
            val t = (value ?: "").trim()
            if (t.isEmpty()) return null
            require(t.length <= 200 && t.all { it in '!'..'~' }) { "접근 토큰에는 영문, 숫자와 기호만 쓸 수 있습니다(공백 없이)." }
            return t
        }

        fun readLimited(input: InputStream, max: Long): ByteArray = input.use { s ->
            val out = ByteArrayOutputStream()
            val buffer = ByteArray(65536)
            while (true) {
                val n = s.read(buffer)
                if (n < 0) break
                if (out.size() + n > max) throw IOException("허용 크기를 초과했습니다.")
                out.write(buffer, 0, n)
            }
            out.toByteArray()
        }
    }
}

/** In-process relay for tests. */
class MemoryRelay : Relay {
    private val topics = HashMap<String, MutableList<RelayEvent>>()
    private val files = HashMap<String, ByteArray>()
    private val lock = Any()
    private var counter = 0

    override suspend fun publish(server: String, topic: String, message: String, attachment: ByteArray?) {
        synchronized(lock) {
            val id = "m" + (++counter).toString().padStart(6, '0')
            val url = attachment?.let { server.trimEnd('/') + "/file/$id.bin" }
            if (url != null) files[url] = attachment
            topics.getOrPut(topic) { mutableListOf() }.add(RelayEvent(id, message, url, attachment?.size?.toLong() ?: 0))
        }
    }

    private fun after(topic: String, since: String): List<RelayEvent> = synchronized(lock) {
        val list = topics[topic] ?: return emptyList()
        val at = list.indexOfFirst { it.id == since }
        (if (at >= 0) list.drop(at + 1) else list).toList()
    }

    override suspend fun subscribe(server: String, topic: String, since: String, onEvent: suspend (RelayEvent) -> Unit) {
        var cursor = since
        while (true) {
            currentCoroutineContext().ensureActive()
            for (e in after(topic, cursor)) { onEvent(e); cursor = e.id }
            delay(20)
        }
    }

    override suspend fun poll(server: String, topic: String, since: String) = after(topic, since)

    override suspend fun download(server: String, url: String, max: Long): ByteArray =
        synchronized(lock) { files[url] }?.takeIf { it.size <= max } ?: throw FileNotFoundException(url)
}
