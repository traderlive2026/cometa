package br.com.cometa.app

import android.app.Activity
import android.content.Intent
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.drawable.GradientDrawable
import android.net.Uri
import android.os.Bundle
import android.view.Gravity
import android.view.View
import android.view.ViewGroup.LayoutParams.MATCH_PARENT
import android.view.ViewGroup.LayoutParams.WRAP_CONTENT
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.TextView

/** Cartão pequeno do menu Compartilhar: envia direto e some, sem abrir o app. */
class ShareActivity : Activity() {
    private lateinit var title: TextView; private lateinit var line: TextView; private lateinit var dial: Dial
    private var began = false
    private val watch: () -> Unit = { render() }

    @Suppress("DEPRECATION")
    override fun onCreate(b: Bundle?) {
        super.onCreate(b)
        title = label(17f, TEXT, bold = true).apply { gravity = Gravity.START }; line = label(14f, SOFT).apply { gravity = Gravity.START; maxLines = 2 }
        dial = Dial()
        val card = LinearLayout(this).apply {
            gravity = Gravity.CENTER_VERTICAL; setPadding(dp(16), dp(14), dp(8), dp(14)); elevation = dp(12f)
            background = GradientDrawable().apply { cornerRadius = dp(28f); setColor(DARK); setStroke(dp(1), 0x47D8B483) }
            addView(dial, LinearLayout.LayoutParams(dp(52), dp(52)))
            addView(LinearLayout(this@ShareActivity).apply { orientation = LinearLayout.VERTICAL; addView(title); addView(line) },
                LinearLayout.LayoutParams(0, WRAP_CONTENT, 1f).apply { marginStart = dp(14) })
            addView(ImageView(this@ShareActivity).apply {
                setImageResource(R.drawable.i_x); setPadding(dp(13), dp(13), dp(13), dp(13)); contentDescription = "Cancelar envio"
                setOnClickListener { if (Hub.phase == Phase.SENDING) Hub.cancel() else if (!Hub.keep) Hub.stop(); finish() }
            }, LinearLayout.LayoutParams(dp(48), dp(48)))
        }
        val root = FrameLayout(this).apply {
            addView(card, FrameLayout.LayoutParams(MATCH_PARENT, WRAP_CONTENT, Gravity.BOTTOM).apply { setMargins(dp(16), dp(16), dp(16), dp(28)) })
            // Tocar fora esconde o cartão; o envio continua na notificação.
            setOnClickListener { finish() }
        }
        card.isClickable = true
        root.setOnApplyWindowInsetsListener { v, i -> v.setPadding(0, 0, 0, i.systemWindowInsetBottom); i }
        setContentView(root)
        val uris: List<Uri> = if (intent.action == Intent.ACTION_SEND_MULTIPLE) intent.getParcelableArrayListExtra<Uri>(Intent.EXTRA_STREAM) ?: emptyList()
            else listOfNotNull(intent.getParcelableExtra<Uri>(Intent.EXTRA_STREAM))
        val macs = Store.macs(this)
        val hex = intent.getStringExtra(Intent.EXTRA_SHORTCUT_ID)?.takeIf { h -> macs.any { it.hex == h } }
            ?: macs.firstOrNull { it.hex == Store.last(this) }?.hex ?: macs.firstOrNull()?.hex
        when {
            hex == null -> { title.text = "Nenhum Mac autorizado"; line.text = "Abra o Cometa uma vez para autorizar o seu." }
            uris.isEmpty() -> { title.text = "Por enquanto, só arquivos"; line.text = "Texto e links ainda não são enviados." }
            else -> { Hub.watchers.add(watch); if (b == null) Hub.send(this, hex, uris); Hub.note = null; began = true
                title.text = "Enviando para ${macs.first { it.hex == hex }.peer.name}"; line.text = "Conectando…" }
        }
    }

    private fun render() {
        if (!began) return
        val n = Hub.note
        if (Hub.phase == Phase.SENDING) { dial.value = Hub.fraction(); line.text = "${(Hub.fraction() * 100).toInt()}%" + if (Hub.count > 1) ", arquivo ${Hub.index} de ${Hub.count}" else "" }
        else if (n != null) {
            began = false; title.text = n; line.text = Hub.detail; dial.value = if (Hub.good) 1f else 0f
            title.postDelayed({ finish() }, if (Hub.good) 1300 else 4000)
        }
    }

    override fun onDestroy() { super.onDestroy(); Hub.watchers.remove(watch) }

    private inner class Dial : View(this) {
        var value = 0f; set(v) { field = v; invalidate() }
        private val p = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE; strokeWidth = dp(4f); strokeCap = Paint.Cap.ROUND }
        override fun onDraw(g: Canvas) {
            val m = dp(4f); p.color = 0xFF3A3026.toInt(); g.drawOval(m, m, width - m, height - m, p)
            p.color = GOLD; g.drawArc(m, m, width - m, height - m, -90f, 360 * value, false, p)
        }
    }
}
