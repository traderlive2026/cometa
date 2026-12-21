package br.com.cometa.app

import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageInstaller
import android.os.Build
import org.json.JSONObject
import java.net.HttpURLConnection
import java.net.URL

/**
 * Atualização pelo GitHub Releases. Só consulta quando o app é aberto, no máximo a cada 12 horas.
 * O Android recusa sozinho qualquer versão que não tenha a mesma assinatura desta.
 */
object Updater {
    class Release(val version: String, val url: String, val size: Long)
    private var failed: ((String) -> Unit)? = null

    fun newer(a: String, b: String): Boolean {
        val x = a.split(".").map { it.toIntOrNull() ?: 0 }; val y = b.split(".").map { it.toIntOrNull() ?: 0 }
        for (i in 0..2) { val d = (x.getOrElse(i) { 0 }) - (y.getOrElse(i) { 0 }); if (d != 0) return d > 0 }
        return false
    }

    private fun open(u: String) = (URL(u).openConnection() as HttpURLConnection).apply {
        connectTimeout = 8000; readTimeout = 20000; setRequestProperty("User-Agent", "Cometa/${BuildConfig.VERSION_NAME}")
        if (responseCode != 200) throw java.io.IOException("resposta $responseCode")
    }

    fun check(c: Context, now: Boolean, result: (Release?) -> Unit) {
        val app = c.applicationContext
        if (BuildConfig.REPO.isEmpty()) { if (now) result(null); return }
        if (!now && System.currentTimeMillis() - Store.checked(app) < 12 * 3600_000L) return
        Thread {
            val r = runCatching {
                val j = JSONObject(open("https://api.github.com/repos/${BuildConfig.REPO}/releases/latest").inputStream.bufferedReader().use { it.readText() })
                Store.checked(app, System.currentTimeMillis())
                val v = j.getString("tag_name").removePrefix("v"); val a = j.getJSONArray("assets")
                (0 until a.length()).map { a.getJSONObject(it) }.firstOrNull { it.getString("name").endsWith(".apk") && newer(v, BuildConfig.VERSION_NAME) }
                    ?.let { Release(v, it.getString("browser_download_url"), it.getLong("size")) }
            }.getOrNull()
            if (now || r != null) Hub.main.post { result(r) }
        }.start()
    }

    /** Baixa direto para o instalador do Android, sem guardar cópia. */
    fun install(c: Context, r: Release, fail: (String) -> Unit) {
        val app = c.applicationContext; failed = fail
        Thread {
            try {
                val pi = app.packageManager.packageInstaller
                val p = PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL).apply {
                    setAppPackageName(app.packageName); setSize(r.size)
                    if (Build.VERSION.SDK_INT >= 31) setRequireUserAction(PackageInstaller.SessionParams.USER_ACTION_NOT_REQUIRED)
                }
                val id = pi.createSession(p)
                pi.openSession(id).use { s ->
                    s.openWrite("cometa", 0, r.size).use { o -> open(r.url).inputStream.use { it.copyTo(o, 1 shl 16) }; s.fsync(o) }
                    val f = PendingIntent.FLAG_UPDATE_CURRENT or if (Build.VERSION.SDK_INT >= 31) PendingIntent.FLAG_MUTABLE else 0
                    s.commit(PendingIntent.getBroadcast(app, id, Intent(app, InstallReceiver::class.java), f).intentSender)
                }
            } catch (e: Exception) { report("Verifique a internet e tente de novo.") }
        }.start()
    }

    fun report(m: String) { Hub.main.post { failed?.invoke(m); failed = null } }
}

class InstallReceiver : BroadcastReceiver() {
    @Suppress("DEPRECATION")
    override fun onReceive(c: Context, i: Intent) {
        when (i.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE)) {
            PackageInstaller.STATUS_PENDING_USER_ACTION ->
                i.getParcelableExtra<Intent>(Intent.EXTRA_INTENT)?.let { c.startActivity(it.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) }
            PackageInstaller.STATUS_SUCCESS -> {}
            else -> Updater.report("O Android não aceitou a instalação.")
        }
    }
}
