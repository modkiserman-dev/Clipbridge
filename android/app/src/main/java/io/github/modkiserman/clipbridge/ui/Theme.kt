package io.github.modkiserman.clipbridge.ui

import android.os.Build
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.dynamicDarkColorScheme
import androidx.compose.material3.dynamicLightColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import io.github.modkiserman.clipbridge.App
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext

val Blue = Color(0xFF2563EB)
val Online = Color(0xFF16A34A)
val Warning = Color(0xFFD97706)
val Danger = Color(0xFFDC2626)

@Composable
fun ClipBridgeTheme(app: App? = null, content: @Composable () -> Unit) {
    val mode = app?.themeMode?.collectAsState()?.value ?: "system"
    val dark = when (mode) { "dark" -> true; "light" -> false; else -> isSystemInDarkTheme() }
    val context = LocalContext.current
    val colors = when {
        Build.VERSION.SDK_INT >= 31 -> if (dark) dynamicDarkColorScheme(context) else dynamicLightColorScheme(context)
        dark -> darkColorScheme(primary = Color(0xFF93B4FF))
        else -> lightColorScheme(primary = Blue, background = Color(0xFFF5F6F8), surface = Color.White)
    }
    MaterialTheme(colorScheme = colors, content = content)
}

fun ago(ms: Long): String {
    val s = (System.currentTimeMillis() - ms) / 1000
    return when {
        s < 60 -> "방금"
        s < 3600 -> "${s / 60}분 전"
        s < 86400 -> "${s / 3600}시간 전"
        else -> java.text.SimpleDateFormat("M월 d일 HH:mm", java.util.Locale.KOREA).format(java.util.Date(ms))
    }
}
