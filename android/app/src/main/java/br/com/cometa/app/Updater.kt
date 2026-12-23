package br.com.cometa.app

import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.content.pm.PackageInstaller
import android.os.Build
import android.provider.MediaStore
import java.net.HttpURLConnection
import java.net.URL

/**
 * Atualização pelo GitHub Releases. Só consulta quando a pessoa toca em "Procurar atualização": nada roda sozinho.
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
    fun check(result: (new: Release?, reached: Boolean) -> Unit) {
        if (BuildConfig.REPO.isEmpty()) { result(null, false); return }
        val tv = BuildConfig.TV || (Build.VERSION.SDK_INT >= 30 && onTv)
        Thread {
            val base = "https://github.com/${BuildConfig.REPO}/releases"
            val v = runCatching {
                val h = URL("$base/latest").openConnection() as HttpURLConnection
                h.requestMethod = "HEAD"; h.instanceFollowRedirects = false; h.useCaches = false; h.connectTimeout = 8000; h.readTimeout = 15000
                try { h.responseCode; h.getHeaderField("Location")?.substringAfterLast("/tag/v", "")?.takeIf { VERSION.matches(it) } } finally { h.disconnect() }
            }.getOrNull()
            // Na TV que ainda está com o pacote comum, a mesma versão também serve: é a troca para o de TV.
            val change = tv && !BuildConfig.TV && v != null && !newer(BuildConfig.VERSION_NAME, v)
            val r = if (v != null && (change || newer(v, BuildConfig.VERSION_NAME))) Release(v, "$base/download/v$v/Cometa-${if (tv) "TV-" else ""}$v.apk") else null
            Hub.main.post { result(r, v != null) }
        }.start()
    }
    /** Preenchido ao abrir o app: este aparelho é uma TV. */
    var onTv = false
    private val VERSION = Regex("\\d+(\\.\\d+){1,2}")

    private const val APK = "Cometa-atualizacao.apk"
    private var last: Release? = null
    private fun classic() = Build.VERSION.SDK_INT >= 29 &&
        listOf("xiaomi", "redmi", "poco").any { it == Build.MANUFACTURER.lowercase() || it == Build.BRAND.lowercase() }

    /** Apaga o pacote da atualização anterior. */
    fun clean(c: Context) {
        if (Build.VERSION.SDK_INT >= 29) runCatching {
            c.contentResolver.delete(MediaStore.Downloads.EXTERNAL_CONTENT_URI, "_display_name LIKE 'Cometa-atualizacao%'", null)
        }
    }

    fun install(c: Context, r: Release, fail: (String) -> Unit) { failed = fail; last = r; if (classic()) byHand(c, r) else direct(c, r) }

    /** Outro caminho, para quem recusa o direto (Xiaomi, por exemplo): baixa e abre o instalador do Android. */
    @android.annotation.TargetApi(29)
    fun byHand(c: Context, r: Release) {
        val app = c.applicationContext
        Thread {
            try {
                clean(app)
                val q = app.contentResolver; val type = "application/vnd.android.package-archive"
                val u = q.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, ContentValues().apply {
                    put(MediaStore.MediaColumns.DISPLAY_NAME, APK); put(MediaStore.MediaColumns.MIME_TYPE, type); put(MediaStore.MediaColumns.IS_PENDING, 1)
                })!!
                val web = open(r.url)
                val n = q.openOutputStream(u)!!.use { o -> web.inputStream.use { it.copyTo(o, 1 shl 16) } }
                if (web.contentLengthLong > 0 && n != web.contentLengthLong) throw java.io.IOException("veio pela metade")
                q.update(u, ContentValues().apply { put(MediaStore.MediaColumns.IS_PENDING, 0) }, null, null)
                val i = Intent(Intent.ACTION_VIEW).setDataAndType(u, type).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_GRANT_READ_URI_PERMISSION)
                // Acesso fixo: o instalador troca de tela antes de ler e perderia o acesso comum.
                app.packageManager.queryIntentActivities(i, 0).map { it.activityInfo.packageName }.distinct()
                    .forEach { runCatching { app.grantUriPermission(it, u, Intent.FLAG_GRANT_READ_URI_PERMISSION) } }
                Hub.main.post {
                    runCatching { app.startActivity(i) }
                        .onSuccess { failed?.invoke(""); failed = null }
                        .onFailure { report("Abra o arquivo $APK na pasta Downloads.") }
                }
            } catch (e: Exception) { report("Verifique a internet e tente de novo.") }
        }.start()
    }
    /** O caminho direto foi recusado: tenta o outro uma vez. */
    fun refused(c: Context, status: Int) {
        val r = last; last = null
        if (r != null && Build.VERSION.SDK_INT >= 29 && status != PackageInstaller.STATUS_FAILURE_ABORTED) byHand(c, r)
        else report(if (status == PackageInstaller.STATUS_FAILURE_ABORTED) "A instalação foi cancelada." else "O Android não aceitou (motivo $status).")
    }

    /** Baixa direto para o instalador do Android, sem guardar cópia. */
    private fun direct(c: Context, r: Release) {
        val app = c.applicationContext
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
            else -> Updater.refused(c, i.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE))
        }
    }
}
