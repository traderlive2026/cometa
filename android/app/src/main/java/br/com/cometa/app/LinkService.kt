package br.com.cometa.app

import android.app.DownloadManager
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import android.net.Uri
import android.net.wifi.WifiManager
import android.os.Build
import android.os.PowerManager
import java.net.InetAddress
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit

/**
 * Mantém a conexão enquanto o app está ligado. Fechar o app, tocar em Desligar ou sair do Wi-Fi
 * encerra tudo: não sobra processo, alarme nem tarefa agendada.
 */
class LinkService : Service() {
    private val work = Executors.newSingleThreadExecutor()
    private var link: Link? = null
    private var pending = ArrayList<Item>()
    private var target = ""
    private var tries = 0
    /** Eventos de uma conexão já trocada ou encerrada são ignorados. */
    @Volatile private var gen = 0
    private var dead = false
    private var received: String? = null
    private lateinit var wake: PowerManager.WakeLock
    private var wifi: WifiManager.WifiLock? = null
    private val nm by lazy { getSystemService(NotificationManager::class.java) }
    private var lastTick = 0L; private var lastNote = 0L
    private var net: ConnectivityManager.NetworkCallback? = null

    override fun onBind(i: Intent?) = null

    override fun onCreate() {
        nm.createNotificationChannel(NotificationChannel("ligado", "Conexão", NotificationManager.IMPORTANCE_LOW)
            .apply { setShowBadge(false) })
        wake = getSystemService(PowerManager::class.java).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "cometa:envio")
        wake.setReferenceCounted(false)
        // Do Android 14 em diante só existe o modo de baixa latência, que pode reduzir a velocidade: melhor nenhum.
        @Suppress("DEPRECATION")
        if (Build.VERSION.SDK_INT < 34) wifi = getSystemService(WifiManager::class.java)
            .createWifiLock(WifiManager.WIFI_MODE_FULL_HIGH_PERF, "cometa:envio").apply { setReferenceCounted(false) }
        Hub.stop = { off() }
        Hub.poke = { link?.let { l -> Thread { l.poke() }.start() } }
        Hub.cancel = { link?.let { l -> val s = Hub.phase == Phase.SENDING; Thread { if (s) l.cancelSend() else l.cancelReceive() }.start() } }
        val cb = object : ConnectivityManager.NetworkCallback() {
            override fun onLost(n: Network) { Hub.main.postDelayed({ if (!dead && Net.lan(this@LinkService) == null) off("Sem Wi-Fi", "A conexão foi desligada.") }, 1500) }
        }
        net = cb
        getSystemService(ConnectivityManager::class.java)
            .registerNetworkCallback(NetworkRequest.Builder().addTransportType(NetworkCapabilities.TRANSPORT_WIFI).build(), cb)
    }

    override fun onStartCommand(i: Intent?, flags: Int, id: Int): Int {
        if (Build.VERSION.SDK_INT >= 29) startForeground(1, notification(), ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE)
        else startForeground(1, notification())
        if (i == null || i.action == "desligar") { off(); return START_NOT_STICKY }
        if (i.action == "receber") { receive(); return START_NOT_STICKY }
        val hex = i.getStringExtra("mac") ?: ""
        if (hex != target) { drop(); target = hex; tries = 0; pending.clear() }
        Hub.note = null
        val uris = i.clipData?.let { d -> (0 until d.itemCount).mapNotNull { d.getItemAt(it).uri } } ?: emptyList()
        if (i.action == "enviar") work.execute {
            val items = Files.items(this, uris)
            Hub.main.post {
                if (dead) return@post
                val l = link
                if (l != null && l.open) l.send(items) else { pending.addAll(items); dial(null, 0) }
            }
        } else dial(i.getByteArrayExtra("host"), i.getIntExtra("porta", 0))
        return START_NOT_STICKY
    }

    private fun receive() {
        val (inc, host) = Hub.take() ?: run { if (link == null && Hub.phase == Phase.OFF) off(); return }
        val hex = inc.peer.id.hex()
        // No meio de um envio ninguém toma o lugar. Se os dois ligaram ao mesmo tempo, vale um só.
        val busy = Hub.phase == Phase.SENDING || Hub.phase == Phase.RECEIVING
        if (busy || (Hub.phase == Phase.CONNECTING && target == hex && Store.myId(this).hex() < hex)) { inc.drop(); return }
        val keep = if (target == hex) pending else ArrayList()
        drop(); target = hex; tries = 0; pending = ArrayList()
        val old = Store.macs(this).firstOrNull { it.hex == hex }
        val l = inc.make(Files.sink(this), Ev(gen))
        Store.save(this, Mac(inc.peer, host, old?.port ?: 47800, old?.kind ?: Net.guessKind(inc.peer.name))); Store.last(this, hex)
        Hub.note = null; Hub.manual = false
        link = l; Hub.mac = inc.peer.name; Hub.hex = hex; Hub.kind = old?.kind ?: Net.guessKind(inc.peer.name); Hub.phase = Phase.ON
        l.start(); if (keep.isNotEmpty()) l.send(keep)
        Hub.tell(); refresh()
    }

    private fun dial(host: ByteArray?, port: Int) {
        if (link?.open == true || Hub.phase == Phase.CONNECTING) return
        val m = Store.macs(this).firstOrNull { it.hex == target } ?: return off("Aparelho não autorizado", "Abra o app e autorize de novo.")
        val g = gen
        Hub.phase = Phase.CONNECTING; Hub.mac = m.peer.name; Hub.hex = m.hex; Hub.kind = m.kind; Hub.tell(); refresh()
        work.execute {
            var denied = false
            // Primeiro o endereço conhecido, que é instantâneo; se mudou, procura na rede.
            val l = runCatching { attempt(m, host?.let { InetAddress.getByAddress(it) } ?: InetAddress.getByName(m.host!!), if (port > 0) port else m.port, g) }
                .recoverCatching { if (it is NotAuthorized) throw it; val f = search(m.hex) ?: throw it; attempt(m, f.host, f.port, g) }
                .onFailure { denied = it is NotAuthorized }.getOrNull()
            Hub.main.post {
                if (dead || g != gen || link?.open == true) { l?.let { k -> Thread { k.close() }.start() }; return@post }
                if (l == null) {
                    Hub.phase = Phase.OFF
                    if (denied) { Store.forget(this, m.hex); off("${m.peer.name} não reconhece este aparelho", "Autorize de novo.") }
                    else if (tries in 1..3) retry()
                    else off("${m.peer.name} não respondeu", "Abra o Cometa nele, no mesmo Wi-Fi.")
                    return@post
                }
                link = l; tries = 0; Hub.phase = Phase.ON; Store.last(this, m.hex)
                l.start()
                if (pending.isNotEmpty()) { l.send(pending); pending = ArrayList() }
                Hub.tell(); refresh()
            }
        }
    }

    private fun attempt(m: Mac, host: InetAddress, port: Int, g: Int): Link {
        val s = Net.dial(this, host, port, 1200)
        try {
            val l = Client.connect(s, Store.myId(this), m.peer, Files.sink(this), Ev(g))
            if (m.host != host.hostAddress || m.port != port) Store.save(this, Mac(m.peer, host.hostAddress, port, m.kind))
            return l
        } catch (e: Exception) { runCatching { s.close() }; throw e }
    }

    private fun search(hex: String): Found? {
        val got = CountDownLatch(1); var f: Found? = null; var finder: Finder? = null
        Hub.main.post { finder = Finder(this) { l -> l.firstOrNull { it.hex == hex }?.let { f = it; got.countDown() } }.also { it.start() } }
        got.await(6, TimeUnit.SECONDS)
        Hub.main.post { finder?.stop() }
        return f
    }

    private fun retry() {
        tries++
        Hub.phase = Phase.OFF
        Hub.main.postDelayed({ if (!dead && link == null) dial(null, 0) }, longArrayOf(500, 2000, 5000, 5000)[minOf(tries, 4) - 1])
    }

    private inner class Ev(private val g: Int) : Events {
        // Vem da thread da rede, centenas de vezes por segundo: a tela recebe no máximo 20.
        override fun progress(sending: Boolean, name: String, index: Int, count: Int, done: Long, total: Long) {
            val now = android.os.SystemClock.uptimeMillis()
            if (now - lastTick < 50 && done > 0 && done != total) return
            lastTick = now
            Hub.main.post {
                if (dead || g != gen) return@post
                val p = if (sending) Phase.SENDING else Phase.RECEIVING
                if (Hub.phase != p) { Hub.phase = p; Hub.meter.reset(); Hub.note = null; wake.acquire(30 * 60_000L); wifi?.acquire() }
                Hub.file = name; Hub.index = index; Hub.count = count; Hub.done = done; Hub.total = total; Hub.meter.add(now, done)
                Hub.tell()
                if (now - lastNote > 700) { lastNote = now; refresh() }
            }
        }

        override fun finished(sending: Boolean, ok: Int, count: Int, cancelled: Boolean) = Hub.main.post {
            if (dead || g != gen) return@post
            release()
            link?.let { l -> Hub.report = report(if (sending) l.sent else l.got, sending) }
            Hub.phase = if (link?.open == true) Phase.ON else Phase.OFF
            Hub.good = ok == count && !cancelled
            Hub.note = when {
                cancelled -> "Cancelado"
                Hub.good -> if (sending) "${plural(ok)} para ${Hub.mac}" else "${plural(ok)} de ${Hub.mac}"
                else -> "Chegaram $ok de $count"
            }
            Hub.detail = if (cancelled) "Nada mais foi enviado." else if (Hub.good) { if (sending) "Tudo entregue." else "Na pasta ${Browse.into ?: "Downloads"}." } else "Tente enviar de novo os que faltaram."
            if (!sending && ok > 0) received = plural(ok) + " em ${Browse.into ?: "Downloads"}"
            if (!sending) Browse.into = null
            Hub.tell(); refresh()
            if (!Hub.keep) Hub.main.postDelayed({ if (!Hub.keep && Hub.phase == Phase.ON) off(Hub.note, Hub.detail) }, 1500)
        }.let {}

        override fun ask(op: Int, body: ByteArray): Pair<Int, ByteArray> {
            if (dead || g != gen) return 2 to ByteArray(0)
            if (!Browse.allowed(this@LinkService)) {
                Hub.main.post { if (!Hub.wantFiles) { Hub.wantFiles = true; Hub.tell(); refresh() } }
                return 1 to ByteArray(0)
            }
            return Browse.answer(this@LinkService, op, body) { link?.send(it) }
        }

        override fun closed(polite: Boolean) {
            Hub.main.post {
                if (dead || g != gen) return@post
                link = null; release()
                if (polite) { Hub.manual = true; off("${Hub.mac} encerrou a conexão", "Toque nele para conectar de novo.") }
                else { Hub.phase = Phase.OFF; retry() }
            }
        }
    }

    private fun report(c: Cost, sending: Boolean): String {
        val (net, cpu, disk) = c.shares(); val (n, u) = speedText(c.average())
        return (if (sending) "Último envio" else "Último recebimento") + ": média de $n $u\n\nOnde o tempo foi gasto:\nRede: $net%\nArmazenamento: $disk%\nCriptografia: $cpu%"
    }

    private fun release() { if (wake.isHeld) wake.release(); wifi?.let { if (it.isHeld) it.release() } }
    private fun drop() { gen++; val l = link; link = null; if (l != null) Thread { l.close() }.start(); Hub.phase = Phase.OFF }

    /** Fecha tudo de verdade. */
    private fun off(note: String? = null, detail: String = "") {
        if (dead) return
        dead = true; drop(); release()
        Hub.phase = Phase.OFF; if (note != null) { if (note != Hub.note) Hub.good = false; Hub.note = note; Hub.detail = detail }
        stopForeground(STOP_FOREGROUND_REMOVE); stopSelf(); Hub.tell()
    }

    override fun onTaskRemoved(i: Intent?) { Hub.keep = false; if (Hub.phase != Phase.SENDING && Hub.phase != Phase.RECEIVING) off() }

    override fun onDestroy() {
        dead = true; drop(); release(); work.shutdown()
        net?.let { runCatching { getSystemService(ConnectivityManager::class.java).unregisterNetworkCallback(it) } }
        Hub.stop = {}; Hub.cancel = {}; Hub.poke = {}
    }

    private fun refresh() { if (!dead) nm.notify(1, notification()) }

    private fun notification(): Notification {
        val f = PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        val open = if (received != null && !Hub.wantFiles && Hub.phase == Phase.ON) Intent(DownloadManager.ACTION_VIEW_DOWNLOADS) else Intent(this, MainActivity::class.java)
        val b = Notification.Builder(this, "ligado").setSmallIcon(R.drawable.i_notif).setColor(0xFFD8B483.toInt())
            .setOngoing(true).setOnlyAlertOnce(true).setShowWhen(false)
            .setContentIntent(PendingIntent.getActivity(this, 0, open, f))
            .addAction(Notification.Action.Builder(null, "Desligar",
                PendingIntent.getService(this, 1, Intent(this, LinkService::class.java).setAction("desligar"), f)).build())
        when (Hub.phase) {
            Phase.SENDING, Phase.RECEIVING -> b.setContentTitle((if (Hub.phase == Phase.SENDING) "Enviando para " else "Recebendo de ") + Hub.mac)
                .setContentText(Hub.file).setProgress(100, (Hub.fraction() * 100).toInt(), Hub.total <= 0)
            Phase.ON -> { b.setContentTitle("Conectado: ${Hub.mac}"); (if (Hub.wantFiles) "Toque para liberar as fotos e os arquivos" else received)?.let { b.setContentText(it) } }
            else -> b.setContentTitle("Conectando…")
        }
        return b.build()
    }
}
