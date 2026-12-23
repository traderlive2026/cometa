package br.com.cometa.app

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.Socket

class Found(val hex: String, val name: String, val host: InetAddress, val port: Int, val kind: String = "mac",
            /** Sistema e versão do Cometa, quando o aparelho conta. */
            val system: String = "", val version: String = "")

/** Procura aparelhos na rede. Só trabalha entre [start] e [stop]. */
@Suppress("DEPRECATION")
class Finder(private val c: Context, private val changed: (List<Found>) -> Unit) {
    private val nsd = c.getSystemService(NsdManager::class.java)
    private val main = Handler(Looper.getMainLooper())
    private val found = LinkedHashMap<String, Found>()
    /** Já vistos que respondem agora no endereço de antes: aparecem sem esperar o aviso da rede. */
    private val live = LinkedHashMap<String, Pair<Found, Long>>()
    private val added = HashSet<String>()
    private var told = ""
    private val probing = HashSet<String>()
    private val memory = c.getSharedPreferences("vistos", Context.MODE_PRIVATE)
    private var round = 0
    private val todo = ArrayDeque<NsdServiceInfo>()
    private var busy = false
    private val me = Store.myId(c).hex()
    private var on: NsdManager.DiscoveryListener? = null

    fun start() {
        if (on != null) return
        found.clear(); live.clear(); added.clear(); told = ""; todo.clear(); busy = false; round++
        val l = object : NsdManager.DiscoveryListener {
            override fun onDiscoveryStarted(t: String) {}
            override fun onDiscoveryStopped(t: String) {}
            override fun onStartDiscoveryFailed(t: String, e: Int) { main.post { if (on === this) on = null } }
            override fun onStopDiscoveryFailed(t: String, e: Int) {}
            override fun onServiceFound(s: NsdServiceInfo) { main.post { if (on === this) { todo.add(s); next() } } }
            override fun onServiceLost(s: NsdServiceInfo) {
                main.post { if (on === this && found.remove(s.serviceName) != null) tell() }
            }
        }
        on = l
        runCatching { nsd.discoverServices("_cometa._tcp", NsdManager.PROTOCOL_DNS_SD, l) }.onFailure { on = null }
        beat(round)
    }

    fun stop() { on?.let { runCatching { nsd.stopServiceDiscovery(it) } }; on = null; round++ }

    /** A rede contou algo: aparece na hora; depois quem mantém na tela é a batida na porta. */
    private fun tell() {
        for (f in found.values) {
            if (added.add(f.hex)) live[f.hex] = f to SystemClock.elapsedRealtime() else live[f.hex]?.let { live[f.hex] = f to it.second }
        }
        publish()
    }

    /** Sem resposta por 3,5 segundos o aparelho sai da tela. A tela só é avisada quando algo muda. */
    private fun publish() {
        val now = SystemClock.elapsedRealtime()
        live.values.removeAll { now - it.second > 3500 }
        val list = live.values.map { it.first }.sortedBy { it.name + it.hex }
        val key = list.joinToString("|") { it.hex + it.name + it.host + it.port }
        if (key != told) { told = key; changed(list) }
    }

    /** Uma vez por segundo, só enquanto procura, bate na porta de cada um. */
    private fun beat(mine: Int) {
        if (on == null || round != mine) return
        (live.values.map { it.first } + known()).distinctBy { it.hex }.forEach { probe(it, mine) }
        publish()
        main.postDelayed({ beat(mine) }, 1000)
    }

    private fun known(): List<Found> = memory.all.values.mapNotNull { v ->
        val f = (v as? String)?.split('\t') ?: return@mapNotNull null
        if (f.size != 7 || f[0] == me) return@mapNotNull null
        val host = runCatching { InetAddress.getByName(f[3]) }.getOrNull() ?: return@mapNotNull null
        Found(f[0], f[1], host, f[4].toIntOrNull() ?: return@mapNotNull null, f[2], f[5], f[6])
    }

    private fun remember(f: Found) {
        fun clean(s: String) = s.replace('\t', ' ')
        if (memory.all.size >= 24) memory.edit().clear().apply()
        memory.edit().putString(f.hex, listOf(f.hex, clean(f.name), clean(f.kind), f.host.hostAddress ?: return, f.port.toString(), clean(f.system), clean(f.version)).joinToString("\t")).apply()
    }

    /** Uma batida na porta: quem atende está ligado, com o Cometa aberto. */
    private fun probe(f: Found, mine: Int) {
        if (!probing.add(f.hex)) return
        Thread {
            runCatching { Net.dial(c, f.host, f.port, 1500).close() }.onSuccess {
            main.post { if (on != null && round == mine) { live[f.hex] = (live[f.hex]?.first ?: f) to SystemClock.elapsedRealtime(); publish() } }
            }
            main.post { probing.remove(f.hex) }
        }.start()
    }

    // O Android resolve um serviço de cada vez.
    private fun next() {
        if (busy) return
        val s = todo.removeFirstOrNull() ?: return
        busy = true
        nsd.resolveService(s, object : NsdManager.ResolveListener {
            override fun onResolveFailed(i: NsdServiceInfo, e: Int) {
                main.post { busy = false; if (on != null) { if (e == NsdManager.FAILURE_ALREADY_ACTIVE) main.postDelayed({ todo.add(s); next() }, 400); next() } }
            }
            override fun onServiceResolved(i: NsdServiceInfo) {
                main.post {
                    busy = false
                    val all = if (Build.VERSION.SDK_INT >= 34) i.hostAddresses else listOfNotNull(i.host)
                    val host = all.firstOrNull { it is Inet4Address } ?: all.firstOrNull()
                    val id = i.attributes["id"]?.let { String(it) }
                    if (on != null && host != null && id != null && id.length == 32 && id != me) {
                        val name = i.attributes["nome"]?.let { String(it) } ?: i.serviceName
                        fun text(k: String) = i.attributes[k]?.let { String(it) }
                        found[s.serviceName] = Found(id, name, host, i.port, text("tipo") ?: "mac", text("so") ?: "", text("v") ?: "")
                        remember(found[s.serviceName]!!)
                        tell()
                    }
                    if (on != null) next()
                }
            }
        })
    }
}

/** Deixa este Android ser encontrado. Só existe com o Cometa na tela. */
@Suppress("DEPRECATION")
class Beacon(private val c: Context, private val got: (Incoming, InetAddress) -> Unit) {
    private val nsd = c.getSystemService(NsdManager::class.java)
    private var door: java.net.ServerSocket? = null
    private var ad: NsdManager.RegistrationListener? = null
    /** Quem está sendo autorizado agora: ele conecta no mesmo instante, então espera a gravação terminar. */
    @Volatile var expect: ByteArray? = null
    private fun known(id: ByteArray): Peer? {
        for (n in 0..40) {
            Store.macs(c).firstOrNull { it.peer.id.contentEquals(id) }?.let { return it.peer }
            if (expect?.contentEquals(id) != true) return null
            Thread.sleep(100)
        }
        return null
    }

    fun start() {
        if (door != null) return
        val d = runCatching { java.net.ServerSocket(47800) }.getOrElse { runCatching { java.net.ServerSocket(0) }.getOrNull() } ?: return
        door = d
        val id = Store.myId(c); val name = Net.myName(c); val slots = java.util.concurrent.Semaphore(4)
        Thread({
            while (!d.isClosed) {
                val s = runCatching { d.accept() }.getOrNull() ?: break
                if (!slots.tryAcquire()) { runCatching { s.close() }; continue }
                Thread {
                    try { val i = Server.accept(s, id, name) { k -> known(k) }; got(i, s.inetAddress) }
                    catch (e: Exception) { runCatching { s.close() } } finally { slots.release() }
                }.start()
            }
        }, "cometa-porta").start()
        val l = object : NsdManager.RegistrationListener {
            override fun onRegistrationFailed(i: NsdServiceInfo, e: Int) {}
            override fun onUnregistrationFailed(i: NsdServiceInfo, e: Int) {}
            override fun onServiceRegistered(i: NsdServiceInfo) {}
            override fun onServiceUnregistered(i: NsdServiceInfo) {}
        }
        ad = l
        val i = NsdServiceInfo().apply {
            serviceName = name; serviceType = "_cometa._tcp"; port = d.localPort
            setAttribute("id", id.hex()); setAttribute("nome", name); setAttribute("tipo", Net.myKind(c))
            setAttribute("so", "Android " + Build.VERSION.RELEASE); setAttribute("v", BuildConfig.VERSION_NAME)
        }
        runCatching { nsd.registerService(i, NsdManager.PROTOCOL_DNS_SD, l) }.onFailure { ad = null }
    }

    fun stop() {
        ad?.let { runCatching { nsd.unregisterService(it) } }; ad = null
        door?.let { runCatching { it.close() } }; door = null
    }
}

object Net {
    fun myName(c: Context): String {
        val n = runCatching { android.provider.Settings.Global.getString(c.contentResolver, "device_name") }.getOrNull()
        return (n ?: Build.MODEL ?: "Android").take(40)
    }
    fun isTv(c: Context) = (c.getSystemService(android.app.UiModeManager::class.java).currentModeType == android.content.res.Configuration.UI_MODE_TYPE_TELEVISION) ||
        c.packageManager.hasSystemFeature("android.software.leanback") || c.packageManager.hasSystemFeature("amazon.hardware.fire_tv")
    /** Para quem chegou sem ter aparecido na busca: o nome diz se é um computador. */
    fun guessKind(name: String) = if (name.contains("mac", true)) "mac" else "cel"
    fun myKind(c: Context) = if (isTv(c)) "tv" else if (c.resources.configuration.smallestScreenWidthDp >= 600) "tab" else "cel"
    fun icon(kind: String) = when (kind) { "cel" -> R.drawable.i_cel; "tab" -> R.drawable.i_tab; "tv" -> R.drawable.i_tv; else -> R.drawable.i_mac }

    /** Rede local (Wi-Fi ou cabo), mesmo quando os dados móveis são a rede principal. */
    @Suppress("DEPRECATION")
    fun lan(c: Context): Network? {
        val m = c.getSystemService(ConnectivityManager::class.java)
        return m.allNetworks.firstOrNull { n ->
            val k = m.getNetworkCapabilities(n)
            k != null && !k.hasTransport(NetworkCapabilities.TRANSPORT_VPN) &&
                (k.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) || k.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET))
        }
    }

    /** Faixa e velocidade combinada entre o celular e o roteador. */
    @Suppress("DEPRECATION")
    fun wifi(c: Context): String {
        val i = runCatching { c.getSystemService(android.net.wifi.WifiManager::class.java).connectionInfo }.getOrNull()
        if (i == null || i.linkSpeed <= 0) return "Wi-Fi: sem informação"
        val band = when { i.frequency < 3000 -> "2,4 GHz"; i.frequency < 5925 -> "5 GHz"; else -> "6 GHz" }
        if (Build.VERSION.SDK_INT < 29) return "Wi-Fi: $band, ${i.linkSpeed} Mb/s"
        return "Wi-Fi: $band\nRecebe até ${i.rxLinkSpeedMbps} Mb/s, envia até ${i.txLinkSpeedMbps} Mb/s"
    }

    fun dial(c: Context, host: InetAddress, port: Int, ms: Int): Socket {
        // Sem rede Wi-Fi listada o celular pode ser o próprio ponto de acesso: tenta a rota normal.
        val s = lan(c)?.socketFactory?.createSocket() ?: Socket()
        try { s.connect(InetSocketAddress(host, port), ms) } catch (e: Exception) { runCatching { s.close() }; throw e }
        return s
    }
}
