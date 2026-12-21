package br.com.cometa.app

import android.content.Context
import android.content.SharedPreferences
import android.util.Base64
import org.json.JSONObject

/** Aparelhos autorizados, no espaço privado do app (fora de qualquer backup). */
class Mac(val peer: Peer, val host: String?, val port: Int) { val hex get() = peer.id.hex() }

fun ByteArray.hex() = joinToString("") { "%02x".format(it) }

object Store {
    private fun p(c: Context): SharedPreferences = c.getSharedPreferences("cometa", Context.MODE_PRIVATE)
    private fun b64(b: ByteArray) = Base64.encodeToString(b, Base64.NO_WRAP)

    fun myId(c: Context): ByteArray {
        p(c).getString("eu", null)?.let { return Base64.decode(it, Base64.NO_WRAP) }
        return Crypt.random(16).also { p(c).edit().putString("eu", b64(it)).commit() }
    }

    fun macs(c: Context): List<Mac> = p(c).all.filterKeys { it.startsWith("mac-") }.map { (_, v) ->
        val j = JSONObject(v as String)
        Mac(Peer(Base64.decode(j.getString("id"), 0), j.getString("nome"), Base64.decode(j.getString("chave"), 0)),
            j.optString("host").ifEmpty { null }, j.optInt("porta"))
    }

    fun save(c: Context, m: Mac) {
        val j = JSONObject().put("id", b64(m.peer.id)).put("nome", m.peer.name).put("chave", b64(m.peer.key))
            .put("host", m.host ?: "").put("porta", m.port)
        p(c).edit().putString("mac-" + m.hex, j.toString()).apply()
    }

    fun forget(c: Context, hex: String) = p(c).edit().remove("mac-$hex").apply()

    fun last(c: Context): String? = p(c).getString("ultimo", null)
    fun last(c: Context, hex: String) = p(c).edit().putString("ultimo", hex).apply()
    fun checked(c: Context): Long = p(c).getLong("atualizacao", 0)
    fun checked(c: Context, t: Long) = p(c).edit().putLong("atualizacao", t).apply()
}
