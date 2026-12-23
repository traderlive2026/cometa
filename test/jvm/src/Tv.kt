package br.com.cometa.app

import java.net.InetSocketAddress
import java.net.Socket

// Faz o papel do computador contra o app de verdade numa TV virtual, obedecendo a comandos da entrada.
object Tv {
    @JvmStatic fun main(a: Array<String>) {
        val id = ByteArray(16) { 7 }
        fun con() = Socket().apply { connect(InetSocketAddress("127.0.0.1", 5000), 5000) }
        val none = Sink { _, _, _ -> object : Target { override fun write(b: ByteArray, off: Int, len: Int) {}; override fun commit() {}; override fun abort() {} } }
        val ev = object : Events {
            override fun progress(sending: Boolean, name: String, index: Int, count: Int, done: Long, total: Long) {}
            override fun finished(sending: Boolean, ok: Int, count: Int, cancelled: Boolean) { println("enviou $ok de $count"); System.out.flush() }
            override fun closed(polite: Boolean) { println("fechou"); System.out.flush() }
        }
        var peer: Peer? = null; var link: Link? = null; var n = 0
        val put = Link::class.java.getDeclaredMethod("put", Int::class.javaPrimitiveType, ByteArray::class.java).apply { isAccessible = true }
        while (true) {
            val line = readLine() ?: break
            runCatching {
                when (line.substringBefore(' ')) {
                    "parear" -> { val p = Client.pair(con(), id, "Mac de teste"); println("codigo ${p.code}"); System.out.flush(); peer = p.finish(true); println("autorizado ${peer != null}") }
                    "ligar" -> { link = Client.connect(con(), id, peer!!, none, ev).also { it.start() }; println("ligado") }
                    "enviar" -> { val d = ByteArray(2_000_000); link!!.send(listOf(Item(line.substringAfter(' ').replace('|', '\u0001'), d.size.toLong()) { d.inputStream() })) }
                    // O mesmo pedido que o computador faz para listar uma pasta.
                    "pedir" -> { val q = """{"p":"Download","o":0}""".toByteArray(); put.invoke(link, 8, java.nio.ByteBuffer.allocate(5 + q.size).putInt(++n).put(1).put(q).array()); println("pediu") }
                    // Renomear (6) e apagar (5), como o computador pede: "op 6 {json}".
                    "op" -> { val (_, op, json) = line.split(' ', limit = 3); val q = json.toByteArray()
                        put.invoke(link, 8, java.nio.ByteBuffer.allocate(5 + q.size).putInt(++n).put(op.toByte()).put(q).array()); println("pediu") }
                    "sair" -> { link?.close(); Thread.sleep(300); System.exit(0) }
                }
            }.onFailure { println("erro $it") }
            System.out.flush()
        }
    }
}
