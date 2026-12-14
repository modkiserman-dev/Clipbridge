package io.github.modkiserman.clipbridge

import io.github.modkiserman.clipbridge.core.NtfyRelay
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Assert.assertTrue
import org.junit.Test
import java.net.InetAddress
import java.net.ServerSocket
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit

class RelayTest {
    /**
     * A live stream that is between keepalives must close as soon as it is cancelled. It used to wait for the
     * next line from the server (up to 45 seconds on ntfy.sh), which held up finishing a pairing.
     */
    @Test fun cancellingAStreamEndsItAtOnce() = runBlocking {
        val release = CountDownLatch(1)
        val server = ServerSocket(0, 1, InetAddress.getByName("127.0.0.1"))
        Thread {
            try {
                server.accept().use { socket ->
                    val input = socket.getInputStream().bufferedReader()
                    while (!input.readLine().isNullOrEmpty()) { } // Request headers.
                    val out = socket.getOutputStream()
                    out.write("HTTP/1.1 200 OK\r\nContent-Type: application/x-ndjson\r\nConnection: close\r\n\r\n".toByteArray())
                    out.write("{\"event\":\"message\",\"id\":\"a1\",\"message\":\"x\"}\n".toByteArray())
                    out.flush()
                    release.await(30, TimeUnit.SECONDS) // Silent, like ntfy between keepalives.
                }
            } catch (_: Exception) { }
        }.apply { isDaemon = true }.start()
        try {
            val relay = NtfyRelay("test")
            val got = CompletableDeferred<Unit>()
            val job = launch(Dispatchers.IO) { relay.subscribe("http://127.0.0.1:${server.localPort}", "t", "1m") { got.complete(Unit) } }
            withTimeout(10_000) { got.await() }
            val started = System.nanoTime()
            withTimeout(5_000) { job.cancelAndJoin() }
            val ms = (System.nanoTime() - started) / 1_000_000
            assertTrue("cancel took $ms ms", ms < 3_000)
        } finally {
            release.countDown()
            server.close()
        }
    }
}
