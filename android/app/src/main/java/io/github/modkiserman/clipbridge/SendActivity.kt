package io.github.modkiserman.clipbridge

import android.content.Intent
import android.os.Bundle
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.lifecycle.lifecycleScope
import kotlinx.coroutines.launch

/**
 * Invisible activity that sends right away and closes. It is opened by
 * the "클립보드 보내기" button in the notification (Android only lets an app that is in front read the clipboard)
 * and by "ClipBridge로 보내기" in the text selection menu.
 */
class SendActivity : ComponentActivity() {
    private var done = false

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val text = intent?.takeIf { it.action == Intent.ACTION_PROCESS_TEXT }?.getCharSequenceExtra(Intent.EXTRA_PROCESS_TEXT)?.toString()
        if (text != null) {
            done = true
            val app = App.of(this)
            val ok = text.isNotEmpty() && app.share("text/plain", text.toByteArray())
            Toast.makeText(this, if (ok) "연결된 기기로 보내는 중입니다." else app.sendStatus.value, Toast.LENGTH_SHORT).show()
            finish()
        }
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        if (!hasFocus || done) return
        done = true
        lifecycleScope.launch {
            val message = App.of(this@SendActivity).captureClipboard(manual = true)
            Toast.makeText(this@SendActivity, message ?: "보냈습니다.", Toast.LENGTH_SHORT).show()
            finish()
        }
    }
}
