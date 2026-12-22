package br.com.cometa.app

import java.io.File
import java.io.InputStream
import java.net.InetSocketAddress
import java.net.Socket
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import kotlin.system.exitProcess

// Uso: <pasta recebidos> <arquivos...>. Fala com o núcleo em Swift (servidor.swift).
class Zeros(private var left: Long) : InputStream() {
    override fun read() = if (left-- > 0) 0 else -1
    override fun read(b: ByteArray, off: Int, len: Int): Int {
        if (left <= 0) return -1
        val n = minOf(left, len.toLong()).toInt(); left -= n; return n
    }
}

fun sock() = Socket().apply { connect(InetSocketAddress("127.0.0.1", 47800), 3000) }

fun check(what: String, ok: Boolean) { println((if (ok) "OK    " else "FALHA ") + what); if (!ok) exitProcess(1) }

fun main(a: Array<String>) {
    val dir = File(a[0]).apply { mkdirs() }
    val files = a.drop(1).map { File(it) }
    val id = Crypt.random(16)
    check("nomes perigosos", cleanName("../../etc/passwd") == "etc/passwd" && cleanName("a/../b\u0000.txt") == "a/b.txt" && cleanName("..") == "arquivo")

    val fake = Peer(ByteArray(16), "x", Crypt.random(32))
    val none = object : Events {
        override fun progress(sending: Boolean, name: String, index: Int, count: Int, done: Long, total: Long) {}
        override fun finished(sending: Boolean, ok: Int, count: Int, cancelled: Boolean) {}
        override fun closed(polite: Boolean) {}
    }
    val sink = Sink { name, _, _ ->
        val f = File(dir, name).apply { parentFile.mkdirs() }; val o = f.outputStream()
        object : Target {
            override fun write(b: ByteArray, off: Int, len: Int) = o.write(b, off, len)
            override fun commit() = o.close()
            override fun abort() { o.close(); f.delete() }
        }
    }
    check("aparelho novo é barrado", runCatching { Client.connect(sock(), id, fake, sink, none) }.exceptionOrNull() is NotAuthorized)

    val p = Client.pair(sock(), id, "Celular de teste")
    println("codigo ${p.code}")
    val peer = p.finish(true)
    check("autorização dos dois lados", peer != null && peer.name == "Mac de teste")
    check("chave errada é barrada", runCatching { Client.connect(sock(), id, Peer(peer!!.id, "", Crypt.random(32)), sink, none) }.exceptionOrNull() is NotAuthorized)

    val sent = CountDownLatch(1); val got = CountDownLatch(1); var okSent = 0; var okGot = -1; var second: CountDownLatch? = null; var cancelled = false
    var onProg: (() -> Unit)? = null
    lateinit var link: Link
    link = Client.connect(sock(), id, peer!!, sink, object : Events {
        override fun progress(sending: Boolean, name: String, index: Int, count: Int, done: Long, total: Long) { if (sending) onProg?.invoke() }
        override fun finished(sending: Boolean, ok: Int, count: Int, cancelled_: Boolean) {
            if (sending) { okSent = ok; cancelled = cancelled_; sent.countDown(); second?.countDown() } else { okGot = ok; got.countDown() }
        }
        override fun closed(polite: Boolean) { println("fechou educado=$polite") }
    })
    link.start()
    link.send(files.map { f -> Item("enviados/" + f.name, f.length()) { f.inputStream() } } +
        Item("enviados/vazio.txt", 0) { "".byteInputStream() } + Item("enviados/sem tamanho.txt", -1) { "olá".byteInputStream() })
    check("envio terminou", sent.await(60, TimeUnit.SECONDS))
    check("todos gravados: $okSent", okSent == files.size + 2)
    check("recebeu de volta", got.await(60, TimeUnit.SECONDS) && okGot > 0)

    second = CountDownLatch(1); val total = 2L shl 30; val t0 = System.nanoTime()
    link.send(listOf(Item("grande.bin", total) { Zeros(total) }))
    check("2 GB", second!!.await(120, TimeUnit.SECONDS) && okSent == 1)
    println("velocidade: %.0f MB/s".format(total / 1e6 / ((System.nanoTime() - t0) / 1e9)))

    Thread.sleep(1500); second = CountDownLatch(1); var n = 0
    onProg = { if (++n == 20) link.cancelSend() }
    link.send(listOf(Item("cancelado.bin", total) { Zeros(total) }))
    check("cancelar", second!!.await(20, TimeUnit.SECONDS) && cancelled)
    onProg = null; second = CountDownLatch(1)
    link.send(listOf(Item("depois.txt", 3) { "abc".byteInputStream() }))
    check("envia de novo depois de cancelar", second!!.await(20, TimeUnit.SECONDS) && okSent == 1)
    second = CountDownLatch(1)
    link.send(listOf(Item("quebrado.txt", 9) { throw java.io.IOException("sumiu") }, Item("bom.txt", 3) { "abc".byteInputStream() }))
    check("arquivo ilegível não derruba os outros", second!!.await(20, TimeUnit.SECONDS) && okSent == 1)
    link.close(); Thread.sleep(300); exitProcess(0)
}
