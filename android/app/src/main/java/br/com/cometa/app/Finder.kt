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
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.Socket

class Found(val hex: String, val name: String, val host: InetAddress, val port: Int)

/** Procura Macs na rede. Só trabalha entre [start] e [stop]. */
@Suppress("DEPRECATION")
class Finder(c: Context, private val changed: (List<Found>) -> Unit) {
    private val nsd = c.getSystemService(NsdManager::class.java)
    private val main = Handler(Looper.getMainLooper())
    private val found = LinkedHashMap<String, Found>()
    private val todo = ArrayDeque<NsdServiceInfo>()
    private var busy = false
    private var on: NsdManager.DiscoveryListener? = null

    fun start() {
        if (on != null) return
        found.clear(); todo.clear(); busy = false
        val l = object : NsdManager.DiscoveryListener {
            override fun onDiscoveryStarted(t: String) {}
            override fun onDiscoveryStopped(t: String) {}
            override fun onStartDiscoveryFailed(t: String, e: Int) { main.post { if (on === this) on = null } }
            override fun onStopDiscoveryFailed(t: String, e: Int) {}
            override fun onServiceFound(s: NsdServiceInfo) { main.post { if (on === this) { todo.add(s); next() } } }
            override fun onServiceLost(s: NsdServiceInfo) {
                main.post { if (on === this && found.remove(s.serviceName) != null) changed(found.values.toList()) }
            }
        }
        on = l
        runCatching { nsd.discoverServices("_cometa._tcp", NsdManager.PROTOCOL_DNS_SD, l) }.onFailure { on = null }
    }

    fun stop() { on?.let { runCatching { nsd.stopServiceDiscovery(it) } }; on = null }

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
                    if (on != null && host != null && id != null && id.length == 32) {
                        val name = i.attributes["nome"]?.let { String(it) } ?: i.serviceName
                        found[s.serviceName] = Found(id, name, host, i.port)
                        changed(found.values.toList())
                    }
                    if (on != null) next()
                }
            }
        })
    }
}

object Net {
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
        return "Wi-Fi do celular: $band\nRecebe até ${i.rxLinkSpeedMbps} Mb/s, envia até ${i.txLinkSpeedMbps} Mb/s"
    }

    fun dial(c: Context, host: InetAddress, port: Int, ms: Int): Socket {
        // Sem rede Wi-Fi listada o celular pode ser o próprio ponto de acesso: tenta a rota normal.
        val s = lan(c)?.socketFactory?.createSocket() ?: Socket()
        try { s.connect(InetSocketAddress(host, port), ms) } catch (e: Exception) { runCatching { s.close() }; throw e }
        return s
    }
}
