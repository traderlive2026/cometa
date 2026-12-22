package br.com.cometa.app

import java.io.DataInputStream
import java.io.EOFException
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.math.BigInteger
import java.net.Socket
import java.nio.ByteBuffer
import java.security.KeyFactory
import java.security.KeyPair
import java.security.KeyPairGenerator
import java.security.MessageDigest
import java.security.SecureRandom
import java.security.interfaces.ECPublicKey
import java.security.spec.ECFieldFp
import java.security.spec.ECGenParameterSpec
import java.security.spec.ECPoint
import java.security.spec.ECPublicKeySpec
import java.util.concurrent.LinkedBlockingQueue
import javax.crypto.Cipher
import javax.crypto.KeyAgreement
import javax.crypto.Mac
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

// Núcleo sem nada do Android: roda e é testado também em uma JVM comum.

const val CHUNK = 256 * 1024
private const val MAX_FRAME = CHUNK + 1024
private val MAGIC = "PNT1".toByteArray()

class NotAuthorized : IOException("aparelho não autorizado")

class Peer(val id: ByteArray, val name: String, val key: ByteArray)

object Crypt {
    private val rng = SecureRandom()
    fun random(n: Int) = ByteArray(n).also { rng.nextBytes(it) }
    fun sha(vararg p: ByteArray): ByteArray =
        MessageDigest.getInstance("SHA-256").run { p.forEach { update(it) }; digest() }

    fun transcript(vararg p: ByteArray): ByteArray = MessageDigest.getInstance("SHA-256").run {
        p.forEach { update(ByteBuffer.allocate(4).putInt(it.size).array()); update(it) }
        digest()
    }

    fun hmac(key: ByteArray, vararg p: ByteArray): ByteArray = Mac.getInstance("HmacSHA256").run {
        init(SecretKeySpec(key, "HmacSHA256")); p.forEach { update(it) }; doFinal()
    }

    fun hkdf(ikm: ByteArray, salt: ByteArray, info: String, n: Int): ByteArray =
        hmac(hmac(salt, ikm), info.toByteArray(), byteArrayOf(1)).copyOf(n)

    fun newKeys(): KeyPair =
        KeyPairGenerator.getInstance("EC").run { initialize(ECGenParameterSpec("secp256r1")); generateKeyPair() }

    fun encode(k: KeyPair): ByteArray {
        val w = (k.public as ECPublicKey).w
        val out = ByteArray(65); out[0] = 4
        fun put(v: BigInteger, at: Int) {
            val b = v.toByteArray(); val s = maxOf(0, b.size - 32)
            System.arraycopy(b, s, out, at + 32 - (b.size - s), b.size - s)
        }
        put(w.affineX, 1); put(w.affineY, 33)
        return out
    }

    fun agree(mine: KeyPair, other: ByteArray): ByteArray {
        if (other.size != 65 || other[0] != 4.toByte()) throw IOException("chave inválida")
        val params = (mine.public as ECPublicKey).params
        val x = BigInteger(1, other.copyOfRange(1, 33)); val y = BigInteger(1, other.copyOfRange(33, 65))
        val p = (params.curve.field as ECFieldFp).p
        val right = x.pow(3).add(params.curve.a.multiply(x)).add(params.curve.b).mod(p)
        if (x >= p || y >= p || y.multiply(y).mod(p) != right) throw IOException("chave fora da curva")
        val pub = KeyFactory.getInstance("EC").generatePublic(ECPublicKeySpec(ECPoint(x, y), params))
        return KeyAgreement.getInstance("ECDH").run { init(mine.private); doPhase(pub, true); generateSecret() }
    }
}

private fun OutputStream.frame(vararg p: ByteArray) {
    val n = p.sumOf { it.size }
    val b = ByteBuffer.allocate(4 + n).putInt(n); p.forEach { b.put(it) }
    write(b.array()); flush()
}

private fun DataInputStream.frame(max: Int = 1024): ByteArray {
    val n = readInt()
    if (n < 1 || n > max) throw IOException("quadro inválido")
    return ByteArray(n).also { readFully(it) }
}

/** Autorização em andamento: mostra [code] e chama [finish] com a resposta da pessoa. */
class Pairing(private val sock: Socket, private val input: DataInputStream, private val t: ByteArray,
              val code: String, private val peer: Peer, server: Boolean = false) {
    val who get() = peer.name
    val id get() = peer.id
    private val mine = if (server) "ok-s" else "ok-c"; private val other = if (server) "ok-c" else "ok-s"
    fun finish(accept: Boolean): Peer? = sock.use {
        if (!accept) { it.getOutputStream().frame(byteArrayOf(0)); return null }
        it.getOutputStream().frame(byteArrayOf(1), Crypt.hmac(peer.key, mine.toByteArray(), t))
        it.soTimeout = 120_000
        val r = input.frame()
        val ok = r.size == 33 && r[0] == 1.toByte() &&
            MessageDigest.isEqual(r.copyOfRange(1, 33), Crypt.hmac(peer.key, other.toByteArray(), t))
        if (ok) peer else null
    }
    fun cancel() { runCatching { sock.close() } }
}

sealed class Incoming {
    class Pair(val p: Pairing) : Incoming()
    class Linked(val peer: Peer, val make: (Sink, Events) -> Link, val drop: () -> Unit) : Incoming()
}

/** O lado que é encontrado: mesmo papel do computador, para um Android falar com outro. */
object Server {
    fun accept(sock: Socket, id: ByteArray, name: String, known: (ByteArray) -> Peer?): Incoming {
        sock.soTimeout = 10_000; sock.tcpNoDelay = true
        val inp = DataInputStream(sock.getInputStream()); val out = sock.getOutputStream()
        val f1 = inp.frame()
        if (f1.size < 53 || !f1.copyOf(4).contentEquals(MAGIC)) throw IOException("não é o Cometa")
        val cid = f1.copyOfRange(5, 21); val keys = Crypt.newKeys(); val pn = Crypt.encode(keys) + Crypt.random(32)
        if (f1[4] == 1.toByte()) {
            val f2 = pn + id + name.toByteArray(); out.frame(f2)
            val f3 = inp.frame()
            if (f3.size != 97 || !MessageDigest.isEqual(Crypt.sha(f3), f1.copyOfRange(21, 53))) throw IOException("pedido inválido")
            val z = Crypt.agree(keys, f3.copyOf(65)); val t = Crypt.transcript(f1, f2, f3)
            val c = ByteBuffer.wrap(Crypt.hkdf(z, t, "cometa par codigo", 4)).int.toLong() and 0xffffffffL
            val who = String(f1, 53, f1.size - 53).filter { it.code >= 32 }.take(60).ifEmpty { "Aparelho" }
            return Incoming.Pair(Pairing(sock, inp, t, (c % 1_000_000).toString().padStart(6, '0'), Peer(cid, who, Crypt.hkdf(z, t, "cometa par chave", 32)), true))
        }
        if (f1[4] != 2.toByte() || f1.size != 118) throw IOException("pedido inválido")
        val p = known(cid) ?: run { out.frame(byteArrayOf(0)); throw NotAuthorized() }
        val t = Crypt.transcript(f1, pn)
        out.frame(pn, Crypt.hmac(p.key, "s".toByteArray(), t))
        if (!MessageDigest.isEqual(inp.frame(), Crypt.hmac(p.key, "c".toByteArray(), t))) throw NotAuthorized()
        val z = Crypt.agree(keys, f1.copyOfRange(21, 86)) + p.key
        sock.soTimeout = 0
        return Incoming.Linked(p, { s, e -> Link(sock, inp, out, Crypt.hkdf(z, t, "s2c", 32), Crypt.hkdf(z, t, "c2s", 32), s, e) }) { runCatching { sock.close() } }
    }
}

object Client {
    fun pair(sock: Socket, id: ByteArray, name: String): Pairing {
        sock.soTimeout = 10_000
        val inp = DataInputStream(sock.getInputStream()); val out = sock.getOutputStream()
        val keys = Crypt.newKeys(); val pk = Crypt.encode(keys); val n = Crypt.random(32)
        val f1 = MAGIC + byteArrayOf(1) + id + Crypt.sha(pk, n) + name.toByteArray()
        out.frame(f1)
        val f2 = inp.frame()
        if (f2.size < 113) throw IOException("resposta inválida")
        val f3 = pk + n
        out.frame(f3)
        val z = Crypt.agree(keys, f2.copyOf(65)); val t = Crypt.transcript(f1, f2, f3)
        val c = ByteBuffer.wrap(Crypt.hkdf(z, t, "cometa par codigo", 4)).int.toLong() and 0xffffffffL
        return Pairing(sock, inp, t, (c % 1_000_000).toString().padStart(6, '0'),
            Peer(f2.copyOfRange(97, 113), String(f2, 113, f2.size - 113), Crypt.hkdf(z, t, "cometa par chave", 32)))
    }

    fun connect(sock: Socket, id: ByteArray, peer: Peer, sink: Sink, ev: Events): Link {
        sock.soTimeout = 5_000; sock.tcpNoDelay = true
        val inp = DataInputStream(sock.getInputStream()); val out = sock.getOutputStream()
        val keys = Crypt.newKeys()
        val f1 = MAGIC + byteArrayOf(2) + id + Crypt.encode(keys) + Crypt.random(32)
        out.frame(f1)
        val r = inp.frame()
        if (r.size != 129) throw NotAuthorized()
        val f2 = r.copyOf(97); val t = Crypt.transcript(f1, f2)
        if (!MessageDigest.isEqual(r.copyOfRange(97, 129), Crypt.hmac(peer.key, "s".toByteArray(), t))) throw NotAuthorized()
        out.frame(Crypt.hmac(peer.key, "c".toByteArray(), t))
        val z = Crypt.agree(keys, f2.copyOf(65)) + peer.key
        sock.soTimeout = 0
        return Link(sock, inp, out, Crypt.hkdf(z, t, "c2s", 32), Crypt.hkdf(z, t, "s2c", 32), sink, ev)
    }
}

class Item(val name: String, val size: Long, val open: () -> InputStream)

interface Target {
    fun write(b: ByteArray, off: Int, len: Int)
    fun commit()
    fun abort()
}

/** [into] é a pasta do celular escolhida no Mac; nulo = lugar de sempre. */
fun interface Sink { fun create(name: String, size: Long, into: String?): Target }

interface Events {
    fun progress(sending: Boolean, name: String, index: Int, count: Int, done: Long, total: Long)
    fun finished(sending: Boolean, ok: Int, count: Int, cancelled: Boolean)
    fun closed(polite: Boolean)
    /** Pedido do Mac (ver as fotos, abrir uma pasta, puxar um arquivo). Devolve situação e conteúdo. */
    fun ask(op: Int, body: ByteArray): Pair<Int, ByteArray> = 2 to ByteArray(0)
}

/** Um nome pode vir com destino: \u0001destino\u0001nome. */
fun splitName(raw: String): Pair<String?, String> {
    val e = if (raw.startsWith('\u0001')) raw.indexOf('\u0001', 1) else -1
    return if (e < 0) null to raw else raw.substring(1, e) to raw.substring(e + 1)
}
fun tagged(tag: String, name: String) = "\u0001$tag\u0001$name"

/** Conexão cifrada, usada nos dois sentidos ao mesmo tempo. Parada, não gasta processador. */
/** Onde o tempo de um envio foi gasto: rede, cifra ou armazenamento. */
class Cost {
    @Volatile var net = 0L; @Volatile var cpu = 0L; @Volatile var disk = 0L; @Volatile var bytes = 0L; @Volatile var begin = System.nanoTime()
    fun reset() { net = 0; cpu = 0; disk = 0; bytes = 0; begin = System.nanoTime() }
    fun average() = if (bytes > 0) (bytes * 1e9 / (System.nanoTime() - begin).coerceAtLeast(1)).toLong() else -1L
    fun shares(): Triple<Int, Int, Int> { val t = (net + cpu + disk).coerceAtLeast(1); return Triple((net * 100 / t).toInt(), (cpu * 100 / t).toInt(), (disk * 100 / t).toInt()) }
}

class Link(private val sock: Socket, private val inp: DataInputStream, private val out: OutputStream,
           sendKey: ByteArray, recvKey: ByteArray, private val sink: Sink, private val ev: Events) {
    private val sk = SecretKeySpec(sendKey, "AES"); private val rk = SecretKeySpec(recvKey, "AES")
    private val enc = Cipher.getInstance("AES/GCM/NoPadding"); private val dec = Cipher.getInstance("AES/GCM/NoPadding")
    private var sn = 0L; private var rn = 0L
    private val wire = ByteArray(4 + MAX_FRAME)
    private val queue = LinkedBlockingQueue<List<Item>>()
    private val gate = Object()
    private val waiting = HashSet<Int>(); private var okCount = 0
    @Volatile private var stopSend = false
    @Volatile private var refused = false
    @Volatile var open = true; private set
    private var nextId = 1
    // Só existem enquanto o Mac está vendo os arquivos; parados, os três somem em 10 segundos.
    private val helpers = java.util.concurrent.ThreadPoolExecutor(3, 3, 10, java.util.concurrent.TimeUnit.SECONDS,
        java.util.concurrent.ArrayBlockingQueue(256), java.util.concurrent.ThreadPoolExecutor.DiscardPolicy()).apply { allowCoreThreadTimeOut(true) }
    val sent = Cost(); val got = Cost()

    fun start() {
        Thread({ readLoop() }, "cometa-le").start()
        Thread({ sendLoop() }, "cometa-envia").start()
    }

    fun send(items: List<Item>) { if (items.isNotEmpty()) queue.add(items) }
    fun cancelSend() { stopSend = true; synchronized(gate) { gate.notifyAll() } }
    fun cancelReceive() { refused = true; runCatching { put(6, byteArrayOf(2)) } }
    /** Avisa o Mac que vale a pena olhar de novo (acesso liberado, por exemplo). */
    fun poke() { runCatching { put(10) } }
    fun close() { runCatching { put(7) }; shut(true) }

    private fun shut(polite: Boolean) {
        synchronized(gate) { if (!open) return; open = false; gate.notifyAll() }
        runCatching { sock.close() }; helpers.shutdownNow()
        queue.add(emptyList())
        ev.closed(polite)
    }

    private fun nonce(n: Long) = GCMParameterSpec(128, ByteBuffer.allocate(12).putInt(0).putLong(n).array())

    private fun put(type: Int, body: ByteArray = ByteArray(0)) {
        val p = ByteArray(1 + body.size); p[0] = type.toByte(); System.arraycopy(body, 0, p, 1, body.size)
        put(p, p.size)
    }

    private fun put(plain: ByteArray, n: Int) = synchronized(wire) {
        val t0 = System.nanoTime()
        enc.init(Cipher.ENCRYPT_MODE, sk, nonce(sn++))
        val c = enc.doFinal(plain, 0, n, wire, 4)
        ByteBuffer.wrap(wire).putInt(c)
        val t1 = System.nanoTime()
        out.write(wire, 0, 4 + c)
        sent.cpu += t1 - t0; sent.net += System.nanoTime() - t1
    }

    private fun sendLoop() {
        while (true) {
            val items = queue.take()
            if (!open) return
            try { sendBatch(items) } catch (e: Exception) {
                ev.finished(true, 0, items.size, false); shut(false); return
            }
        }
    }

    private fun sendBatch(items: List<Item>) {
        stopSend = false
        synchronized(gate) { waiting.clear(); okCount = 0 }
        val total = if (items.any { it.size < 0 }) -1L else items.sumOf { it.size }
        sent.reset()
        put(1, ByteBuffer.allocate(12).putInt(items.size).putLong(total).array())
        val buf = ByteArray(CHUNK + 5); var done = 0L
        for ((i, it) in items.withIndex()) {
            if (stopSend) break
            val id = nextId++
            synchronized(gate) { waiting.add(id) }
            val name = it.name.toByteArray(); val shown = splitName(it.name).second
            put(2, ByteBuffer.allocate(12 + name.size).putInt(id).putLong(it.size).put(name).array())
            ev.progress(true, shown, i + 1, items.size, done, total)
            val bb = ByteBuffer.wrap(buf); buf[0] = 3; bb.putInt(1, id)
            var failed = false
            try {
                it.open().use { s ->
                    while (!stopSend) {
                        val t0 = System.nanoTime(); val n = s.read(buf, 5, CHUNK); sent.disk += System.nanoTime() - t0
                        if (n < 0) break
                        if (n == 0) continue
                        try { put(buf, n + 5) } catch (e: Exception) { throw Broken(e) }
                        done += n; sent.bytes = done
                        ev.progress(true, shown, i + 1, items.size, done, total)
                    }
                }
            } catch (e: Broken) { throw e } catch (e: Exception) { failed = true }
            // Arquivo que não pôde ser lido: tamanho não bate e quem recebe descarta.
            if (failed) put(4, ByteBuffer.allocate(5).putInt(id).put(1).array())
            else if (!stopSend) put(4, ByteBuffer.allocate(5).putInt(id).put(0).array())
        }
        synchronized(gate) { while (open && !stopSend && waiting.isNotEmpty()) gate.wait() }
        if (stopSend) put(6, byteArrayOf(1))
        ev.finished(true, synchronized(gate) { okCount }, items.size, stopSend)
    }

    private class Broken(e: Exception) : IOException(e)

    private fun readLoop() {
        val cipher = ByteArray(MAX_FRAME); val b = ByteArray(MAX_FRAME); val bb = ByteBuffer.wrap(b)
        var target: Target? = null; var cur = 0; var size = 0L; var part = 0L; var name = ""
        var count = 0; var index = 0; var total = 0L; var done = 0L; var saved = 0; var active = false
        var polite = false
        fun drop() { target?.let { runCatching { it.abort() } }; target = null }
        try {
            while (true) {
                val t0 = System.nanoTime()
                val len = inp.readInt()
                if (len < 17 || len > MAX_FRAME) throw IOException("quadro inválido")
                inp.readFully(cipher, 0, len)
                val t1 = System.nanoTime()
                dec.init(Cipher.DECRYPT_MODE, rk, nonce(rn++))
                val n = dec.doFinal(cipher, 0, len, b, 0)
                if (n < 1) throw IOException("quadro vazio")
                got.net += t1 - t0; got.cpu += System.nanoTime() - t1
                fun need(k: Int) { if (n < k) throw IOException("quadro curto") }
                when (b[0].toInt()) {
                    1 -> { need(13); drop(); refused = false; active = true; got.reset()
                        count = bb.getInt(1); total = bb.getLong(5); index = 0; done = 0; saved = 0 }
                    2 -> { need(14); drop()
                        cur = bb.getInt(1); size = bb.getLong(5); part = 0; index++
                        val (into, plain) = splitName(String(b, 13, n - 13)); name = plain
                        if (!refused) target = runCatching { sink.create(cleanName(name), size, into) }.getOrNull()
                        if (!refused) ev.progress(false, name, index, count, done, total) }
                    3 -> { need(5); val k = n - 5; part += k; done += k; got.bytes = done; val t2 = System.nanoTime()
                        if (bb.getInt(1) == cur) target?.let { try { it.write(b, 5, k) } catch (e: Exception) { drop() } }
                        got.disk += System.nanoTime() - t2
                        if (!refused) ev.progress(false, name, index, count, done, total) }
                    4 -> { need(6); val t = target; target = null; var ok = false
                        if (t != null) {
                            if (b[5] == 0.toByte() && (size < 0 || part == size)) ok = runCatching { t.commit() }.isSuccess
                            if (!ok) runCatching { t.abort() }
                        }
                        if (ok) saved++
                        if (!refused) {
                            put(5, ByteBuffer.allocate(5).putInt(bb.getInt(1)).put(if (ok) 0 else 1).array())
                            if (index == count) { active = false; ev.finished(false, saved, count, false) }
                        } }
                    5 -> { need(6); synchronized(gate) {
                        if (waiting.remove(bb.getInt(1)) && b[5] == 0.toByte()) okCount++
                        gate.notifyAll() } }
                    6 -> { need(2)
                        if (b[1] == 1.toByte()) { drop(); if (active) { active = false; ev.finished(false, saved, count, true) } }
                        else cancelSend() }
                    8 -> { need(6); val id = bb.getInt(1); val op = b[5].toInt(); val body = b.copyOfRange(6, n)
                        helpers.execute {
                            val (st, r) = runCatching { ev.ask(op, body) }.getOrElse { 2 to ByteArray(0) }
                            runCatching { put(9, ByteBuffer.allocate(5 + r.size).putInt(id).put(st.toByte()).put(r).array()) }
                        } }
                    7 -> { polite = true; throw EOFException() }
                }
            }
        } catch (e: Exception) {
            drop()
            if (active) ev.finished(false, saved, count, false)
            shut(polite)
        }
    }
}

/** Nada que venha da rede pode escrever fora da pasta de destino. */
fun cleanName(raw: String): String {
    val parts = raw.split('/').map { p ->
        p.filter { it.code >= 32 && it !in "\\:*?\"<>|" }.trim().trimStart('.').trimEnd('.').let { if (it.length > 120) it.take(100) + it.takeLast(20) else it }
    }.filter { it.isNotEmpty() }
    return parts.takeLast(8).joinToString("/").ifEmpty { "arquivo" }
}

/** Velocidade real: só os bytes que passaram no último segundo. Parou de passar, cai a zero. */
class Meter {
    private val at = ArrayDeque<Long>(); private val bytes = ArrayDeque<Long>()
    fun reset() { at.clear(); bytes.clear() }
    fun add(now: Long, done: Long) {
        if (bytes.isNotEmpty() && done < bytes.last()) reset()
        at.addLast(now); bytes.addLast(done); trim(now)
    }
    private fun trim(now: Long) { while (at.size > 1 && at[1] <= now - 1000) { at.removeFirst(); bytes.removeFirst() } }
    /** Bytes por segundo, ou -1 enquanto ainda não dá para medir. */
    fun rate(now: Long): Long {
        trim(now)
        if (at.isEmpty() || now - at.first() < 300) return -1
        return (bytes.last() - bytes.first()) * 1000 / (now - at.first())
    }
}

/** "48" + "MB/s". */
fun speedText(rate: Long): Pair<String, String> = when {
    rate < 0 -> "–" to "MB/s"
    rate < 1_000_000 -> "${rate / 1000}" to "KB/s"
    rate < 9_950_000 -> "${(rate + 50_000) / 1_000_000},${(rate + 50_000) / 100_000 % 10}" to "MB/s"
    else -> "${(rate + 500_000) / 1_000_000}" to "MB/s"
}
