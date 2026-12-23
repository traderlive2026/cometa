package br.com.cometa.app

import android.Manifest
import android.app.Activity
import android.app.AlertDialog
import android.content.Intent
import android.content.pm.PackageManager
import android.content.pm.ShortcutInfo
import android.content.pm.ShortcutManager
import android.graphics.drawable.Icon
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.view.Gravity
import android.view.View
import android.view.ViewGroup.LayoutParams.MATCH_PARENT
import android.view.ViewGroup.LayoutParams.WRAP_CONTENT
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.PopupMenu
import android.widget.TextView
import kotlin.math.cos
import kotlin.math.sin

class MainActivity : Activity() {
    private lateinit var root: FrameLayout
    private lateinit var rings: Rings
    private lateinit var title: TextView
    private lateinit var sub: TextView
    private lateinit var percent: TextView
    private lateinit var core: ImageView
    private lateinit var head: TextView
    private lateinit var text: TextView
    private lateinit var buttons: LinearLayout
    private lateinit var devices: FrameLayout
    private lateinit var finder: Finder
    private var found: List<Found> = emptyList()
    private var pairing: Pairing? = null; private var pairName = ""; private var pairBusy = false
    private var newVersion: Updater.Release? = null; private var updating = false
    private var shown = ""; private var low = 0; private var lastSpeed = 0L
    private val tick = Runnable { render() }
    private lateinit var beacon: Beacon
    private val tv by lazy { Net.isTv(this) }
    /** Com o app na tela, procura e aparece para os outros; sem achar ninguém em 5 minutos, para tudo. */
    private var awake = false; private var onScreen = false
    private val rest = Runnable { if (pairing != null || pairBusy) nap() else { awake = false; found = emptyList(); render() } }
    private fun nap() { root.removeCallbacks(rest); root.postDelayed(rest, 5 * 60_000L) }
    private fun search() { awake = true; Hub.note = null; nap(); render() }
    private fun others() = found.filter { Hub.phase == Phase.OFF || it.hex != Hub.hex }

    /** Na TV a tela é baixa: tudo encolhe um pouco para caber igual ao celular. */
    override fun attachBaseContext(c: android.content.Context) {
        if (!Net.isTv(c)) return super.attachBaseContext(c)
        val k = android.content.res.Configuration(c.resources.configuration)
        k.densityDpi = (c.resources.displayMetrics.heightPixels * 160 / 720).coerceAtLeast(120)
        super.attachBaseContext(c.createConfigurationContext(k))
    }
    private val watch: () -> Unit = { render() }

    private fun at(w: Int, h: Int, gravity: Int, top: Int = 0, bottom: Int = 0, side: Int = 0) =
        FrameLayout.LayoutParams(w, h, gravity).apply { setMargins(side, top, side, bottom) }

    override fun onCreate(b: Bundle?) {
        super.onCreate(b)
        Updater.onTv = tv
        if (!tv) requestedOrientation = android.content.pm.ActivityInfo.SCREEN_ORIENTATION_PORTRAIT
        if (b == null) Hub.manual = false
        rings = Rings(this)
        title = label(22f, TEXT, bold = true); sub = label(15f, GOLD).apply { letterSpacing = .16f; isAllCaps = true }
        percent = label(72f, TEXT, thin = true); core = disc(R.drawable.i_envia, dp(72), ICON, dp(16))
        // Segurar o desenho do aparelho conectado mostra os dados dele. Ligado uma vez só: a tela se redesenha à vontade.
        holdForInfo(core) {
            val m = Store.macs(this).firstOrNull { it.hex == Hub.hex && Hub.phase != Phase.OFF } ?: return@holdForInfo
            val f = found.firstOrNull { it.hex == m.hex }
            info(m.hex, m.peer.name, m.kind, m.host, m.port, f?.system ?: "", f?.version ?: "")
        }
        if (tv) glow(core)
        head = label(20f, TEXT, bold = true); text = label(15f, SOFT)
        buttons = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        devices = FrameLayout(this)
        val menu = ImageView(this).apply {
            setImageResource(R.drawable.i_mais); setPadding(dp(12), dp(12), dp(12), dp(12)); contentDescription = "Mais opções"
            setOnClickListener { options(this) }
        }
        val words = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            addView(head); addView(text, LinearLayout.LayoutParams(MATCH_PARENT, WRAP_CONTENT).apply { topMargin = dp(6) })
            addView(buttons, LinearLayout.LayoutParams(MATCH_PARENT, WRAP_CONTENT).apply { topMargin = dp(20) })
        }
        if (tv) glow(menu)
        root = FrameLayout(this).apply {
            addView(rings, FrameLayout.LayoutParams(MATCH_PARENT, MATCH_PARENT))
            addView(devices, FrameLayout.LayoutParams(MATCH_PARENT, MATCH_PARENT))
            addView(percent, at(MATCH_PARENT, WRAP_CONTENT, Gravity.TOP)); addView(core, at(dp(72), dp(72), Gravity.TOP or Gravity.CENTER_HORIZONTAL))
            addView(title, at(MATCH_PARENT, WRAP_CONTENT, Gravity.TOP, side = dp(60))); addView(sub, at(MATCH_PARENT, WRAP_CONTENT, Gravity.TOP, side = dp(12)))
            addView(menu, at(dp(48), dp(48), Gravity.TOP or Gravity.END, side = dp(8)))
            addView(words, at(minOf(resources.displayMetrics.widthPixels - dp(48), dp(420)), WRAP_CONTENT, Gravity.BOTTOM or Gravity.CENTER_HORIZONTAL))
        }
        setContentView(root)
        if (Build.VERSION.SDK_INT >= 30) window.setDecorFitsSystemWindows(false)
        else @Suppress("DEPRECATION") { root.systemUiVisibility = View.SYSTEM_UI_FLAG_LAYOUT_STABLE or View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN or View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION }
        root.setOnApplyWindowInsetsListener { _, i ->
            @Suppress("DEPRECATION") val t = i.systemWindowInsetTop; @Suppress("DEPRECATION") val d = i.systemWindowInsetBottom
            fun top(v: View, m: Int) { (v.layoutParams as FrameLayout.LayoutParams).topMargin = t + m; v.requestLayout() }
            fun lift(v: View, m: Int) { (v.layoutParams as FrameLayout.LayoutParams).bottomMargin = d + m; v.requestLayout() }
            top(title, dp(20)); top(sub, dp(58)); top(menu, dp(11)); lift(words, dp(28)); if (low != d) { low = d; shown = ""; root.post { render() } }
            i
        }
        root.addOnLayoutChangeListener { _, l, t, r, bo, ol, ot, or, ob -> if (r - l != or - ol || bo - t != ob - ot) { shown = ""; root.post { render() } } }
        finder = Finder(this) { l ->
            found = l
            Store.macs(this).forEach { m -> l.firstOrNull { it.hex == m.hex && (it.kind != m.kind || it.port != m.port) }?.let { Store.save(this, Mac(m.peer, it.host.hostAddress, it.port, it.kind)) } }
            // Achou alguém: continua enquanto estiver na tela. Ficou sozinho: volta a contar os 5 minutos.
            if (others().isEmpty()) nap() else root.removeCallbacks(rest)
            auto(); render()
        }
        beacon = Beacon(applicationContext) { i, host -> runOnUiThread { arrived(i, host) } }
        if (Build.VERSION.SDK_INT < 29 && !Browse.allowed(this)) Browse.request(this)
        if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED)
            requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), 1)
    }

    override fun onStart() {
        super.onStart()
        Hub.keep = true; Hub.watchers.add(watch)
        if (Hub.wantFiles && Browse.allowed(this)) { Hub.wantFiles = false; Hub.poke() }
        shortcuts()
        // Tenta direto o último Mac usado, sem esperar a busca.
        val last = Store.last(this)
        if (Hub.phase == Phase.OFF && !Hub.manual && last != null && Store.macs(this).any { it.hex == last }) Hub.connect(this, last)
        onScreen = true; awake = true; nap(); shown = ""; render()
    }

    override fun onStop() { super.onStop(); root.removeCallbacks(tick); onScreen = false; root.removeCallbacks(rest); finder.stop(); beacon.stop(); found = emptyList(); Hub.watchers.remove(watch) }

    override fun onDestroy() {
        super.onDestroy()
        if (isFinishing) { pairing?.cancel(); Hub.keep = false; if (Hub.phase == Phase.ON || Hub.phase == Phase.CONNECTING) Hub.stop() }
    }

    private fun auto() {
        if (Hub.phase != Phase.OFF || Hub.manual || pairBusy || pairing != null) return
        val mine = Store.macs(this).map { it.hex }
        found.firstOrNull { it.hex in mine }?.let { Hub.connect(this, it.hex, it) }
    }

    private var pairFrom = ""
    /** Outro aparelho veio até este. */
    private fun arrived(i: Incoming, host: java.net.InetAddress) {
        when (i) {
            is Incoming.Pair -> if (!onScreen || pairing != null || pairBusy || Hub.phase == Phase.SENDING || Hub.phase == Phase.RECEIVING) i.p.cancel()
                else { pairing = i.p; pairName = i.p.who; pairHost = null; pairFrom = host.hostAddress ?: ""; Hub.note = null; render() }
            is Incoming.Linked -> if (onScreen) Hub.receive(this, i, host.hostAddress ?: "") else i.drop()
        }
    }

    private fun tap(f: Found) {
        Hub.manual = false; Hub.note = null
        if (Store.macs(this).any { it.hex == f.hex }) Hub.connect(this, f.hex, f) else pair(f)
    }

    private fun pair(f: Found) {
        if (pairBusy) return
        pairBusy = true; pairName = f.name; render()
        Thread {
            val p = runCatching {
                val s = Net.dial(this, f.host, f.port, 4000)
                try { Client.pair(s, Store.myId(this), Net.myName(this)) } catch (e: Exception) { s.close(); throw e }
            }.getOrNull()
            runOnUiThread {
                pairBusy = false
                if (isDestroyed) { p?.cancel(); return@runOnUiThread }
                pairing = p; pairHost = f
                if (p == null) { Hub.note = "Não consegui falar com ${f.name}"; Hub.detail = "Toque nele para tentar de novo."; Hub.good = false }
                render()
            }
        }.start()
    }
    private var pairHost: Found? = null

    private fun answer(yes: Boolean) {
        val p = pairing ?: return; val f = pairHost
        pairing = null; pairBusy = yes; render()
        if (f == null && yes) beacon.expect = p.id
        Thread {
            val peer = runCatching { p.finish(yes) }.getOrNull()
            runOnUiThread {
                pairBusy = false; if (peer == null) beacon.expect = null
                if (peer != null && f == null) {
                    // Quem pediu conecta em seguida; aqui basta lembrar dele.
                    val k = found.firstOrNull { it.hex == peer.id.hex() }
                    Store.save(this, Mac(peer, pairFrom, k?.port ?: 47800, k?.kind ?: Net.guessKind(peer.name))); shortcuts()
                } else if (peer != null && f != null && peer.id.hex() == f.hex) {
                    Store.save(this, Mac(peer, f.host.hostAddress, f.port, f.kind)); Store.last(this, f.hex)
                    shortcuts(); Hub.connect(this, f.hex, f)
                } else if (yes) { Hub.note = "Não foi autorizado"; Hub.detail = "Confirme o mesmo número nos dois aparelhos."; Hub.good = false }
                shown = ""; render()
            }
        }.start()
    }

    /** Faz os aparelhos aparecerem direto no menu Compartilhar do Android. */
    private fun shortcuts() {
        val m = getSystemService(ShortcutManager::class.java)
        runCatching {
            m.dynamicShortcuts = Store.macs(this).take(3).map {
                ShortcutInfo.Builder(this, it.hex).setShortLabel(it.peer.name).apply { if (Build.VERSION.SDK_INT >= 29) setLongLived(true) }
                    .setIcon(Icon.createWithResource(this, R.mipmap.ic_launcher))
                    .setCategories(setOf("br.com.cometa.app.MAC"))
                    .setIntent(Intent(this, MainActivity::class.java).setAction(Intent.ACTION_VIEW)).build()
            }
        }
    }

    private fun render() {
        if (root.height == 0) return
        val p = Hub.phase; val moving = p == Phase.SENDING || p == Phase.RECEIVING
        val state = when {
            pairing != null -> "codigo"; pairBusy -> "autorizando"; moving -> "$p"; p == Phase.ON -> "ligado"
            p == Phase.CONNECTING -> "ligando"; !awake -> "parado"; found.isEmpty() -> "procurando"; else -> "achou"
        }
        val quiet = !onScreen || !awake || moving || p == Phase.CONNECTING
        if (quiet || pairing != null || pairBusy) finder.stop() else finder.start()
        if (quiet) beacon.stop() else beacon.start()
        val key = state + Hub.note + Hub.mac + found.joinToString { it.hex } + newVersion?.version + updating + Hub.wantFiles
        if (key != shown) { shown = key; build(state) }
        if (moving) {
            rings.progress = Hub.fraction()
            // O número muda duas vezes por segundo, para dar para ler; se o envio travar, ele cai a zero.
            val now = android.os.SystemClock.uptimeMillis()
            if (now - lastSpeed >= 500) { lastSpeed = now; rings.speed = Hub.meter.rate(now) }
            root.removeCallbacks(tick); root.postDelayed(tick, 500)
            percent.text = if (Hub.total > 0) "${(Hub.fraction() * 100).toInt()}%" else "…"
            head.text = if (Hub.count > 1) "Arquivo ${Hub.index} de ${Hub.count}" else Hub.file
        }
    }

    private fun build(state: String) {
        val moving = Hub.phase == Phase.SENDING || Hub.phase == Phase.RECEIVING
        // Os mesmos anéis, na mesma altura, em todas as telas.
        val center = CENTER
        rings.set(center, BASE, BASE_A)
        if (!moving) { rings.progress = -1f; rings.speed = -1; lastSpeed = 0 }
        rings.pulse = state == "procurando" || state == "ligando" || state == "autorizando"
        percent.visibility = if (moving || state == "codigo") View.VISIBLE else View.GONE
        percent.textSize = if (moving) 72f else 54f; percent.letterSpacing = if (moving) -.03f else .06f
        core.visibility = if (moving || state == "codigo") View.GONE else View.VISIBLE
        val cy = (root.height * center).toInt()
        (core.layoutParams as FrameLayout.LayoutParams).topMargin = cy - dp(36); core.requestLayout()
        percent.measure(0, 0); (percent.layoutParams as FrameLayout.LayoutParams).topMargin = cy - percent.measuredHeight / 2; percent.requestLayout()
        devices.removeAllViews(); buttons.removeAllViews()
        // No controle remoto, o desenho do aparelho conectado também pode ser escolhido.
        core.isFocusable = tv && state == "ligado"
        val done = state == "ligado" && Hub.note != null
        core.setImageResource(if (done && Hub.good) R.drawable.i_ok else if (state == "ligado" || state == "ligando") Net.icon(Hub.kind) else R.drawable.i_envia)
        core.setColorFilter(if (state == "ligado") GOLD else ICON)
        val names = state in listOf("ligado", "ligando") || moving
        title.text = if (state == "codigo" || state == "autorizando") pairName else if (names) Hub.mac else getString(R.string.app)
        sub.text = when (state) {
            "procurando" -> "Procurando aparelhos…"; "parado" -> "Busca pausada"; "achou" -> if (found.size == 1) "1 aparelho por perto" else "${found.size} aparelhos por perto"
            "codigo" -> "Autorizar"; "autorizando" -> "Autorizando…"; "ligando" -> "Conectando…"
            "SENDING" -> "Enviando…"; "RECEIVING" -> "Recebendo…"; else -> "Conectado"
        }
        fun say(a: String, b: String) { head.text = a; text.text = b }
        fun add(t: String, full: Boolean, tap: () -> Unit) = buttons.addView(pill(t, full, tap),
            LinearLayout.LayoutParams(MATCH_PARENT, dp(54)).apply { topMargin = dp(10) })
        when (state) {
            "procurando" -> say(Hub.note ?: "", if (Hub.note != null) Hub.detail else "Abra o Cometa no outro aparelho, no mesmo Wi-Fi.")
            "parado" -> { say(Hub.note ?: "", if (Hub.note != null) Hub.detail else ""); add("Buscar dispositivos", true) { search() } }
            "achou" -> { say(Hub.note ?: "", if (Hub.note != null) Hub.detail else ""); place(62) }
            "autorizando" -> say("Confirme também no outro aparelho", "Falta ele responder.")
            "codigo" -> {
                percent.text = pairing!!.code.let { it.take(3) + " " + it.drop(3) }
                say("O outro aparelho mostra este número?", "Se for igual, confirme aqui e lá. É só esta vez.")
                add("É igual, autorizar", true) { answer(true) }; add("Não é igual", false) { answer(false) }
            }
            "ligando" -> say("", "")
            "SENDING", "RECEIVING" -> { say(Hub.file, ""); add("Cancelar", false) { Hub.cancel() } }
            "ligado" -> {
                place(56)
                if (done) say(Hub.note!!, Hub.detail)
                else if (Hub.wantFiles) {
                    say("Mostrar fotos e arquivos no computador?", "Só enquanto estiver conectado. Você libera uma vez.")
                    add("Liberar", true) { allow() }; add("Agora não", false) { Hub.wantFiles = false; Hub.tell() }
                } else say("", "")
                // O aviso de que deu certo some sozinho; problema fica até a pessoa ver.
                if (done && Hub.good) Hub.note.let { n -> Hub.main.postDelayed({ if (Hub.note === n) { Hub.note = null; Hub.tell() } }, 6000) }
                val off = { Hub.manual = true; Hub.note = null; Hub.stop() }
                // No controle remoto, dois botões separados: só o escolhido fica dourado.
                val row = if (tv) LinearLayout(this).apply {
                    addView(pill("Arquivos", false) { tvFiles() }, LinearLayout.LayoutParams(0, MATCH_PARENT, 1f).apply { marginEnd = dp(8) })
                    addView(pill("Desligar", false) { off() }, LinearLayout.LayoutParams(0, MATCH_PARENT, 1f).apply { marginStart = dp(8) })
                } else split("Desligar", { off() }, "Arquivos") { pick() }
                buttons.addView(row, LinearLayout.LayoutParams(MATCH_PARENT, dp(if (tv) 50 else 56)).apply { topMargin = dp(10) })
            }
        }
        newVersion?.let { v ->
            if (!moving && state != "codigo") add("Atualizando para a versão ${v.version}…", false) {}
        }
        head.visibility = if (head.text.isEmpty()) View.GONE else View.VISIBLE
        text.visibility = if (text.text.isEmpty()) View.GONE else View.VISIBLE
        // No envio, o nome do arquivo fica logo abaixo da velocidade, e não colado no botão.
        head.maxLines = if (!moving) 4 else if (root.height < dp(720)) 1 else 2
        head.ellipsize = if (moving && head.maxLines == 1) android.text.TextUtils.TruncateAt.MIDDLE else android.text.TextUtils.TruncateAt.END
        (buttons.layoutParams as LinearLayout.LayoutParams).topMargin =
            if (moving) maxOf(dp(8), root.height - low - dp(28 + 64 + 54) - cy - dp(216)) else dp(20)
        buttons.requestLayout()
        core.contentDescription = if (state == "ligado") "Informações do aparelho" else null
        if (tv) { val l = buttons.getChildAt(buttons.childCount - 1)
            for (i in 0 until buttons.childCount) (buttons.getChildAt(i) as? LinearLayout)?.let { b -> for (k in 0 until b.childCount) glow(b.getChildAt(k)) } ?: glow(buttons.getChildAt(i))
            // Com um pedido de permissão na tela, o controle já começa em "Liberar".
            val first = if (state == "ligado" && Hub.wantFiles && !done) buttons.getChildAt(0) else null
            (first ?: devices.getChildAt(0) ?: l)?.let { v -> v.post { v.requestFocus() } } }
    }

    /** Toque curto faz o de sempre; segurar por 2 segundos mostra as informações. */
    @Suppress("ClickableViewAccessibility")
    private fun holdForInfo(v: View, show: () -> Unit) {
        var shown = false; var x = 0f; var y = 0f
        val long = Runnable { shown = true; v.performHapticFeedback(android.view.HapticFeedbackConstants.LONG_PRESS); v.isPressed = false; show() }
        fun down() { shown = false; v.removeCallbacks(long); v.postDelayed(long, 2000) }
        fun up(click: Boolean) { v.removeCallbacks(long); if (click && !shown) v.performClick() }
        v.setOnTouchListener { _, e ->
            when (e.actionMasked) {
                android.view.MotionEvent.ACTION_DOWN -> { x = e.rawX; y = e.rawY; v.isPressed = true; down() }
                android.view.MotionEvent.ACTION_MOVE -> if (kotlin.math.hypot(e.rawX - x, e.rawY - y) > android.view.ViewConfiguration.get(this).scaledTouchSlop) { shown = true; up(false); v.isPressed = false }
                android.view.MotionEvent.ACTION_UP -> { v.isPressed = false; up(true) }
                android.view.MotionEvent.ACTION_CANCEL -> { v.isPressed = false; up(false) }
            }
            true
        }
        // No controle remoto vale o mesmo com o botão OK.
        var held = false
        v.setOnKeyListener { _, code, e ->
            if (code != android.view.KeyEvent.KEYCODE_DPAD_CENTER && code != android.view.KeyEvent.KEYCODE_ENTER) return@setOnKeyListener false
            if (e.action == android.view.KeyEvent.ACTION_DOWN) { if (e.repeatCount == 0) { held = true; down() } }
            else if (held) { held = false; up(true) }
            true
        }
    }

    private fun info(hex: String, name: String, kind: String, ip: String?, port: Int, system: String, version: String) {
        val type = when (kind) { "cel" -> "Celular"; "tab" -> "Tablet"; "tv" -> "TV"; "pc" -> "Computador Windows"; "mac" -> "Mac"; else -> "Aparelho" }
        val lines = ArrayList<String>()
        lines.add("Tipo: $type"); lines.add("IP: ${ip ?: "desconhecido"}"); if (port > 0) lines.add("Porta: $port")
        if (system.isNotEmpty()) lines.add("Sistema: $system")
        if (version.isNotEmpty()) lines.add("Cometa: $version")
        lines.add("Autorizado: " + if (Store.macs(this).any { it.hex == hex }) "sim" else "ainda não")
        lines.add("Código: " + hex.take(8))
        if (Hub.hex == hex && Hub.phase != Phase.OFF) lines.add("Situação: conectado")
        AlertDialog.Builder(this).setTitle(name).setMessage(lines.joinToString("\n")).setPositiveButton("Fechar", null).show()
    }

    /** Coloca os aparelhos em volta, no anel do meio. */
    private fun place(size0: Int) {
        val r = rings.fit(128f).toDouble(); val x = root.width / 2.0; val y = root.height * CENTER.toDouble(); val size = rings.fit(size0.toFloat()).toInt()
        val mine = Store.macs(this).map { it.hex }
        others().take(5).forEachIndexed { i, f ->
            val a = Math.toRadians(doubleArrayOf(-90.0, 150.0, 30.0, 210.0, -30.0)[i])
            val box = LinearLayout(this).apply {
                orientation = LinearLayout.VERTICAL; gravity = Gravity.CENTER_HORIZONTAL
                addView(disc(Net.icon(f.kind), size, if (f.hex in mine || i == 0) GOLD else ICON, size / 4), LinearLayout.LayoutParams(size, size))
                addView(label(14f, TEXT, bold = true).apply { text = f.name; maxLines = 1; ellipsize = android.text.TextUtils.TruncateAt.END },
                    LinearLayout.LayoutParams(dp(120), WRAP_CONTENT).apply { topMargin = dp(6) })
                contentDescription = "Conectar ao ${f.name}"; setOnClickListener { tap(f) }; if (tv) glow(this)
                holdForInfo(this) { info(f.hex, f.name, f.kind, f.host.hostAddress, f.port, f.system, f.version) }
            }
            devices.addView(box, FrameLayout.LayoutParams(dp(120), WRAP_CONTENT).apply {
                leftMargin = (x + r * cos(a) - dp(60)).toInt().coerceIn(0, root.width - dp(120)); topMargin = (y + r * sin(a) - size / 2).toInt()
            })
        }
    }

    /** No controle remoto, o que está escolhido cresce um pouco e clareia. */
    private fun glow(v: View) {
        v.isFocusable = true
        fun paint(on: Boolean) {
            val b = v as? android.widget.Button
            if (b == null) { v.alpha = if (on) 1f else .75f; return }
            b.setTextColor(if (on) 0xFF15100A.toInt() else TEXT)
            b.background = android.graphics.drawable.GradientDrawable().apply {
                cornerRadius = dp(28f); setColor(if (on) GOLD else DARK); setStroke(dp(1), (GOLD and 0xFFFFFF) or 0x73000000)
            }
        }
        v.setOnFocusChangeListener { x, on ->
            val grow = if (on && x !is android.widget.Button) 1.08f else 1f
            x.animate().scaleX(grow).scaleY(grow).setDuration(120).start(); paint(on)
        }
        paint(v.isFocused)
    }

    /**
     * A TV não tem seletor de arquivos: a lista de Downloads é feita aqui.
     * Sem a permissão de todos os arquivos, o Android mostra só o que o próprio Cometa recebeu.
     */
    private fun tvFiles() {
        val base = android.provider.MediaStore.Files.getContentUri("external")
        val dir = android.os.Environment.getExternalStoragePublicDirectory(android.os.Environment.DIRECTORY_DOWNLOADS).path
        val names = ArrayList<String>(); val uris = ArrayList<Uri>(); val types = ArrayList<String>()
        runCatching {
            contentResolver.query(base, arrayOf("_id", "_display_name", "mime_type"), "_data LIKE ? AND mime_type IS NOT NULL", arrayOf("$dir/%"), "date_modified DESC")?.use {
                while (it.moveToNext() && names.size < 200) {
                    names.add(it.getString(1) ?: continue); uris.add(android.content.ContentUris.withAppendedId(base, it.getLong(0))); types.add(it.getString(2))
                }
            }
        }
        val d = AlertDialog.Builder(this).setTitle("Downloads").setNegativeButton("Fechar", null)
        if (names.isEmpty()) d.setMessage("Nenhum arquivo recebido ainda.")
        else d.setItems(names.toTypedArray()) { _, i ->
            AlertDialog.Builder(this).setTitle(names[i])
                .setPositiveButton("Abrir") { _, _ ->
                    runCatching { startActivity(Intent(Intent.ACTION_VIEW).setDataAndType(uris[i], types[i]).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)) }
                        .onFailure { android.widget.Toast.makeText(this, "A TV não tem um app que abra este arquivo.", android.widget.Toast.LENGTH_LONG).show() }
                }
                .setNeutralButton("Enviar ao computador") { _, _ ->
                    val hex = Hub.hex.ifEmpty { Store.last(this) ?: "" }
                    if (hex.isNotEmpty()) Hub.send(this, hex, listOf(uris[i]))
                }.show()
        }
        d.show()
    }

    private var asked = false
    private fun allow() {
        // O pacote comum numa TV troca para o de TV, onde a permissão fica gravada.
        if (tv && !BuildConfig.TV && Build.VERSION.SDK_INT >= 30) {
            AlertDialog.Builder(this).setTitle("Versão para TV").setMessage("Nesta TV a permissão só fica gravada na versão do Cometa para TV. Instalar agora?")
                .setNegativeButton("Agora não", null).setPositiveButton("Instalar") { _, _ ->
                    android.widget.Toast.makeText(this, "Procurando a versão para TV…", android.widget.Toast.LENGTH_LONG).show()
                    Updater.check { r, _ ->
                        if (r == null) android.widget.Toast.makeText(this, "Não consegui baixar. Verifique a internet.", android.widget.Toast.LENGTH_LONG).show()
                        else if (canUpdate()) Updater.install(this, r) { m -> if (m.isNotEmpty()) android.widget.Toast.makeText(this, m, android.widget.Toast.LENGTH_LONG).show() }
                    }
                }.show()
            return
        }
        if (Browse.allowed(this)) { android.widget.Toast.makeText(this, "Acesso aos arquivos já liberado.", android.widget.Toast.LENGTH_SHORT).show(); return }
        asked = true; Browse.request(this)
    }

    // Seletor do próprio Android: rápido e sem pedir acesso a todas as fotos.
    private fun pick() {
        val i = Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType("*/*").putExtra(Intent.EXTRA_ALLOW_MULTIPLE, true)
        runCatching { @Suppress("DEPRECATION") startActivityForResult(i, 2) }
    }

    override fun onRequestPermissionsResult(code: Int, p: Array<String>, r: IntArray) {
        if (code != 3) return
        if (Browse.allowed(this)) { Hub.wantFiles = false; Hub.poke(); Hub.tell() }
        // Recusado "para sempre": o Android nem mostra a pergunta, então leva aos ajustes do app.
        else if (asked && r.isNotEmpty() && !shouldShowRequestPermissionRationale(Manifest.permission.WRITE_EXTERNAL_STORAGE))
            runCatching { startActivity(Intent(android.provider.Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.parse("package:$packageName"))) }
        asked = false
    }

    @Deprecated("API clássica, sem bibliotecas extras")
    override fun onActivityResult(code: Int, result: Int, d: Intent?) {
        if (code != 2 || result != RESULT_OK || d == null) return
        val uris = ArrayList<Uri>(); d.clipData?.let { c -> for (k in 0 until c.itemCount) uris.add(c.getItemAt(k).uri) }
        if (uris.isEmpty()) d.data?.let { uris.add(it) }
        val hex = Hub.hex.ifEmpty { Store.last(this) ?: "" }
        if (uris.isNotEmpty() && hex.isNotEmpty()) Hub.send(this, hex, uris)
    }

    /** Atualizar fecha o app, então não pode ser no meio de um envio. */
    private fun canUpdate(): Boolean {
        val busy = Hub.phase == Phase.SENDING || Hub.phase == Phase.RECEIVING
        if (busy) android.widget.Toast.makeText(this, "Atualize quando o envio terminar.", android.widget.Toast.LENGTH_LONG).show()
        return !busy && !updating
    }

    private fun options(v: View) = PopupMenu(this, v, Gravity.END).apply {
        val macs = Store.macs(this@MainActivity)
        macs.forEachIndexed { i, m -> menu.add(0, i, 0, "Esquecer ${m.peer.name}") }
        menu.add(0, 104, 1, "Buscar dispositivos")
        menu.add(0, 103, 1, "Acesso do computador aos arquivos")
        menu.add(0, 100, 1, "Procurar atualização")
        menu.add(0, 102, 1, "Detalhes da velocidade")
        menu.add(0, 101, 2, "Versão ${BuildConfig.VERSION_NAME}").isEnabled = false
        setOnMenuItemClickListener {
            if (it.itemId == 100) { if (canUpdate()) { updating = true; Updater.check { r, reached ->
                updating = false
                if (r != null && canUpdate()) {
                    updating = true; newVersion = r
                    Updater.install(this@MainActivity, r) { err ->
                        updating = false; newVersion = null; Hub.note = if (err.isEmpty()) null else "Não deu para atualizar"; Hub.detail = err; Hub.good = false; shown = ""; render()
                    }
                } else if (r == null) {
                    Updater.clean(applicationContext)
                    Hub.note = if (reached) "Você já tem a versão mais nova" else "Não consegui verificar"
                    Hub.detail = if (reached) "" else "Veja a internet e tente de novo."; Hub.good = reached
                }
                shown = ""; render()
            } } } else if (it.itemId == 104) search()
            else if (it.itemId == 103) allow()
            else if (it.itemId == 102) AlertDialog.Builder(this@MainActivity).setTitle("Velocidade")
                .setMessage(Net.wifi(this@MainActivity) + "\n\n" + Hub.report.ifEmpty { "Envie um arquivo grande e volte aqui." })
                .setPositiveButton("Fechar", null).show()
            else AlertDialog.Builder(this@MainActivity).setMessage("Esquecer ${macs[it.itemId].peer.name}? Para usar de novo, será preciso autorizar.")
                .setNegativeButton("Voltar", null).setPositiveButton("Esquecer") { _, _ ->
                    Store.forget(this@MainActivity, macs[it.itemId].hex); shortcuts()
                    if (Hub.hex == macs[it.itemId].hex) { Hub.note = null; Hub.stop() }
                }.show()
            true
        }
    }.show()

    private companion object {
        val BASE = floatArrayOf(71f, 128f, 186f); val BASE_A = floatArrayOf(.55f, .4f, .24f); const val CENTER = .44f
    }
}
