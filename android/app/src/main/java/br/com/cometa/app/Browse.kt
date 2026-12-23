package br.com.cometa.app

import android.Manifest
import android.app.Activity
import android.content.ContentResolver
import android.content.ContentUris
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.Bitmap
import android.media.MediaScannerConnection
import android.media.ThumbnailUtils
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Environment
import android.provider.MediaStore
import android.provider.Settings
import android.util.Size
import org.json.JSONArray
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.IOException

/** Mostra as fotos e as pastas do celular no Mac. Só trabalha quando o Mac pede. */
object Browse {
    private val root: File by lazy { Environment.getExternalStorageDirectory().canonicalFile }
    /** Pasta do último recebimento, quando o Mac escolheu uma. */
    @Volatile var into: String? = null

    private fun allFiles() = Build.VERSION.SDK_INT >= 30 && !BuildConfig.TV
    fun allowed(c: Context) = if (allFiles()) Environment.isExternalStorageManager()
        else c.checkSelfPermission(Manifest.permission.WRITE_EXTERNAL_STORAGE) == PackageManager.PERMISSION_GRANTED

    fun request(a: Activity) {
        if (!allFiles()) { a.requestPermissions(arrayOf(Manifest.permission.READ_EXTERNAL_STORAGE, Manifest.permission.WRITE_EXTERNAL_STORAGE), 3); return }
        runCatching { a.startActivity(Intent(Settings.ACTION_MANAGE_APP_ALL_FILES_ACCESS_PERMISSION, Uri.parse("package:" + a.packageName))) }
            .onFailure { runCatching { a.startActivity(Intent(Settings.ACTION_MANAGE_ALL_FILES_ACCESS_PERMISSION)) } }
    }

    /** O caminho vem da rede: nunca sai do armazenamento comum. */
    private fun file(path: String): File {
        val f = File(root, path).canonicalFile
        if (f != root && !f.path.startsWith(root.path + "/")) throw IOException("fora do armazenamento")
        return f
    }

    fun answer(c: Context, op: Int, body: ByteArray, send: (List<Item>) -> Unit): Pair<Int, ByteArray> {
        val q = JSONObject(String(body))
        return 0 to when (op) {
            1 -> list(q.getString("p"), q.optInt("o")).toString().toByteArray()
            2 -> gallery(c, q.optInt("o")).toString().toByteArray()
            3 -> thumb(c, q.optString("p"), q.optLong("i"), q.optInt("m") == 1, q.optInt("z", 240).coerceIn(64, 512))
            4 -> pull(q.getJSONArray("i"), send).toString().toByteArray()
            5 -> delete(c, q.getJSONArray("p")).toString().toByteArray()
            6 -> { rename(c, q.getString("p"), q.getString("n")); "{}".toByteArray() }
            else -> return 2 to ByteArray(0)
        }
    }

    private const val PAGE = 400
    private fun page(e: JSONArray, next: Int) = JSONObject().put("e", e).put("o", next)

    private fun list(path: String, from: Int): JSONObject {
        val d = file(path); val all = d.listFiles() ?: throw IOException("sem acesso")
        val l = all.filter { !it.name.startsWith(".") }.map { it to it.isDirectory }
            .sortedWith(compareBy<Pair<File, Boolean>> { !it.second }.thenBy(String.CASE_INSENSITIVE_ORDER) { it.first.name })
        val e = JSONArray()
        l.drop(from).take(PAGE).forEach { (f, dir) ->
            e.put(JSONObject().put("n", f.name).put("t", f.lastModified() / 1000).also { if (dir) it.put("d", 1) else it.put("s", f.length()) })
        }
        return page(e, if (from + PAGE < l.size) from + PAGE else -1)
    }

    @Suppress("DEPRECATION")
    private fun gallery(c: Context, from: Int): JSONObject {
        val m = MediaStore.Files.FileColumns.MEDIA_TYPE
        val a = Bundle().apply {
            putString(ContentResolver.QUERY_ARG_SQL_SELECTION, "$m=1 OR $m=3")
            putString(ContentResolver.QUERY_ARG_SQL_SORT_ORDER, "date_added DESC, _id DESC" + if (Build.VERSION.SDK_INT < 30) " LIMIT $PAGE OFFSET $from" else "")
            if (Build.VERSION.SDK_INT >= 30) { putInt(ContentResolver.QUERY_ARG_LIMIT, PAGE); putInt(ContentResolver.QUERY_ARG_OFFSET, from) }
        }
        val e = JSONArray(); var seen = 0
        c.contentResolver.query(MediaStore.Files.getContentUri("external"), arrayOf("_id", "_data", "_size", "date_added", m, "duration"), a, null)?.use {
            while (it.moveToNext()) {
                seen++
                val p = it.getString(1) ?: continue
                if (!p.startsWith(root.path + "/")) continue
                e.put(JSONObject().put("i", it.getLong(0)).put("p", p.substring(root.path.length + 1)).put("n", p.substringAfterLast('/'))
                    .put("s", it.getLong(2)).put("t", it.getLong(3)).also { j -> if (it.getInt(4) == 3) j.put("v", it.getLong(5)) })
            }
        }
        return page(e, if (seen == PAGE) from + PAGE else -1)
    }

    private fun thumb(c: Context, path: String, id: Long, video: Boolean, z: Int): ByteArray {
        val s = Size(z, z)
        if (Build.VERSION.SDK_INT < 29) throw IOException("sem miniatura")
        val b = (if (id > 0) runCatching { c.contentResolver.loadThumbnail(ContentUris.withAppendedId(if (video) MediaStore.Video.Media.EXTERNAL_CONTENT_URI else MediaStore.Images.Media.EXTERNAL_CONTENT_URI, id), s, null) }.getOrNull() else null)
            ?: file(path).let { f -> runCatching { ThumbnailUtils.createImageThumbnail(f, s, null) }.getOrElse { ThumbnailUtils.createVideoThumbnail(f, s, null) } }
        // Miniaturas guardadas pelo Android podem vir maiores que o pedido.
        val k = z.toFloat() / minOf(b.width, b.height)
        val r = if (k < .8f) Bitmap.createScaledBitmap(b, (b.width * k).toInt().coerceAtLeast(1), (b.height * k).toInt().coerceAtLeast(1), true) else b
        return ByteArrayOutputStream(16384).also { r.compress(Bitmap.CompressFormat.JPEG, 78, it) }.toByteArray()
    }

    /** Manda para o Mac o que ele puxou. Cada item volta com o número que o Mac deu a ele. */
    private fun pull(l: JSONArray, send: (List<Item>) -> Unit): JSONObject {
        val items = ArrayList<Item>(); val missing = JSONArray(); val empty = JSONArray()
        for (n in 0 until l.length()) {
            val j = l.getJSONObject(n); val k = j.optInt("k"); val f = runCatching { file(j.getString("p")) }.getOrNull()
            fun add(x: File, name: String) { items.add(Item(if (k > 0) tagged("$k", name) else name, x.length()) { x.inputStream() }) }
            if (f == null || !f.exists() || f == root) missing.put(k)
            else if (f.isFile) add(f, f.name)
            else {
                val before = items.size
                f.walkTopDown().onEnter { it == f || !it.name.startsWith(".") }.filter { it.isFile && !it.name.startsWith(".") }
                    .forEach { val r = it.path.substring(f.path.length + 1); add(it, if (k > 0) r else f.name + "/" + r) }
                if (items.size == before) empty.put(k)
            }
        }
        if (items.isNotEmpty()) send(items)
        return JSONObject().put("f", missing).put("v", empty)
    }

    private const val TRASH = "Lixeira do Cometa"
    /** Um item que existe, nunca o armazenamento inteiro. */
    private fun item(path: String): File = file(path).also { if (it == root || !it.exists()) throw IOException("não existe") }
    private fun free(dir: File, want: File): File {
        var f = File(dir, want.name); var n = 1
        while (f.exists()) { n++; f = File(dir, want.nameWithoutExtension + " ($n)" + if (want.extension.isEmpty()) "" else "." + want.extension) }
        return f
    }
    private fun scan(c: Context, vararg f: File) = MediaScannerConnection.scanFile(c, f.map { it.path }.toTypedArray(), null, null)

    /** Apagar leva para a pasta "Lixeira do Cometa", para dar para desfazer. O que já está nela some de vez. */
    private fun trash(c: Context, f: File) {
        val bin = File(root, TRASH)
        if (f == bin || f.path.startsWith(bin.path + "/")) { if (!f.deleteRecursively()) throw IOException("não apagou") }
        else {
            bin.mkdirs()
            if (!f.renameTo(free(bin, f))) throw IOException("não apagou")
        }
        scan(c, f)
    }
    private fun delete(c: Context, paths: JSONArray): JSONObject {
        val failed = JSONArray()
        for (n in 0 until paths.length()) runCatching { trash(c, item(paths.getString(n))) }.onFailure { failed.put(n) }
        return JSONObject().put("f", failed)
    }
    private fun rename(c: Context, path: String, name: String) {
        val f = item(path)
        if (name.isEmpty() || name.startsWith(".") || '/' in name) throw IOException("nome inválido")
        val to = File(f.parentFile, name)
        if (to.exists() && !to.path.equals(f.path, ignoreCase = true)) throw IOException("já existe")
        if (!f.renameTo(to)) throw IOException("não renomeou")
        scan(c, f, to)
    }

    /** Grava na pasta que estava aberta no Mac. Com "=" na frente, toma o lugar do que já está lá. */
    fun target(c: Context, asked: String, name: String): Target {
        val replace = asked.startsWith("="); val folder = asked.removePrefix("=")
        if (!allowed(c)) throw IOException("sem acesso")
        val base = file(folder); val want = File(base, name); val dir = want.parentFile!!
        if (!dir.canonicalFile.path.startsWith(base.path)) throw IOException("fora da pasta")
        dir.mkdirs()
        val tmp = File(dir, ".cometa-" + java.util.UUID.randomUUID()); val o = tmp.outputStream()
        into = base.name.takeIf { base != root } ?: "principal"
        return object : Target {
            override fun write(b: ByteArray, off: Int, len: Int) = o.write(b, off, len)
            override fun commit() {
                o.close()
                if (replace && want.isFile) trash(c, want)
                val f = free(dir, want)
                if (!tmp.renameTo(f)) throw IOException("não gravou")
                MediaScannerConnection.scanFile(c, arrayOf(f.path), null, null)
            }
            override fun abort() { runCatching { o.close() }; tmp.delete() }
        }
    }
}
