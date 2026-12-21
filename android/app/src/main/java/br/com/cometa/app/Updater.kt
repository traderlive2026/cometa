package br.com.cometa.app

import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageInstaller
import android.os.Build
import java.net.HttpURLConnection
import java.net.URL

/**
 * Atualização pelo GitHub Releases. Só consulta quando o app é aberto, no máximo a cada 12 horas.
 * O Android recusa sozinho qualquer versão que não tenha a mesma assinatura desta.
 */
object Updater {
    class Release(val version: String, val url: String)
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

    /**
     * Pergunta pela página comum do GitHub, que redireciona para a versão mais nova.
     * A API tem limite de 60 consultas por hora por internet, e muita gente divide o mesmo endereço.
     */
    fun check(c: Context, now: Boolean, result: (new: Release?, reached: Boolean) -> Unit) {
        val app = c.applicationContext
        if (BuildConfig.REPO.isEmpty()) { if (now) result(null, false); return }
        if (!now && System.currentTimeMillis() - Store.checked(app) < 12 * 3600_000L) return
        Thread {
            val base = "https://github.com/${BuildConfig.REPO}/releases"
            val v = runCatching {
                val h = URL("$base/latest").openConnection() as HttpURLConnection
                h.requestMethod = "HEAD"; h.instanceFollowRedirects = false; h.useCaches = false; h.connectTimeout = 8000; h.readTimeout = 15000
                try { h.responseCode; h.getHeaderField("Location")?.substringAfterLast("/tag/v", "")?.takeIf { VERSION.matches(it) } } finally { h.disconnect() }
            }.getOrNull()
            if (v != null) Store.checked(app, System.currentTimeMillis())
            val r = if (v != null && newer(v, BuildConfig.VERSION_NAME)) Release(v, "$base/download/v$v/Cometa-$v.apk") else null
            if (now || r != null) Hub.main.post { result(r, v != null) }
        }.start()
    }
    private val VERSION = Regex("\\d+(\\.\\d+){1,2}")

    /** Baixa direto para o instalador do Android, sem guardar cópia. */
    fun install(c: Context, r: Release, fail: (String) -> Unit) {
        val app = c.applicationContext; failed = fail
        Thread {
            try {
                val web = open(r.url); val size = web.contentLengthLong
                val pi = app.packageManager.packageInstaller
                val p = PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL).apply {
                    setAppPackageName(app.packageName); if (size > 0) setSize(size)
                    if (Build.VERSION.SDK_INT >= 31) setRequireUserAction(PackageInstaller.SessionParams.USER_ACTION_NOT_REQUIRED)
                }
                val id = pi.createSession(p)
                pi.openSession(id).use { s ->
                    s.openWrite("cometa", 0, size).use { o -> web.inputStream.use { it.copyTo(o, 1 shl 16) }; s.fsync(o) }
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
