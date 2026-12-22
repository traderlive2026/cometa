package br.com.cometa.app

import java.io.File
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.util.concurrent.CountDownLatch
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit

// Um Android falando com outro. Sem argumento: os dois lados aqui. Com porta: este lado conecta no app de verdade.
object Par {
    private fun sink(dir: File) = Sink { name, _, _ -> val f = File(dir, name).apply { parentFile.mkdirs() }; val o = f.outputStream()
        object : Target { override fun write(b: ByteArray, off: Int, len: Int) = o.write(b, off, len); override fun commit() = o.close(); override fun abort() { o.close(); f.delete() } } }
    private class Ev(val n: String) : Events {
        val sent = LinkedBlockingQueue<Int>(); val got = LinkedBlockingQueue<Int>()
        override fun progress(sending: Boolean, name: String, index: Int, count: Int, done: Long, total: Long) {}
        override fun finished(sending: Boolean, ok: Int, count: Int, cancelled: Boolean) { (if (sending) sent else got).add(ok) }
        override fun closed(polite: Boolean) = println("$n fechou educado=$polite")
    }
    @JvmStatic fun main(a: Array<String>) {
        val dir = File("/tmp/par").apply { deleteRecursively(); mkdirs() }; val id = ByteArray(16) { 7 }
        val data = ByteArray(9_000_000).also { java.util.Random(1).nextBytes(it) }
        if (a.firstOrNull() == "porta") {   // faz o papel do Android para o Mac cliente
            val ss = ServerSocket(47801); val peers = ArrayList<Peer>(); val ev = Ev("android"); println("pronto"); System.out.flush()
            while (true) { val s = ss.accept(); Thread { runCatching {
                when (val i = Server.accept(s, ByteArray(16) { 9 }, "Tablet") { k -> peers.firstOrNull { it.id.contentEquals(k) } }) {
                    is Incoming.Pair -> { println("codigo ${i.p.code} ${i.p.who}"); i.p.finish(true)?.let { peers.add(it) }; println("autorizados ${peers.size}") }
                    is Incoming.Linked -> i.make(sink(File(dir, "mac")), ev).also { it.start(); println("conectado") }
                } }.onFailure { println(it); s.close() }; System.out.flush() }.start() }
        }
        if (a.isNotEmpty()) {
            fun con() = Socket().apply { connect(InetSocketAddress("127.0.0.1", a[0].toInt()), 5000) }
            val p = Client.pair(con(), id, "Xiaomi Pad 7"); println("codigo ${p.code}"); System.out.flush()
            val peer = p.finish(true); println("autorizado ${peer?.name}"); System.out.flush(); if (peer == null) System.exit(1)
            val e = Ev("cliente"); val l = Client.connect(con(), id, peer!!, sink(dir), e); l.start(); println("conectado"); System.out.flush()
            l.send(listOf(Item("do tablet.bin", data.size.toLong()) { data.inputStream() })); println("enviou ${e.sent.poll(60, TimeUnit.SECONDS)}"); System.out.flush()
            Thread.sleep((a.getOrNull(1)?.toLong() ?: 5) * 1000); l.close(); Thread.sleep(500); System.exit(0)
        }
        val ss = ServerSocket(0); val peers = ArrayList<Peer>(); val srv = LinkedBlockingQueue<Link>(); val se = Ev("servidor"); val codes = LinkedBlockingQueue<String>()
        Thread { while (true) { val s = ss.accept(); Thread { runCatching {
            when (val i = Server.accept(s, ByteArray(16) { 9 }, "Tablet") { k -> peers.firstOrNull { it.id.contentEquals(k) } }) {
                is Incoming.Pair -> { codes.add(i.p.code + i.p.who); i.p.finish(true)?.let { peers.add(it) } }
                is Incoming.Linked -> i.make(sink(File(dir, "s")), se).also { it.start(); srv.add(it) }
            } }.onFailure { s.close() } }.start() } }.apply { isDaemon = true }.start()
        fun con() = Socket("127.0.0.1", ss.localPort)
        check("android barra estranho", runCatching { Client.connect(con(), id, Peer(ByteArray(16), "", ByteArray(32)), sink(dir), Ev("x")) }.exceptionOrNull() is NotAuthorized)
        val p = Client.pair(con(), id, "Poco"); check("mesmo código nos dois", codes.poll(5, TimeUnit.SECONDS) == p.code + "Poco")
        val peer = p.finish(true); check("android autoriza android", peer?.name == "Tablet"); Thread.sleep(200)
        check("chave errada", runCatching { Client.connect(con(), id, Peer(peer!!.id, "", Crypt.random(32)), sink(dir), Ev("x")) }.isFailure)
        val ce = Ev("cliente"); val c = Client.connect(con(), id, peer!!, sink(File(dir, "c")), ce); c.start(); val sl = srv.poll(5, TimeUnit.SECONDS)!!
        c.send(listOf(Item("a.bin", data.size.toLong()) { data.inputStream() })); sl.send(listOf(Item("b.bin", data.size.toLong()) { data.inputStream() }))
        check("nos dois sentidos ao mesmo tempo", ce.sent.poll(20, TimeUnit.SECONDS) == 1 && se.sent.poll(20, TimeUnit.SECONDS) == 1 && File(dir, "s/a.bin").readBytes().contentEquals(data) && File(dir, "c/b.bin").readBytes().contentEquals(data))
        c.close(); Thread.sleep(300); System.exit(0)
    }
}
