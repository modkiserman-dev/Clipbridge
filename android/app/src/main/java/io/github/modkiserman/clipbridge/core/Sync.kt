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
import java.io.IOException
import java.util.UUID

enum class SyncStatus { Connecting, Online, Offline }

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

    private fun set(status: SyncStatus, text: String) {
        if (_status.value.status != status || _status.value.text != text) {
            _status.value = SyncState(status, text)
            log(text)
        }
    }

    val isRunning get() = loop?.isActive == true

    fun start() {
        if (loop?.isActive == true) return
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
                    val clip = readClip(group, m, ev) ?: return
                    val key = Protocol.echoKey(clip.mime, clip.data, clip.fileName)
                    if (remembered(sentKeys, key)) {
                        // Another device copied what this one sent and sent it back: nothing new here.
                        log("되돌아온 항목은 무시했습니다 (${clip.fromName}).")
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

    private suspend fun readClip(group: Group, m: Message, ev: RelayEvent): Clip? {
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

    /** Encrypts and sends a clip to every device in the group. */
    suspend fun send(mime: String, data: ByteArray, id: String = UUID.randomUUID().toString(), fileName: String? = null): Clip = withContext(Dispatchers.IO) {
        Protocol.validateContent(mime, data, fileName)
        val g = state.currentGroup
        val inline = fileName == null && mime == "text/plain" && data.size <= Protocol.MAX_INLINE_TEXT
        val ask = needsCheck()
        val m = Message("clip", ask = if (ask) true else null, id = id, from = state.deviceId, name = state.displayName, time = Crypto.now(), mime = mime, size = data.size.toLong(),
            sha = Crypto.sha(data), text = if (inline) String(data, Charsets.UTF_8) else null, blob = if (inline) null else true, file = fileName)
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
    suspend fun join(server: String, code: String, showSas: (String) -> Unit) {
        val group = PairJoin.join(relay, server, code, state, platform, showSas)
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

    suspend fun changeServer(server: String) {
        val value = Group.checkServer(server)
        leaveCurrent()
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
