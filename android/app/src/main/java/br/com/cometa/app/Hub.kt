package br.com.cometa.app

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.content.ClipData
import android.os.Handler
import android.os.Looper

enum class Phase { OFF, CONNECTING, ON, SENDING, RECEIVING }

/** Estado único que a tela, o cartão de envio e o serviço enxergam. Só mexe nele a thread principal. */
object Hub {
    val main = Handler(Looper.getMainLooper())
    /** Tipo do aparelho conectado: mac, pc, cel, tab ou tv. */
    var kind = "mac"
    /** A pessoa desligou, ou o outro lado encerrou: não reconecta sozinho até alguém pedir. */
    var manual = false
    private var arrived: Triple<Incoming.Linked, String, Int>? = null
    var phase = Phase.OFF; var mac = ""; var hex = ""
    var file = ""; var index = 0; var count = 0; var done = 0L; var total = 0L
    /** Resultado do último envio ou aviso de problema; a tela mostra e o próximo evento limpa. */
    var note: String? = null; var detail = ""; var good = false
    /** O serviço só fica ligado depois do envio se o app foi aberto pela pessoa. */
    var keep = false
    val meter = Meter()
    /** Diagnóstico do último envio, para o menu "Detalhes da velocidade". */
    var report = ""
    /** O Mac pediu para ver os arquivos e falta a pessoa liberar no Android. */
    var wantFiles = false
    var poke: () -> Unit = {}
    val watchers = LinkedHashSet<() -> Unit>()
    var stop: () -> Unit = {}
    var cancel: () -> Unit = {}

    fun tell() { watchers.toList().forEach { it() } }
    fun fraction(): Float = if (total > 0) (done.toFloat() / total).coerceIn(0f, 1f) else 0f

    fun connect(c: Context, hex: String, found: Found? = null) {
        val i = Intent(c, LinkService::class.java).setAction("ligar").putExtra("mac", hex)
        if (found != null) i.putExtra("host", found.host.address).putExtra("porta", found.port)
        c.startForegroundService(i)
    }

    /** Outro aparelho autorizado conectou neste. */
    fun receive(c: Context, i: Incoming.Linked, host: String) {
        arrived?.first?.drop?.invoke(); arrived = Triple(i, host, 0)
        runCatching { c.startForegroundService(Intent(c, LinkService::class.java).setAction("receber").putExtra("mac", i.peer.id.hex())) }.onFailure { take()?.first?.drop?.invoke() }
    }
    fun take() = arrived.also { arrived = null }

    fun send(c: Context, hex: String, uris: List<Uri>) {
        val i = Intent(c, LinkService::class.java).setAction("enviar").putExtra("mac", hex)
        // A permissão de leitura dos arquivos vai junto com o pedido e vale até o serviço terminar.
        i.clipData = ClipData.newRawUri("", uris[0]).also { d -> uris.drop(1).forEach { d.addItem(ClipData.Item(it)) } }
        i.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        c.startForegroundService(i)
    }
}

fun plural(n: Int) = if (n == 1) "1 arquivo" else "$n arquivos"
