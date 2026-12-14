package io.github.modkiserman.clipbridge.core

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.TimeoutCancellationException
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.cancel
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withTimeout
import kotlinx.coroutines.withTimeoutOrNull
import org.json.JSONObject
import java.security.SecureRandom

class JoinRequest(val nonce: String, val deviceId: String, val name: String, val platform: String, val sas: String, internal val wrapKey: ByteArray)

object PairCode {
    const val ALPHABET = "0123456789ABCDEFGHJKMNPQRSTVWXYZ"
    const val LENGTH = 4
    const val ITERATIONS = 100_000
    private val random = SecureRandom()

    fun display(code: String) = code

    fun generate(): String = (1..LENGTH).map { ALPHABET[random.nextInt(ALPHABET.length)] }.joinToString("")

    fun normalize(input: String): String? {
        val b = StringBuilder()
        for (raw in input.uppercase()) {
            val c = when (raw) { 'O' -> '0'; 'I', 'L' -> '1'; else -> raw }
            if (c == '-' || c == ' ') continue
            if (c !in ALPHABET) return null
            b.append(c)
        }
        return if (b.length == LENGTH) b.toString() else null
    }

    /** Pair topic and pair key derived from the code. */
    fun derive(code: String): Pair<String, ByteArray> {
        val p = Crypto.pbkdf2(code, "ClipBridge/v1/pair", ITERATIONS, 64)
        return ("cb1p-" + Crypto.b64(p.copyOf(18))) to p.copyOfRange(32, 64)
    }

    fun sas(shared: ByteArray): String {
        val h = Crypto.hkdf(shared, "ClipBridge/v1/sas")
        val v = ((h[0].toLong() and 0xff) shl 24) or ((h[1].toLong() and 0xff) shl 16) or ((h[2].toLong() and 0xff) shl 8) or (h[3].toLong() and 0xff)
        return (v % 10000).toString().padStart(4, '0')
    }
}

/**
 * Reads a pairing topic in two ways at once: a live stream, and a short request every few seconds.
 * Some networks (mobile data in particular) can leave a long-lived stream open without passing anything through;
 * the short requests still get the answer across. Every message is handed to [onEvent] once, one at a time;
 * a message whose handling throws is offered again by the next read.
 */
internal object PairWatch {
    /** Wait before the first short read, then between reads. ntfy.sh refills a visitor's request budget at one per 5 seconds. */
    var firstPollMs = 2_000L
    var pollMs = 6_000L

    suspend fun listen(relay: Relay, server: String, topic: String, onError: (Exception) -> Unit, onEvent: suspend (RelayEvent) -> Unit) {
        val started = System.nanoTime()
        // Everything since pairing began, plus a minute. Counted on a timer rather than the phone's clock, so a wrong
        // clock does not matter, and a connection that comes back late still reads the answers it missed.
        fun since() = "${(System.nanoTime() - started) / 1_000_000_000 + 60}s"
        val lock = Mutex()
        val done = HashSet<String>()
        suspend fun take(ev: RelayEvent) = lock.withLock {
            if (ev.id !in done) {
                onEvent(ev)
                done.add(ev.id)
            }
        }
        coroutineScope {
            launch {
                while (true) {
                    try { relay.subscribe(server, topic, since()) { take(it) } } catch (e: CancellationException) { throw e } catch (e: Exception) { onError(e) }
                    delay(2000)
                }
            }
            launch {
                delay(firstPollMs)
                while (true) {
                    try { for (ev in relay.poll(server, topic, since())) take(ev) } catch (e: CancellationException) { throw e } catch (e: Exception) { onError(e) }
                    delay(pollMs)
                }
            }
            awaitCancellation()
        }
    }
}

/** Inviting side: shows a code, receives join requests and sends the group secret once the user approves. */
class PairInvite(private val relay: Relay, private val state: DeviceState) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val server = state.currentGroup.server
    val code = PairCode.generate()
    val expiresAt = System.currentTimeMillis() + 10 * 60_000
    private val topic: String
    private val key: ByteArray
    private val handled = HashSet<String>()

    init { PairCode.derive(code).let { topic = it.first; key = it.second } }

    fun start(onRequest: (JoinRequest) -> Unit, onError: (String) -> Unit): Job = scope.launch {
        withTimeoutOrNull(expiresAt - System.currentTimeMillis()) {
            PairWatch.listen(relay, server, topic, { onError(it.message ?: "연결 오류") }) { ev ->
                val m = try { Protocol.decode(ev.message, key, Protocol.PAIR_AAD) } catch (_: Exception) { return@listen }
                if (m.type != "join" || m.nonce == null || m.pub == null || m.from == null || !handled.add(m.nonce)) return@listen
                val mine = Crypto.newKey()
                val shared = Crypto.agree(mine.private, m.pub)
                try {
                    relay.publish(server, topic, Protocol.encode(Message("offer", nonce = m.nonce, pub = Crypto.publicText(mine)), key, Protocol.PAIR_AAD), null)
                    onRequest(JoinRequest(m.nonce, m.from, Crypto.cleanName(m.name, "새 기기"), m.platform ?: "", PairCode.sas(shared), Crypto.hkdf(shared, "ClipBridge/v1/wrap")))
                } catch (e: Exception) {
                    // The answer did not go out: forget this request, so it is read and answered again on the next read.
                    handled.remove(m.nonce)
                    throw e
                } finally {
                    shared.fill(0)
                }
            }
        }
    }

    suspend fun approve(request: JoinRequest) {
        val box = Crypto.b64(Crypto.seal(request.wrapKey, state.currentGroup.toJson().toString().toByteArray(), "ClipBridge/v1/welcome"))
        relay.publish(server, topic, Protocol.encode(Message("welcome", nonce = request.nonce, box = box), key, Protocol.PAIR_AAD), null)
    }

    suspend fun reject(request: JoinRequest) =
        relay.publish(server, topic, Protocol.encode(Message("reject", nonce = request.nonce), key, Protocol.PAIR_AAD), null)

    fun close() = scope.cancel()
}

class PairException(message: String) : Exception(message)

/** Joining side: sends a join request and waits for the inviting device's approval. */
object PairJoin {
    suspend fun join(relay: Relay, serverInput: String, code: String, state: DeviceState, platform: String, showSas: (String) -> Unit, onTrouble: (String) -> Unit = {}): Group = coroutineScope {
        val server = Group.checkServer(serverInput)
        val normalized = PairCode.normalize(code) ?: throw PairException("코드는 4자리 영문·숫자입니다.")
        val (topic, key) = PairCode.derive(normalized)
        val nonce = Crypto.b64(Crypto.random(16))
        val mine = Crypto.newKey()
        val result = CompletableDeferred<Group>()
        var wrap: ByteArray? = null

        val listener = launch(Dispatchers.IO) {
            PairWatch.listen(relay, server, topic, { onTrouble("중계 서버 연결이 불안정합니다: ${it.message ?: "인터넷 연결 확인"}") }) { ev ->
                val m = try { Protocol.decode(ev.message, key, Protocol.PAIR_AAD) } catch (_: Exception) { return@listen }
                if (m.nonce != nonce) return@listen
                when {
                    m.type == "offer" && m.pub != null && wrap == null -> {
                        val shared = Crypto.agree(mine.private, m.pub)
                        wrap = Crypto.hkdf(shared, "ClipBridge/v1/wrap")
                        showSas(PairCode.sas(shared))
                        shared.fill(0)
                    }
                    m.type == "welcome" && m.box != null && wrap != null -> try {
                        val json = String(Crypto.open(wrap!!, Crypto.fromB64(m.box), "ClipBridge/v1/welcome"), Charsets.UTF_8)
                        result.complete(Group.fromJson(JSONObject(json)))
                    } catch (e: Exception) {
                        result.completeExceptionally(PairException("연결 정보를 해독하지 못했습니다."))
                    }
                    m.type == "reject" -> result.completeExceptionally(PairException("상대 기기에서 연결을 거절했습니다."))
                }
            }
        }

        try {
            delay(300) // Let the subscription open before the request goes out.
            relay.publish(server, topic, Protocol.encode(
                Message("join", nonce = nonce, from = state.deviceId, name = state.displayName, platform = platform, pub = Crypto.publicText(mine)), key, Protocol.PAIR_AAD), null)
            // As long as a code is valid, so a slow approval on the other device still gets through.
            withTimeout(10 * 60_000L) { result.await() }
        } catch (e: TimeoutCancellationException) {
            throw PairException(if (wrap == null) "코드에 해당하는 기기를 찾지 못했습니다. 코드와 상대 기기의 ‘기기 추가’ 화면을 확인해 주세요." else "상대 기기에서 허용하지 않았습니다.")
        } finally {
            listener.cancel()
        }
    }
}
