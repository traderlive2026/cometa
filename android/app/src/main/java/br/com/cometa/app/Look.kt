package br.com.cometa.app

import android.content.Context
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.RadialGradient
import android.graphics.RectF
import android.graphics.Shader
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.RippleDrawable
import android.content.res.ColorStateList
import android.view.Gravity
import android.view.View
import android.widget.Button
import android.view.ViewGroup.LayoutParams.MATCH_PARENT
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.TextView
import kotlin.math.cos
import kotlin.math.min
import kotlin.math.sin
import kotlin.math.sqrt

const val GOLD = 0xFFD8B483.toInt()
const val TEXT = 0xFFF4F1EC.toInt()
const val SOFT = 0xFFA39C92.toInt()
const val ICON = 0xFFC9C7C3.toInt()
const val DARK = 0xFF0B0A09.toInt()

fun Context.dp(v: Float) = v * resources.displayMetrics.density
fun Context.dp(v: Int) = (v * resources.displayMetrics.density).toInt()
fun Context.sp(v: Float) = android.util.TypedValue.applyDimension(android.util.TypedValue.COMPLEX_UNIT_SP, v, resources.displayMetrics)
private fun gold(a: Float) = (GOLD and 0xFFFFFF) or ((a * 255).toInt() shl 24)

private val medium = Typeface.create("sans-serif-medium", Typeface.NORMAL)
private val light = Typeface.create("sans-serif-light", Typeface.NORMAL)

fun Context.label(size: Float, color: Int, bold: Boolean = false, thin: Boolean = false) = TextView(this).apply {
    textSize = size; setTextColor(color); gravity = Gravity.CENTER
    typeface = if (bold) medium else if (thin) light else Typeface.DEFAULT
}

fun Context.pill(text: String, full: Boolean, tap: () -> Unit) = Button(this, null, 0).apply {
    this.text = text; textSize = 16f; isAllCaps = false; gravity = Gravity.CENTER; typeface = medium
    setTextColor(if (full) 0xFF15100A.toInt() else TEXT)
    val bg = GradientDrawable().apply { cornerRadius = dp(28f); if (full) setColor(GOLD) else { setColor(DARK); setStroke(dp(1), gold(.45f)) } }
    background = RippleDrawable(ColorStateList.valueOf(0x33FFFFFF), bg, null)
    setOnClickListener { tap() }
}

/** Um botão só com dois lados: o segundo, dourado, é o principal. */
fun Context.split(a: String, tapA: () -> Unit, b: String, tapB: () -> Unit) = LinearLayout(this).apply {
    background = GradientDrawable().apply { cornerRadius = dp(28f); setColor(DARK); setStroke(dp(1), gold(.45f)) }
    setPadding(dp(4), dp(4), dp(4), dp(4))
    fun side(v: Button) = addView(v, LinearLayout.LayoutParams(0, MATCH_PARENT, 1f))
    side(pill(a, false, tapA).apply {
        background = RippleDrawable(ColorStateList.valueOf(0x33FFFFFF), null, GradientDrawable().apply { cornerRadius = dp(28f); setColor(TEXT) })
    })
    side(pill(b, true, tapB))
}

fun Context.disc(icon: Int, size: Int, tint: Int, pad: Int) = ImageView(this).apply {
    setImageResource(icon); setColorFilter(tint); setPadding(pad, pad, pad, pad)
    background = RippleDrawable(ColorStateList.valueOf(gold(.3f)),
        GradientDrawable().apply { shape = GradientDrawable.OVAL; setColor(DARK); setStroke(dp(1), gold(.55f)) }, null)
    minimumWidth = size; minimumHeight = size
}

/** Anéis dourados. Só anima enquanto procura e com a tela à vista. */
class Rings(c: Context) : View(c) {
    var cy = 0.5f
    var radii = floatArrayOf(71f, 128f, 186f)
    var alphas = floatArrayOf(.55f, .34f, .16f)
    var progress = -1f; set(v) { field = v; invalidate() }
    /** Bytes por segundo medidos agora; -1 enquanto ainda não há medida. */
    var speed = -1L; set(v) { if (field != v) { field = v; invalidate() } }
    var pulse = false; set(v) { if (field != v) { field = v; invalidate() } }
    private val line = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE; strokeWidth = c.dp(1f) }
    private val arc = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE; strokeWidth = c.dp(6f); strokeCap = Paint.Cap.ROUND; color = GOLD }
    private val dot = Paint(Paint.ANTI_ALIAS_FLAG)
    private val number = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = TEXT; textSize = c.sp(28f); textAlign = Paint.Align.CENTER; typeface = medium }
    private val unit = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = GOLD; textSize = c.sp(13f); textAlign = Paint.Align.CENTER; typeface = medium; letterSpacing = .08f }
    private val glow = Paint()
    private val box = RectF()

    init { importantForAccessibility = IMPORTANT_FOR_ACCESSIBILITY_NO }

    fun set(center: Float, r: FloatArray, a: FloatArray) { if (cy != center || r !== radii) { cy = center; radii = r; alphas = a; shade(); invalidate() } }
    override fun onSizeChanged(w: Int, h: Int, ow: Int, oh: Int) = shade()
    private fun shade() {
        if (width == 0) return
        glow.shader = RadialGradient(width / 2f, height * cy, context.dp(230f),
            intArrayOf(0xFF5A432A.toInt(), 0xFF35281A.toInt(), 0xFF15110D.toInt(), 0x00070707), floatArrayOf(0f, .22f, .55f, 1f), Shader.TileMode.CLAMP)
    }

    /** Em tela estreita os anéis diminuem juntos: o de fora sempre cabe, com margem. */
    fun fit(dp: Float) = context.dp(dp) * min(1f, (width / 2f - context.dp(16f)) / context.dp(186f))

    override fun onDraw(g: Canvas) {
        val x = width / 2f; val y = height * cy
        g.drawColor(0xFF070707.toInt()); g.drawPaint(glow)
        for (i in radii.indices) if (progress < 0 || i < 2) { line.color = gold(alphas[i]); g.drawCircle(x, y, fit(radii[i]), line) }
        if (progress >= 0) {
            val r = fit(128f); box.set(x - r, y - r, x + r, y + r)
            g.drawArc(box, -90f, 360f * progress, false, arc)
            gauge(g, x, y)
        } else if (pulse && isShown) {
            val t = (android.os.SystemClock.uptimeMillis() % 2800) / 2800f
            line.color = gold(.5f * (1 - t)); g.drawCircle(x, y, fit(36f + 150f * t), line)
            postInvalidateDelayed(33)
        }
    }

    /** Velocímetro no anel de fora: os pontos acendem com a velocidade; todos acesos em 120 MB/s. */
    private fun gauge(g: Canvas, x: Float, y: Float) {
        val r = fit(186f)
        line.color = gold(.26f); box.set(x - r, y - r, x + r, y + r); g.drawArc(box, 135f, 270f, false, line)
        val lit = if (speed <= 0) 0 else (sqrt(speed / 120e6) * DOTS).toInt().coerceIn(1, DOTS)
        for (i in 0 until DOTS) {
            val a = Math.toRadians(135.0 + 270.0 * i / (DOTS - 1))
            dot.color = gold(if (i < lit) 1f else .22f)
            g.drawCircle(x + r * cos(a).toFloat(), y + r * sin(a).toFloat(), context.dp(2.4f), dot)
        }
        val (n, u) = speedText(speed)
        g.drawText(n, x, y + context.dp(174f), number); g.drawText(u, x, y + context.dp(194f), unit)
    }
    private companion object { const val DOTS = 46 }
}
