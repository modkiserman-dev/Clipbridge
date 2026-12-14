package io.github.modkiserman.clipbridge.core

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.async
import kotlinx.coroutines.cancel
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.coroutines.withContext
import java.io.File
import java.io.IOException
import java.security.MessageDigest
import java.util.UUID

enum class SyncStatus { Connecting, Online, Offline }

/** A large file transfer stopped with the cancel button. */
class TransferCancelled : Exception("전송을 취소했습니다.")

data class SyncState(val status: SyncStatus, val text: String)

/** Keeps this device subscribed to its group, sends clips and applies group changes. */
class Sync(private val relay: Relay, val state: DeviceState, private val platform: String = "android", private val log: (String) -> Unit = {}) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val seen = LinkedHashSet<String>()
    private val startedAt = Crypto.now()
    private var loop: Job? = null
    private var round: Job? = null
    /** Set while waiting to retry after a failed connection; completing it retries at once. */
    @Volatile private var retryWait: CompletableDeferred<Unit>? = null
    @Volatile private var needHello = true
    @Volatile private var lastAnswer = 0L
    @Volatile private var lastAsk = 0L
    private val sentKeys = HashMap<String, Long>()
    private val receivedKeys = HashMap<String, Long>()
    private val _status = MutableStateFlow(SyncState(SyncStatus.Connecting, "연결 중"))
    val status: StateFlow<SyncState> = _status

    /** A clip from another device; live = recent enough to put on the clipboard. */
    var onReceived: (suspend (Clip, Boolean) -> Unit)? = null
    /** Progress of a large file being received, for the status line. */
    var onReceiving: ((String) -> Unit)? = null
    /** Where large files are put together while they arrive. The app points this at its cache folder. */
    var incomingDir: File = File(System.getProperty("java.io.tmpdir"), "clipbridge-incoming")
    /** Files secret mode: progress messages say "파일" instead of the file's name. */
    var hideNames: () -> Boolean = { false }
    /** True while a large file is arriving, so the screen can offer to cancel it. */
    val receivingLarge = MutableStateFlow(false)
    @Volatile private var cancelReceive = false

    /** Stops the large file arriving now, after the part being downloaded; the partial file is deleted. */
    fun cancelReceiving() { if (receivingLarge.value) cancelReceive = true }

    private fun set(status: SyncStatus, text: String) {
        if (_status.value.status != status || _status.value.text != text) {
            _status.value = SyncState(status, text)
            log(text)
        }
    }

    val isRunning get() = loop?.isActive == true

    fun start() {
        if (loop?.isActive == true) return
        // Leftovers of large files whose download was cut off when the app last stopped.
        try { incomingDir.listFiles { f -> f.name.endsWith(".part") }?.forEach { it.delete() } } catch (_: Exception) { }
        loop = scope.launch { run() }
    }

    /** Tells the other devices that this one is stopping, so they show it as offline at once. */
    suspend fun sayBye(timeoutMs: Long = 3_000) {
        if (_status.value.status != SyncStatus.Online || state.memberList.isEmpty()) return
        val g = state.currentGroup
        try {
            withTimeoutOrNull(timeoutMs) {
                relay.publish(g.server, g.topic, Protocol.encode(Message("bye", from = state.deviceId, name = state.displayName, time = Crypto.now()), g.encKey, Protocol.MSG_AAD), null)
            }
        } catch (e: Exception) { log("종료 알림 실패: ${e.message}") }
    }

    suspend fun stop() {
        sayBye()
        round?.cancel()
        loop?.cancelAndJoin()
        loop = null
    }

    private suspend fun run() {
        var failures = 0
        while (scope.isActive) {
            val group = state.currentGroup
            try {
                set(SyncStatus.Connecting, if (failures == 0) "연결 중" else "다시 연결 중")
                if (needHello) {
                    needHello = false
                    try { sendHello(ask = true) } catch (e: Exception) { needHello = true; throw e }
                    expectAnswers()
                }
                val since = state.currentCursor ?: "12h"
                val job = scope.async {
                    relay.subscribe(group.server, group.topic, since) { ev ->
                        if (_status.value.status != SyncStatus.Online) { failures = 0; set(SyncStatus.Online, "연결됨") }
                        handle(group, ev)
                    }
                }
                round = job
                val beat = scope.launch {
                    while (true) {
                        delay(HEARTBEAT_MS)
                        try { sendHello() } catch (e: CancellationException) { throw e } catch (_: Exception) { }
                    }
                }
                job.invokeOnCompletion { beat.cancel() }
                // An open stream only reports itself once data arrives; treat it as online after a moment.
                val ended = withTimeoutOrNull(1500) { job.join(); true } ?: false
                if (!ended) { failures = 0; set(SyncStatus.Online, "연결됨") }
                try { job.await() } catch (e: CancellationException) {
                    if (!scope.isActive) throw e
                    continue // Group changed: resubscribe.
                }
                throw IOException("연결이 끊겼습니다.")
            } catch (e: CancellationException) {
                if (!scope.isActive || loop?.isCancelled == true) throw e
            } catch (e: Exception) {
                failures++
                val wait = listOf(2, 5, 15, 30, 60)[minOf(failures - 1, 4)]
                set(SyncStatus.Offline, "오프라인 · ${wait}초 후 다시 연결 (${e.message ?: "인터넷 연결 확인"})")
                val waiting = CompletableDeferred<Unit>()
                retryWait = waiting
                try { withTimeoutOrNull(wait * 1000L) { waiting.await() } } finally { retryWait = null }
            } finally {
                round?.cancel() // Never leave a subscription running behind the loop.
                round = null
            }
        }
    }

    /** Gives the other devices a moment to answer, then shows the silent ones as offline. */
    private fun expectAnswers() {
        val since = Crypto.now() - CLOCK_SLACK_MS
        lastAsk = Crypto.now()
        scope.launch {
            delay(answerTimeoutMs)
            if (_status.value.status == SyncStatus.Online) state.markSilentAway(since)
        }
    }

    /** True when devices should be asked to answer: some were not heard from lately or looked offline. */
    private fun needsCheck() = Crypto.now() - lastAsk > answerTimeoutMs &&
        state.memberList.any { it.second.away || Crypto.now() - it.second.lastSeen > FRESH_MS }

    /** Connects again now: skips the wait after a failure, or reopens the connection and asks the other devices to answer. */
    fun reconnect() {
        val waiting = retryWait
        if (waiting != null) { waiting.complete(Unit); return }
        resubscribe()
    }

    private fun resubscribe() {
        needHello = true
        round?.cancel()
    }

    private fun firstSeen(id: String): Boolean = synchronized(seen) {
        if (!seen.add(id)) return false
        if (seen.size > 512) seen.remove(seen.first())
        true
    }

    private suspend fun handle(group: Group, ev: RelayEvent) {
        try {
            val m = try { Protocol.decode(ev.message, group.encKey, Protocol.MSG_AAD) } catch (_: Exception) { return }
            val from = m.from ?: return
            if (from == state.deviceId || !firstSeen(ev.id)) return
            when (m.type) {
                "hello" -> {
                    val known = state.memberList.any { it.first == from }
                    state.seeMember(from, m.name ?: "", m.platform, m.pub, m.time)
                    val fresh = m.time > Crypto.now() - 600_000
                    // Introduce ourselves to a new member, and answer a device that just came online.
                    if ((!known && m.time > startedAt - 600_000) || (m.ask == true && fresh && Crypto.now() - lastAnswer > 20_000)) {
                        lastAnswer = Crypto.now()
                        sendHello()
                    }
                }
                "bye" -> state.markAway(from, m.time)
                "leave" -> state.removeMember(from)
                "clip" -> {
                    state.seeMember(from, m.name ?: "", null, null, m.time)
                    // The sender asks when it has not heard from some devices lately: answer so it shows this one as online.
                    if (m.ask == true && m.time > Crypto.now() - 600_000) sendHello()
                    // A file sent only to some devices: the others skip it without downloading anything.
                    if (m.to != null && state.deviceId !in m.to) return
                    val clip = readClip(group, m, ev) ?: return
                    val key = if (clip.dataFile != null) "f:" + m.sha else Protocol.echoKey(clip.mime, clip.data, clip.fileName)
                    if (remembered(sentKeys, key)) {
                        // Another device copied what this one sent and sent it back: nothing new here.
                        log("되돌아온 항목은 무시했습니다 (${clip.fromName}).")
                        clip.dataFile?.delete()
                        return
                    }
                    remember(receivedKeys, key)
                    onReceived?.invoke(clip, m.time > startedAt - 120_000 && m.time > Crypto.now() - 600_000)
                }
                "rotate" -> applyRotation(group, m)
            }
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            log("수신 처리 실패: ${e.message}")
        } finally {
            state.setCursor(ev.id)
        }
    }

    /**
     * A large file: its parts were published as "part" messages just before this clip. They are found by reading the
     * topic's recent messages, downloaded one at a time, decrypted and written to a temporary file, never held whole in memory.
     */
    private suspend fun readParts(group: Group, m: Message): Clip? = withContext(Dispatchers.IO) {
        val id = m.id ?: return@withContext null
        try { UUID.fromString(id) } catch (_: Exception) { return@withContext null }
        val mime = m.mime ?: return@withContext null
        val name = m.file ?: return@withContext null
        val count = m.parts ?: return@withContext null
        if (m.sha == null || m.size <= Protocol.MAX_DATA || m.size > Protocol.maxFileFor(group.server) || count != Protocol.partCount(m.size)) return@withContext null
        if (Protocol.cleanFileName(name) != name || Protocol.cleanMime(mime) != mime) return@withContext null

        val urls = arrayOfNulls<String>(count)
        for (e in relay.poll(group.server, group.topic, "12h")) {
            val url = e.attachmentUrl ?: continue
            val p = try { Protocol.decode(e.message, group.encKey, Protocol.MSG_AAD) } catch (_: Exception) { continue }
            val i = p.part ?: continue
            if (p.type == "part" && p.id == id && p.from == m.from && p.parts == count && i in 0 until count && urls[i] == null) urls[i] = url
        }
        val missing = urls.count { it == null }
        if (missing > 0) throw IOException("파일 조각 ${missing}개를 찾지 못했습니다($name). 보낸 지 12시간이 지났을 수 있습니다.")

        incomingDir.mkdirs()
        val temp = File(incomingDir, "$id.part")
        val started = System.currentTimeMillis()
        cancelReceive = false
        receivingLarge.value = true
        try {
            val digest = MessageDigest.getInstance("SHA-256")
            var total = 0L
            temp.outputStream().use { out ->
                for (i in 0 until count) {
                    if (cancelReceive) throw TransferCancelled()
                    onReceiving?.invoke("파일 받는 중… ${if (hideNames()) "" else "$name "}(${i + 1}/$count)")
                    val packet = relay.download(group.server, urls[i]!!, Protocol.PART_SIZE + 64L)
                    val data = Crypto.open(group.encKey, packet, Protocol.partAad(id, i))
                    val expected = if (i < count - 1) Protocol.PART_SIZE.toLong() else m.size - Protocol.PART_SIZE.toLong() * (count - 1)
                    if (data.size.toLong() != expected) throw SecurityException("파일 조각의 크기가 올바르지 않습니다.")
                    digest.update(data)
                    out.write(data)
                    total += data.size
                }
            }
            if (total != m.size || Crypto.b64(digest.digest()) != m.sha) throw SecurityException("수신한 파일의 무결성 검사에 실패했습니다.")
            log("받음: 큰 파일 $mime ${"%.1f".format(m.size / 1048576.0)} MB (${count}조각), 내려받기 ${"%.1f".format((System.currentTimeMillis() - started) / 1000.0)}초")
            Clip(id, m.from!!, Crypto.cleanName(m.name, "기기"), m.time, mime, ByteArray(0), name, temp)
        } catch (_: TransferCancelled) {
            // Cancelled with the button: this file is skipped, and the next messages are read as usual.
            temp.delete()
            log("큰 파일 받기를 취소했습니다 (${"%.1f".format(m.size / 1048576.0)} MB).")
            onReceiving?.invoke("파일 받기를 취소했습니다" + if (hideNames()) "." else ": $name")
            null
        } catch (e: Exception) {
            temp.delete()
            throw e
        } finally {
            receivingLarge.value = false
        }
    }

    /**
     * Sends a file larger than [Protocol.MAX_DATA] straight from disk: each part is read, encrypted and uploaded on its own,
     * then a clip message names the parts. Older versions ignore both.
     */
    /** [cancelled] is checked before each part; when it says so, [TransferCancelled] is thrown and the file is not announced. */
    suspend fun sendFile(file: File, mime: String, fileName: String, id: String = UUID.randomUUID().toString(), cancelled: () -> Boolean = { false }, progress: (String) -> Unit = {}) = withContext(Dispatchers.IO) {
        val g = state.currentGroup
        val length = file.length()
        if (!file.isFile || length <= Protocol.MAX_DATA || length > Protocol.maxFileFor(g.server)) throw IOException("$fileName: 크기가 올바르지 않습니다.")
        require(Protocol.cleanFileName(fileName) == fileName && Protocol.cleanMime(mime) == mime) { "파일 이름이나 형식이 올바르지 않습니다." }
        val count = Protocol.partCount(length)
        val digest = MessageDigest.getInstance("SHA-256")
        val started = System.currentTimeMillis()
        var total = 0L
        file.inputStream().use { input ->
            val buffer = ByteArray(Protocol.PART_SIZE)
            for (i in 0 until count) {
                if (cancelled()) throw TransferCancelled()
                progress("${i + 1}/$count")
                val want = minOf(Protocol.PART_SIZE.toLong(), length - total).toInt()
                var n = 0
                while (n < want) {
                    val r = input.read(buffer, n, want - n)
                    if (r < 0) throw IOException("$fileName: 보내는 동안 파일이 바뀌었습니다.")
                    n += r
                }
                val chunk = if (n == buffer.size) buffer else buffer.copyOf(n)
                digest.update(chunk)
                total += n
                val part = Message("part", id = id, from = state.deviceId, time = Crypto.now(), part = i, parts = count)
                relay.publish(g.server, g.topic, Protocol.encode(part, g.encKey, Protocol.MSG_AAD), Crypto.seal(g.encKey, chunk, Protocol.partAad(id, i)))
            }
        }
        val hash = Crypto.b64(digest.digest())
        val ask = needsCheck()
        val m = Message("clip", ask = if (ask) true else null, id = id, from = state.deviceId, name = state.displayName, time = Crypto.now(), mime = mime,
            size = length, sha = hash, file = fileName, parts = count)
        relay.publish(g.server, g.topic, Protocol.encode(m, g.encKey, Protocol.MSG_AAD), null)
        log("보냄: 큰 파일 $mime ${"%.1f".format(length / 1048576.0)} MB (${count}조각), 올리기 ${"%.1f".format((System.currentTimeMillis() - started) / 1000.0)}초")
        remember(sentKeys, "f:$hash")
        if (ask) expectAnswers()
        Unit
    }

    private suspend fun readClip(group: Group, m: Message, ev: RelayEvent): Clip? {
        if (m.parts != null) return readParts(group, m)
        val id = m.id ?: return null
        try { UUID.fromString(id) } catch (_: Exception) { return null }
        val mime = m.mime ?: return null
        if (m.sha == null || m.size <= 0 || m.size > Protocol.MAX_DATA) return null
        val data = if (m.blob == true) {
            val url = ev.attachmentUrl ?: return null
            val started = System.currentTimeMillis()
            val packet = relay.download(group.server, url, Protocol.MAX_DATA + 64L)
            log("받음: $mime ${packet.size / 1024} KB, 내려받기 ${System.currentTimeMillis() - started} ms, 보낸 뒤 ${"%.1f".format(maxOf(0L, Crypto.now() - m.time) / 1000.0)}초")
            Crypto.open(group.encKey, packet, Protocol.blobAad(id))
        } else (m.text ?: "").toByteArray(Charsets.UTF_8)
        if (data.size.toLong() != m.size || Crypto.sha(data) != m.sha) throw SecurityException("수신한 내용의 무결성 검사에 실패했습니다.")
        Protocol.validateContent(mime, data, m.file)
        return Clip(id, m.from!!, Crypto.cleanName(m.name, "기기"), m.time, mime, data, m.file)
    }

    private fun remember(keys: HashMap<String, Long>, key: String) = synchronized(keys) {
        keys[key] = Crypto.now()
        if (keys.size > 64) keys.entries.removeAll { Crypto.now() - it.value > ECHO_MS }
    }

    private fun remembered(keys: HashMap<String, Long>, key: String) = synchronized(keys) { (keys[key] ?: 0L) > Crypto.now() - ECHO_MS }

    /** True when this content just arrived from another device, so copying it again should not send it back. */
    fun justReceived(mime: String, data: ByteArray) = remembered(receivedKeys, Protocol.echoKey(mime, data))

    private fun applyRotation(group: Group, m: Message) {
        val wrapped = m.keys?.get(state.deviceId) ?: return
        val eph = m.eph ?: return
        val shared = Crypto.agree(state.key.private, eph)
        try {
            val root = Crypto.open(Crypto.hkdf(shared, "ClipBridge/v1/rotate"), Crypto.fromB64(wrapped), "ClipBridge/v1/rotate:" + state.deviceId)
            if (root.size != 32) return
            state.setGroup(group.copy(root = Crypto.b64(root)), keepMembers = true)
            m.removed?.forEach { state.removeMember(it) }
            log("그룹 키가 교체되었습니다.")
            resubscribe()
        } finally { shared.fill(0) }
    }

    /** True when the device was heard from recently and this device is connected. */
    fun isOnline(member: Member) = _status.value.status == SyncStatus.Online && !member.away && Crypto.now() - member.lastSeen < FRESH_MS

    private suspend fun sendHello(ask: Boolean = false) {
        val g = state.currentGroup
        val m = Message("hello", from = state.deviceId, name = state.displayName, platform = platform, pub = state.publicKey, time = Crypto.now(), ask = if (ask) true else null)
        relay.publish(g.server, g.topic, Protocol.encode(m, g.encKey, Protocol.MSG_AAD), null)
    }

    /** Encrypts and sends a clip to every device in the group, or only to the device ids in [to]. */
    suspend fun send(mime: String, data: ByteArray, id: String = UUID.randomUUID().toString(), fileName: String? = null, to: List<String>? = null): Clip = withContext(Dispatchers.IO) {
        Protocol.validateContent(mime, data, fileName)
        val g = state.currentGroup
        val inline = fileName == null && mime == "text/plain" && data.size <= Protocol.MAX_INLINE_TEXT
        val ask = needsCheck()
        val m = Message("clip", ask = if (ask) true else null, id = id, from = state.deviceId, name = state.displayName, time = Crypto.now(), mime = mime, size = data.size.toLong(),
            sha = Crypto.sha(data), text = if (inline) String(data, Charsets.UTF_8) else null, blob = if (inline) null else true, file = fileName, to = to)
        val blob = if (inline) null else Crypto.seal(g.encKey, data, Protocol.blobAad(id))
        val started = System.currentTimeMillis()
        relay.publish(g.server, g.topic, Protocol.encode(m, g.encKey, Protocol.MSG_AAD), blob)
        log("보냄: ${if (fileName != null) "파일 " else ""}$mime ${(blob?.size ?: data.size) / 1024} KB, 올리기 ${System.currentTimeMillis() - started} ms")
        remember(sentKeys, Protocol.echoKey(mime, data, fileName))
        if (ask) expectAnswers()
        Clip(id, state.deviceId, state.displayName, m.time, mime, data, fileName)
    }

    fun invite() = PairInvite(relay, state)

    /** Joins another device's group using its code. */
    suspend fun join(server: String, code: String, onTrouble: (String) -> Unit = {}, showSas: (String) -> Unit) {
        val group = PairJoin.join(relay, server, code, state, platform, showSas, onTrouble)
        leaveCurrent()
        state.setGroup(group, keepMembers = false)
        resubscribe()
    }

    private suspend fun leaveCurrent() {
        val old = state.currentGroup
        if (state.memberList.isEmpty()) return
        try {
            relay.publish(old.server, old.topic, Protocol.encode(Message("leave", from = state.deviceId, name = state.displayName, time = Crypto.now()), old.encKey, Protocol.MSG_AAD), null)
        } catch (e: Exception) { log("그룹 나가기 알림 실패: ${e.message}") }
    }

    /** Leaves the group: this device starts a new group of its own. */
    suspend fun leave() {
        leaveCurrent()
        state.setGroup(Group.create(state.currentGroup.server), keepMembers = false)
        resubscribe()
    }

    /** Removes a device by moving everyone else to a new group key that the removed device never receives. */
    suspend fun remove(deviceId: String) {
        val old = state.currentGroup
        val root = Crypto.random(32)
        val eph = Crypto.newKey()
        val keys = HashMap<String, String>()
        for ((id, member) in state.memberList) {
            if (id == deviceId || member.pub == null) continue
            val shared = Crypto.agree(eph.private, member.pub)
            keys[id] = Crypto.b64(Crypto.seal(Crypto.hkdf(shared, "ClipBridge/v1/rotate"), root, "ClipBridge/v1/rotate:$id"))
            shared.fill(0)
        }
        val m = Message("rotate", from = state.deviceId, time = Crypto.now(), eph = Crypto.publicText(eph), keys = keys, removed = listOf(deviceId))
        relay.publish(old.server, old.topic, Protocol.encode(m, old.encKey, Protocol.MSG_AAD), null)
        state.setGroup(old.copy(root = Crypto.b64(root)), keepMembers = true)
        state.removeMember(deviceId)
        resubscribe()
    }

    /** [token] is the access token for the new server; it replaces the old one after the old server is told this device left. */
    suspend fun changeServer(server: String, token: String? = null) {
        val value = Group.checkServer(server)
        leaveCurrent()
        state.setToken(token)
        state.setGroup(Group.create(value), keepMembers = false)
        resubscribe()
    }

    suspend fun rename(name: String) {
        state.setName(name)
        sendHello()
    }

    fun close() = scope.cancel()

    companion object {
        /** Devices say hello every 4 minutes; one heard from within 10 minutes counts as online. */
        const val HEARTBEAT_MS = 4 * 60_000L
        const val FRESH_MS = 10 * 60_000L
        /** How long a sent or received clip is remembered to catch it coming back from another device. */
        const val ECHO_MS = 10 * 60_000L
        /** Allowed clock difference between devices when matching answers to a question. */
        const val CLOCK_SLACK_MS = 120_000L
        /** A device that does not answer within this time is shown as offline. */
        @Volatile var answerTimeoutMs = 30_000L
    }
}
