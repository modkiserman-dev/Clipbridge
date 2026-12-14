package io.github.modkiserman.clipbridge

import io.github.modkiserman.clipbridge.core.*
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Assert.*
import org.junit.Test
import java.nio.file.Files

/** Same vectors as the Windows self-test, so both apps provably speak the same protocol. */
class ProtocolTest {
    private val root = ByteArray(32) { it.toByte() }
    private val group = Group(Group.DEFAULT_SERVER, Crypto.b64(root))

    @Test fun groupDerivation() {
        assertEquals("cb1-20ctEHSpI4IXDjRd_2uS6aZ69ynA7ylB", group.topic)
        assertEquals("D-gUI4Qg5-43A8hDU5LEk-VyDAcbqXaC9HGGfIl7Npg", Crypto.b64(group.encKey))
    }

    @Test fun pairCodeDerivation() {
        val (topic, key) = PairCode.derive("K7M2")
        assertEquals("cb1p-QKyDePaWTi1GsN4BZKhsxUoJ", topic)
        assertEquals("Vhng2lEn-N9ME3PQhtgeVTNUKjffELrmMrunsTYoF3o", Crypto.b64(key))
        assertEquals("8518", PairCode.sas(ByteArray(32) { 0x11 }))
        assertEquals("K7M2", PairCode.normalize("k7m2"))
        assertEquals("011A", PairCode.normalize("O1L-A"))
        assertNull(PairCode.normalize("K7MU"))
    }

    @Test fun decryptsOtherImplementation() {
        val m = Protocol.decode("AQABAgMEBQYHCAkKC1KykVxDWF20xnfg_rPK3lT9jLoXPv7obOJgvwDNAymuw4BMquxulWoU1i4", group.encKey, Protocol.MSG_AAD)
        assertEquals("hello", m.type)
        assertEquals("x", m.from)
    }

    @Test fun messageRoundTrip() {
        val m = Message("rotate", from = "a", time = 5, eph = "e", keys = mapOf("b" to "k"), removed = listOf("c"))
        val back = Protocol.decode(Protocol.encode(m, group.encKey, Protocol.MSG_AAD), group.encKey, Protocol.MSG_AAD)
        assertEquals(m, back)
        val clip = Message("clip", id = "i", from = "a", time = 5, file = "a.pdf", to = listOf("b", "c"))
        assertEquals(clip, Protocol.decode(Protocol.encode(clip, group.encKey, Protocol.MSG_AAD), group.encKey, Protocol.MSG_AAD))
    }

    @Test fun ecdhAgreesBothWays() {
        val a = Crypto.newKey(); val b = Crypto.newKey()
        assertArrayEquals(Crypto.agree(a.private, Crypto.publicText(b)), Crypto.agree(b.private, Crypto.publicText(a)))
    }

    /** A relay whose live stream opens but never passes anything through, as some mobile networks do. */
    private class StalledStreamRelay(inner: MemoryRelay) : Relay by inner {
        override suspend fun subscribe(server: String, topic: String, since: String, onEvent: suspend (RelayEvent) -> Unit) { awaitCancellation() }
    }

    @Test fun pairingWorksWhenTheLiveStreamStalls() = runBlocking {
        PairWatch.firstPollMs = 100; PairWatch.pollMs = 200
        try {
            val relay = StalledStreamRelay(MemoryRelay())
            val a = DeviceState(MemoryStore(), "A"); val b = DeviceState(MemoryStore(), "B")
            val invite = PairInvite(relay, a)
            invite.start({ r -> runBlocking { invite.approve(r) } }, {})
            var sas: String? = null
            val group = withTimeout(15_000) { PairJoin.join(relay, Group.DEFAULT_SERVER, invite.code, b, "android", { sas = it }) }
            invite.close()
            assertEquals(a.currentGroup, group)
            assertNotNull(sas)
        } finally { PairWatch.firstPollMs = 2_000; PairWatch.pollMs = 6_000 }
    }

    @Test fun pairingSendAndRotate() = runBlocking {
        val relay = MemoryRelay()
        Sync.answerTimeoutMs = 1_000
        val a = DeviceState(MemoryStore(), "A"); val b = DeviceState(MemoryStore(), "B"); val c = DeviceState(MemoryStore(), "C")
        val syncA = Sync(relay, a, "windows"); val syncB = Sync(relay, b); val syncC = Sync(relay, c)
        val gotB = mutableListOf<Clip>(); val gotC = mutableListOf<Clip>()
        syncB.onReceived = { clip, _ -> synchronized(gotB) { gotB.add(clip) } }
        syncC.onReceived = { clip, _ -> synchronized(gotC) { gotC.add(clip) } }
        listOf(syncA, syncB, syncC).forEach { it.start() }
        try {
            val invite = syncA.invite()
            val sasA = java.util.Collections.synchronizedList(mutableListOf<String>())
            invite.start({ r -> sasA.add(r.sas); runBlocking { invite.approve(r) } }, {})
            var sasB: String? = null
            withTimeout(20_000) { syncB.join(Group.DEFAULT_SERVER, invite.code.lowercase()) { sasB = it } }
            withTimeout(20_000) { syncC.join(Group.DEFAULT_SERVER, invite.code) {} }
            invite.close()
            assertEquals(a.currentGroup, b.currentGroup)
            assertEquals(a.currentGroup, c.currentGroup)
            // A saw one request per joiner; B's 4-digit match number must be the first one.
            assertEquals(2, sasA.size); assertEquals(sasA[0], sasB)

            suspend fun until(what: String, check: () -> Boolean) { withTimeout(10_000) { while (!check()) delay(20) } ; assertTrue(what, check()) }
            until("members known") { a.memberList.size == 2 }

            syncA.send("text/plain", "안녕".toByteArray())
            until("text arrives") { synchronized(gotB) { gotB.any { it.text() == "안녕" } } && synchronized(gotC) { gotC.size == 1 } }
            val long = "긴 텍스트 ".repeat(2000)
            syncB.send("text/plain", long.toByteArray())
            until("blob arrives") { synchronized(gotC) { gotC.any { it.text() == long } } }

            val gotA = java.util.Collections.synchronizedList(mutableListOf<Clip>())
            syncA.onReceived = { clip, _ -> gotA.add(clip) }
            val pdf = "%PDF-1.4\n%%EOF".toByteArray()
            syncA.send("application/pdf", pdf, fileName = "보고서.pdf")
            until("file arrives with its name") { synchronized(gotB) { gotB.any { it.fileName == "보고서.pdf" && it.mime == "application/pdf" && it.data.contentEquals(pdf) } } }
            // A file for one device only: the other device skips it.
            syncA.send("application/pdf", pdf, fileName = "B에게만.pdf", to = listOf(b.deviceId))
            syncA.send("text/plain", "모두에게".toByteArray())
            until("file for B arrives at B") { synchronized(gotB) { gotB.any { it.fileName == "B에게만.pdf" } } }
            until("later text reaches C") { synchronized(gotC) { gotC.any { it.text() == "모두에게" } } }
            assertFalse("C skips a file meant for B", synchronized(gotC) { gotC.any { it.fileName == "B에게만.pdf" } })
            syncA.send("text/plain", "되돌아오는 글\r\n".toByteArray())
            until("echo text arrives") { synchronized(gotB) { gotB.any { it.text() == "되돌아오는 글\r\n" } } }
            assertTrue(syncB.justReceived("text/plain", "되돌아오는 글\n".toByteArray()))
            syncB.send("text/plain", "되돌아오는 글\n".toByteArray())
            syncB.send("text/plain", "새 글".toByteArray())
            until("new text arrives at A") { synchronized(gotA) { gotA.any { it.text() == "새 글" } } }
            assertFalse("echo is not delivered back", synchronized(gotA) { gotA.any { it.text().startsWith("되돌아오는 글") } })

            fun bOnA() = syncA.isOnline(a.memberList.first { it.first == b.deviceId }.second)
            until("both online") { syncA.status.value.status == SyncStatus.Online && syncB.status.value.status == SyncStatus.Online }
            until("B shows online") { bOnA() }
            syncB.sayBye()
            until("closed device shows offline at once") { !bOnA() }
            delay(Sync.answerTimeoutMs)
            syncA.send("text/plain", "거기 있나요".toByteArray())
            until("sending asks offline devices, and an answer shows them online again") { bOnA() }

            val old = a.currentGroup
            syncA.remove(c.deviceId)
            until("rotation followed") { b.currentGroup == a.currentGroup && b.currentGroup != old }
            assertEquals(old, c.currentGroup)
            val before = gotC.size
            syncA.send("text/plain", "after".toByteArray())
            until("still delivered") { synchronized(gotB) { gotB.any { it.text() == "after" } } }
            delay(200)
            assertEquals(before, gotC.size)
        } finally {
            listOf(syncA, syncB, syncC).forEach { it.close() }
        }
    }

    @Test fun largeFileTravelsInParts() = runBlocking {
        val relay = MemoryRelay()
        val e = DeviceState(MemoryStore(), "E"); val f = DeviceState(MemoryStore(), "F")
        e.setGroup(Group.create("https://relay.example"), keepMembers = false)
        f.setGroup(e.currentGroup, keepMembers = false)
        val dir = Files.createTempDirectory("cb-parts").toFile()
        val syncE = Sync(relay, e, "windows"); val syncF = Sync(relay, f)
        syncF.incomingDir = java.io.File(dir, "incoming")
        val got = java.util.Collections.synchronizedList(mutableListOf<Clip>())
        syncF.onReceived = { clip, _ -> got.add(clip) }
        listOf(syncE, syncF).forEach { it.start() }
        try {
            val big = ByteArray(Protocol.PART_SIZE * 2 + 12345).also { java.util.Random(7).nextBytes(it) }
            val file = java.io.File(dir, "큰 영상.mp4").apply { writeBytes(big) }
            syncE.sendFile(file, "video/mp4", "큰 영상.mp4")
            withTimeout(20_000) { while (got.none { it.dataFile != null }) delay(20) }
            val clip = got.first { it.dataFile != null }
            assertEquals("큰 영상.mp4", clip.fileName)
            assertTrue("large file is put together byte-for-byte", clip.dataFile!!.readBytes().contentEquals(big))

            // The public ntfy.sh keeps the old limit.
            val g = DeviceState(MemoryStore(), "G")
            val syncG = Sync(relay, g)
            assertEquals(Group.DEFAULT_SERVER, g.currentGroup.server)
            assertTrue(runCatching { syncG.sendFile(file, "video/mp4", "큰 영상.mp4") }.isFailure)
            syncG.close()
        } finally {
            listOf(syncE, syncF).forEach { it.close() }
            dir.deleteRecursively()
        }
    }

    @Test fun accessTokenIsKeptAndChecked() {
        val store = MemoryStore()
        DeviceState(store, "A").setToken(" tk_test123 ")
        assertEquals("tk_test123", DeviceState(store, "A").currentToken)
        assertEquals("tk_abc", NtfyRelay.checkToken("  tk_abc  "))
        assertNull(NtfyRelay.checkToken(""))
        assertTrue(runCatching { NtfyRelay.checkToken("tk a\r\nX: y") }.isFailure)
    }

    @Test fun fileNamesAndTypes() {
        assertEquals("evil.exe", Protocol.cleanFileName("..\\..\\Windows\\evil?.exe"))
        assertEquals("파일", Protocol.cleanFileName("..."))
        assertEquals("보고서 최종.pdf", Protocol.cleanFileName("  보고서 최종.pdf  "))
        val long = "가".repeat(200) + ".pdf"
        assertEquals(120, Protocol.cleanFileName(long).length)
        assertTrue(Protocol.cleanFileName(long).endsWith(".pdf"))
        assertEquals("application/pdf", Protocol.cleanMime("Application/PDF"))
        assertEquals("application/octet-stream", Protocol.cleanMime("text/html; charset=utf-8"))
        Protocol.validateContent("application/pdf", byteArrayOf(1, 2, 3), "a.pdf")
        assertThrows(IllegalArgumentException::class.java) { Protocol.validateContent("application/pdf", byteArrayOf(1), "a/../b.pdf") }
        assertThrows(IllegalArgumentException::class.java) { Protocol.validateContent("application/pdf", byteArrayOf(1)) }
    }

    @Test fun jpegSizeAndType() {
        val jpeg = byteArrayOf(0xFF.toByte(), 0xD8.toByte(), 0xFF.toByte(), 0xE0.toByte(), 0, 4, 1, 2,
            0xFF.toByte(), 0xC0.toByte(), 0, 17, 8, 0, 40, 0, 64, 3, 1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1, 0xFF.toByte(), 0xD9.toByte())
        assertEquals(64 to 40, Protocol.jpegSize(jpeg))
        assertEquals("image/jpeg", Protocol.imageMime(jpeg))
        Protocol.validateContent("image/jpeg", jpeg)
        assertThrows(IllegalArgumentException::class.java) { Protocol.validateContent("image/gif", jpeg) }
        assertThrows(IllegalArgumentException::class.java) { Protocol.validateContent("image/jpeg", "not a jpeg".toByteArray()) }
    }

    @Test fun historyLimitCanBeLowered() {
        val h = History(Files.createTempDirectory("limit").toFile())
        repeat(20) { h.add(Clip(java.util.UUID.randomUUID().toString(), "x", "기기", 0, "text/plain", "t $it".toByteArray())) }
        h.togglePin(h.items(HistoryKind.Text).last().id)
        h.limit = { if (it == HistoryKind.Text) 5 else 50 }
        h.enforce()
        assertEquals(5, h.items(HistoryKind.Text).count { !it.pinned })
        assertTrue(h.items(HistoryKind.Text).any { it.pinned })
        h.limit = { 0 }
        assertNull(h.add(Clip(java.util.UUID.randomUUID().toString(), "x", "기기", 0, "text/plain", "none".toByteArray())))
    }

    @Test fun historyKeepsFiftyPerKind() {
        val dir = Files.createTempDirectory("history").toFile()
        val h = History(dir)
        repeat(60) { h.add(Clip(java.util.UUID.randomUUID().toString(), "x", "기기", 0, "text/plain", "item $it".toByteArray())) }
        assertEquals(History.MAX_PER_KIND, h.items(HistoryKind.Text).size)
        assertEquals("item 59", h.items(HistoryKind.Text)[0].text)
        val pinned = h.items(HistoryKind.Text).last()
        h.togglePin(pinned.id)
        h.add(Clip(java.util.UUID.randomUUID().toString(), "x", "기기", 0, "text/plain", "newest".toByteArray()))
        assertTrue(h.items(HistoryKind.Text).any { it.id == pinned.id })
        assertEquals(h.items(HistoryKind.Text).size, History(dir).items(HistoryKind.Text).size)
    }
}
