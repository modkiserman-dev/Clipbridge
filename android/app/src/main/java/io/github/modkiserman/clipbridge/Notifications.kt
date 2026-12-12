package io.github.modkiserman.clipbridge

import android.Manifest
import android.app.Notification
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import io.github.modkiserman.clipbridge.core.Clip

object Notifications {
    const val SERVICE_ID = 1
    private const val RECEIVED_ID = 2

    private fun openApp(context: Context, page: String? = null): PendingIntent =
        PendingIntent.getActivity(context, page.hashCode(), Intent(context, MainActivity::class.java).apply {
            flags = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP
            page?.let { putExtra(MainActivity.EXTRA_PAGE, it) }
        }, PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)

    fun service(context: Context, text: String): Notification =
        NotificationCompat.Builder(context, App.CHANNEL_SERVICE)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle("ClipBridge 실행 중")
            .setContentText(text)
            .addAction(0, "클립보드 보내기", PendingIntent.getActivity(context, 7, Intent(context, SendActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK), PendingIntent.FLAG_IMMUTABLE))
            .setOngoing(true)
            .setSilent(true)
            .setPriority(NotificationCompat.PRIORITY_MIN)
            .setContentIntent(openApp(context))
            .build()

    /** A received file: tapping the notification opens it. */
    fun fileReceived(context: Context, from: String, saved: Files.Saved, hideName: Boolean = false) {
        if (context.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) return
        val open = android.app.PendingIntent.getActivity(context, saved.uri.hashCode(), Files.openIntent(saved),
            android.app.PendingIntent.FLAG_IMMUTABLE or android.app.PendingIntent.FLAG_UPDATE_CURRENT)
        val n = NotificationCompat.Builder(context, App.CHANNEL_RECEIVED)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle("${from}에서 파일 받음")
            .setContentText((if (hideName) "" else "${saved.name} · ") + "받은 파일 폴더에 저장했습니다.")
            .setAutoCancel(true)
            .setBadgeIconType(NotificationCompat.BADGE_ICON_NONE)
            .setContentIntent(open)
            .build()
        NotificationManagerCompat.from(context).notify(saved.uri.hashCode(), n)
    }

    fun received(context: Context, clip: Clip, copied: Boolean) {
        if (context.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) return
        val body = if (clip.isImage) (if (copied) "이미지가 클립보드에 복사되었습니다." else "이미지를 받았습니다.")
        else clip.text().replace('\n', ' ').take(120)
        val n = NotificationCompat.Builder(context, App.CHANNEL_RECEIVED)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle("${clip.fromName}에서 받음")
            .setContentText(body)
            .setAutoCancel(true)
            .setBadgeIconType(NotificationCompat.BADGE_ICON_NONE)
            .setContentIntent(openApp(context, "history"))
            .build()
        NotificationManagerCompat.from(context).notify(RECEIVED_ID, n)
    }
}
