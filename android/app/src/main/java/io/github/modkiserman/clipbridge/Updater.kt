package io.github.modkiserman.clipbridge

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONObject
import java.net.HttpURLConnection
import java.net.URL

data class Release(val version: String, val tag: String, val page: String, val apkUrl: String?)

/** Checks GitHub Releases for a newer app version. */
object Updater {
    const val REPOSITORY = "modkiserman-dev/Clipbridge"
    const val RELEASES_PAGE = "https://github.com/$REPOSITORY/releases/latest"

    fun parse(tag: String): List<Int>? {
        val t = tag.trimStart('v', 'V')
        if (t.contains('-')) return null
        val parts = t.split('.').map { it.toIntOrNull() ?: return null }
        return (parts + listOf(0, 0, 0)).take(3)
    }

    fun newer(a: List<Int>, b: List<Int>): Boolean {
        for (i in 0 until 3) if (a[i] != b[i]) return a[i] > b[i]
        return false
    }

    suspend fun check(current: String): Release? = withContext(Dispatchers.IO) {
        val c = URL("https://api.github.com/repos/$REPOSITORY/releases/latest").openConnection() as HttpURLConnection
        try {
            c.connectTimeout = 15_000
            c.readTimeout = 15_000
            c.setRequestProperty("Accept", "application/vnd.github+json")
            c.setRequestProperty("User-Agent", "ClipBridge-Android/$current")
            if (c.responseCode != 200) return@withContext null
            val o = JSONObject(c.inputStream.bufferedReader().readText())
            val tag = o.getString("tag_name")
            val latest = parse(tag) ?: return@withContext null
            val mine = parse(current) ?: return@withContext null
            if (!newer(latest, mine)) return@withContext null
            val assets = o.optJSONArray("assets")
            var apk: String? = null
            if (assets != null) for (i in 0 until assets.length()) {
                val a = assets.getJSONObject(i)
                if (a.optString("name") == "ClipBridge.apk") apk = a.optString("browser_download_url")
            }
            Release(latest.joinToString("."), tag, o.optString("html_url", RELEASES_PAGE), apk)
        } finally { c.disconnect() }
    }
}
