package br.com.cometa.app

import android.content.ContentValues
import android.content.Context
import android.net.Uri
import android.os.Environment
import android.provider.MediaStore
import android.provider.OpenableColumns
import android.webkit.MimeTypeMap
import java.io.FileOutputStream
import java.io.IOException

object Files {
    fun items(c: Context, uris: List<Uri>): List<Item> = uris.filter { it.scheme == "content" }.map { u ->
        var name: String? = null; var size = -1L
        runCatching {
            c.contentResolver.query(u, arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE), null, null, null)?.use {
                if (it.moveToFirst()) { name = it.getString(0); if (!it.isNull(1)) size = it.getLong(1) }
            }
        }
        // O tamanho anunciado por alguns apps é errado; o do arquivo aberto é o que vale.
        runCatching { c.contentResolver.openAssetFileDescriptor(u, "r")?.use { size = it.length } }
        if (name == null) {
            val ext = MimeTypeMap.getSingleton().getExtensionFromMimeType(c.contentResolver.getType(u))
            name = "arquivo" + if (ext != null) ".$ext" else ""
        }
        Item(name!!.replace('/', '-'), size) { c.contentResolver.openInputStream(u) ?: throw IOException("sem acesso") }
    }

    /** Grava em Downloads. Fotos e vídeos aparecem também na galeria. Não precisa de permissão. */
    fun sink(c: Context) = Sink { path, size, into ->
        if (android.os.Build.VERSION.SDK_INT < 29 && into == null) return@Sink Browse.target(c, "Download", path)
        if (into != null) return@Sink Browse.target(c, into, path)
        val r = c.contentResolver
        val name = path.substringAfterLast('/'); val dir = path.substringBeforeLast('/', "")
        val v = ContentValues().apply {
            put(MediaStore.MediaColumns.DISPLAY_NAME, name)
            put(MediaStore.MediaColumns.MIME_TYPE, MimeTypeMap.getSingleton()
                .getMimeTypeFromExtension(name.substringAfterLast('.', "").lowercase()) ?: "application/octet-stream")
            put(MediaStore.MediaColumns.RELATIVE_PATH, Environment.DIRECTORY_DOWNLOADS + if (dir.isEmpty()) "" else "/$dir")
            put(MediaStore.MediaColumns.IS_PENDING, 1)
            if (size > 0) put(MediaStore.MediaColumns.SIZE, size)
        }
        val u = r.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, v) ?: throw IOException("sem espaço")
        val fd = try { r.openFileDescriptor(u, "w")!! } catch (e: Exception) { r.delete(u, null, null); throw e }
        val o = FileOutputStream(fd.fileDescriptor)
        object : Target {
            override fun write(b: ByteArray, off: Int, len: Int) = o.write(b, off, len)
            override fun commit() {
                fd.close()
                r.update(u, ContentValues().apply { put(MediaStore.MediaColumns.IS_PENDING, 0) }, null, null)
            }
            override fun abort() { runCatching { fd.close() }; r.delete(u, null, null) }
        }
    }
}
