package br.com.cometa.app

import java.awt.Color
import java.awt.GradientPaint
import java.awt.image.BufferedImage
import java.io.ByteArrayOutputStream
import java.io.File
import java.net.InetSocketAddress
import java.net.Socket
import javax.imageio.ImageIO

// Celular de mentira, para testar o app do Mac. Uso: <pasta que faz de armazenamento>
object Celular {
    private fun esc(s: String) = "\"" + s.replace("\\", "\\\\").replace("\"", "\\\"") + "\""
    private fun str(b: String, k: String) = Regex("\"$k\":\"((?:[^\"\\\\]|\\\\.)*)\"").find(b)?.groupValues?.get(1)?.replace("\\/", "/") ?: ""

    fun photo(f: File, n: Int, w: Int, h: Int) {
        val i = BufferedImage(w, h, BufferedImage.TYPE_INT_RGB); val g = i.createGraphics()
        g.paint = GradientPaint(0f, 0f, Color.getHSBColor(n * .13f % 1, .55f, .9f), w.toFloat(), h.toFloat(), Color.getHSBColor((n * .13f + .2f) % 1, .7f, .35f)); g.fillRect(0, 0, w, h)
        g.color = Color(255, 255, 255, 120); g.fillOval(w / 3, h / 3, w / 3, w / 3); f.parentFile.mkdirs(); ImageIO.write(i, "jpg", f)
    }

    @JvmStatic fun main(a: Array<String>) {
        val root = File(a[0]).canonicalFile
        for (n in 1..40) photo(File(root, "DCIM/Camera/foto $n.jpg"), n, if (n % 3 == 0) 900 else 1200, if (n % 3 == 0) 1200 else 900)
        File(root, "Documentos/Contas/2026").mkdirs(); File(root, "Documentos/recibo.pdf").writeText("pdf"); File(root, "Documentos/Contas/luz.txt").writeText("luz"); File(root, "Documentos/Contas/2026/agua.txt").writeText("agua")
        for (d in listOf("Download", "Music", "Movies", "Vazia")) File(root, d).mkdirs()
        File(root, "lista de compras com um nome bem comprido para testar o corte.txt").writeText("x"); File(root, "musica.mp3").writeBytes(ByteArray(3_400_000)); File(root, "app.apk").writeBytes(ByteArray(112_000))
        fun con(): Socket { repeat(60) { runCatching { return Socket().apply { connect(InetSocketAddress("127.0.0.1", 47800), 2000) } }; Thread.sleep(500) }; error("Mac não respondeu") }
        val id = Crypt.random(16); val peer = Client.pair(con(), id, "POCO F5 Pro").finish(true) ?: error("não autorizou")
        lateinit var link: Link
        val sink = Sink { name, _, into -> val f = File(if (into != null) File(root, into) else File(root, "Download"), name); println("recebendo em ${f.path.removePrefix(root.path)}"); f.parentFile.mkdirs(); val o = f.outputStream()
            object : Target { override fun write(b: ByteArray, off: Int, len: Int) = o.write(b, off, len); override fun commit() = o.close(); override fun abort() { o.close(); f.delete() } } }
        link = Client.connect(con(), id, peer, sink, object : Events {
            override fun progress(sending: Boolean, name: String, index: Int, count: Int, done: Long, total: Long) {}
            override fun finished(sending: Boolean, ok: Int, count: Int, cancelled: Boolean) = println("celular: ${if (sending) "enviou" else "recebeu"} $ok de $count")
            override fun closed(polite: Boolean) { println("celular: fechou"); System.exit(0) }
            override fun ask(op: Int, body: ByteArray): Pair<Int, ByteArray> {
                val q = String(body)
                return 0 to when (op) {
                    1 -> { val d = File(root, str(q, "p")); val l = d.listFiles()!!.sortedWith(compareBy({ !it.isDirectory }, { it.name.lowercase() }))
                        "{\"e\":[${l.joinToString(",") { "{\"n\":${esc(it.name)},\"t\":1797800000" + (if (it.isDirectory) ",\"d\":1}" else ",\"s\":${it.length()}}") }}],\"o\":-1}".toByteArray() }
                    2 -> "{\"e\":[${(1..40).joinToString(",") { "{\"i\":$it,\"n\":\"foto $it.jpg\",\"p\":\"DCIM/Camera/foto $it.jpg\",\"s\":1000,\"t\":1797800000" + (if (it % 7 == 0) ",\"v\":83000}" else "}") }}],\"o\":-1}".toByteArray()
                    3 -> { val s = ImageIO.read(File(root, str(q, "p"))); val r = BufferedImage(256, 256 * s.height / s.width, BufferedImage.TYPE_INT_RGB); r.createGraphics().drawImage(s, 0, 0, r.width, r.height, null)
                        ByteArrayOutputStream().also { ImageIO.write(r, "jpg", it) }.toByteArray() }
                    4 -> { val items = ArrayList<Item>(); val f = ArrayList<Int>(); val v = ArrayList<Int>()
                        Regex("\\{[^{}]*\\}").findAll(q.substringAfter("[")).forEach { m ->
                            val k = Regex("\"k\":(\\d+)").find(m.value)!!.groupValues[1].toInt(); val x = File(root, str(m.value, "p"))
                            if (!x.exists()) f.add(k) else if (x.isFile) items.add(Item(tagged("$k", x.name), x.length()) { x.inputStream() })
                            else { val n = items.size; x.walkTopDown().filter { it.isFile }.forEach { items.add(Item(tagged("$k", it.path.substring(x.path.length + 1)), it.length()) { it.inputStream() }) }; if (items.size == n) v.add(k) } }
                        if (items.isNotEmpty()) link.send(items); "{\"f\":$f,\"v\":$v}".toByteArray() }
                    else -> ByteArray(0)
                }
            }
        })
        link.start(); Thread.sleep(120_000)
    }
}
