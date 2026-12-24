using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Cometa
{
    static class Look
    {
        public static readonly Color Gold = Color.FromArgb(216, 180, 131), Dark = Color.FromArgb(11, 10, 9),
            Text = Color.FromArgb(244, 241, 236), Soft = Color.FromArgb(163, 156, 145), Lit = Color.FromArgb(51, 38, 26);
        public static Color A(double alpha) { return Color.FromArgb((int)(Math.Min(1, alpha) * 255), Gold); }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            var p = new GraphicsPath(); float d = Math.Max(0.1f, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }
        static readonly System.Collections.Generic.Dictionary<string, Font> fonts = new System.Collections.Generic.Dictionary<string, Font>();
        public static Font Font(float size, bool bold)
        {
            var key = size + (bold ? "b" : ""); Font f;
            if (!fonts.TryGetValue(key, out f)) fonts[key] = f = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
            return f;
        }
        public static void Write(Graphics g, string s, float size, Color c, bool bold, RectangleF r, StringAlignment align = StringAlignment.Center)
        {
            using (var b = new SolidBrush(c))
            using (var f = new StringFormat(StringFormatFlags.NoWrap) { Alignment = align, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
            {
                if (s.IndexOf('\n') >= 0) f.FormatFlags = 0;
                g.DrawString(s, Font(size, bold), b, r, f);
            }
        }
        public static void Smooth(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        }
        public static void Fill(Graphics g, GraphicsPath p, Color c) { using (var b = new SolidBrush(c)) g.FillPath(b, p); }
        public static void Stroke(Graphics g, GraphicsPath p, Color c, float w) { using (var pen = new Pen(c, w)) g.DrawPath(pen, p); }
        public static void Ring(Graphics g, PointF c, float r, Color color, float w) { using (var p = new Pen(color, w)) g.DrawEllipse(p, c.X - r, c.Y - r, 2 * r, 2 * r); }

        /// Os três pontinhos discretos que abrem as opções.
        public static void Dots(Graphics g, PointF c)
        {
            using (var b = new SolidBrush(A(0.8))) for (int i = -1; i <= 1; i++) g.FillEllipse(b, c.X + i * 7 - 2, c.Y - 2, 4, 4);
        }

        /// Desenhos simples dos aparelhos, sem depender de fontes de ícones.
        public static void Device(Graphics g, string kind, PointF c, float z, Color color)
        {
            using (var p = new Pen(color, z * 0.09f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var fill = new SolidBrush(Color.FromArgb(200, color)))
            {
                Action<float, float, float, float, float> box = (x, y, w, h, r) =>
                {
                    using (var path = Round(new RectangleF(c.X + x * z, c.Y + y * z, w * z, h * z), r * z)) { g.FillPath(fill, path); g.DrawPath(p, path); }
                };
                Action<float, float, float, float> line = (x0, y0, x1, y1) => g.DrawLine(p, c.X + x0 * z, c.Y + y0 * z, c.X + x1 * z, c.Y + y1 * z);
                switch (kind)
                {
                    case "cel": box(-0.26f, -0.46f, 0.52f, 0.92f, 0.1f); break;
                    case "tab": box(-0.34f, -0.46f, 0.68f, 0.92f, 0.08f); break;
                    case "tv": box(-0.52f, -0.36f, 1.04f, 0.62f, 0.05f); line(-0.22f, 0.42f, 0.22f, 0.42f); break;
                    case "pc": box(-0.48f, -0.4f, 0.96f, 0.62f, 0.05f); line(0, 0.25f, 0, 0.4f); line(-0.22f, 0.42f, 0.22f, 0.42f); break;
                    case "down": line(0, -0.34f, 0, 0.34f); line(-0.24f, 0.1f, 0, 0.34f); line(0.24f, 0.1f, 0, 0.34f); break;
                    case "ok": line(-0.3f, 0.02f, -0.08f, 0.24f); line(-0.08f, 0.24f, 0.32f, -0.22f); break;
                    case "alert": line(0, -0.3f, 0, 0.08f); line(0, 0.3f, 0, 0.31f); break;
                    case "folder": box(-0.45f, -0.22f, 0.9f, 0.56f, 0.08f); line(-0.4f, -0.32f, -0.1f, -0.32f); break;
                    case "search": g.DrawEllipse(p, c.X - 0.4f * z, c.Y - 0.4f * z, 0.55f * z, 0.55f * z); line(0.08f, 0.08f, 0.4f, 0.4f); break;
                    case "file": box(-0.3f, -0.42f, 0.6f, 0.84f, 0.08f); break;
                    default: box(-0.38f, -0.34f, 0.76f, 0.52f, 0.05f); line(-0.52f, 0.32f, 0.52f, 0.32f); break;
                }
            }
        }
    }

    /// Janela sem moldura, de cantos redondos, sempre por cima e fora da barra de tarefas.
    class Floating : Form
    {
        public readonly float K;   // escala da tela (125%, 150%…)
        protected float Radius = 28;
        /// Raio do recorte dos cantos, em pontos da tela: tem que acompanhar a borda desenhada.
        protected virtual float Corner { get { return Radius * K; } }
        public Floating()
        {
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) K = g.DpiX / 96f;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None; BackColor = Look.Dark; DoubleBuffered = true; AllowDrop = true; KeyPreview = true;
        }
        protected override CreateParams CreateParams
        {
            get { var p = base.CreateParams; p.ExStyle |= 0x80; p.ClassStyle |= 0x20000; return p; }   // sem Alt+Tab; com sombra
        }
        protected virtual bool Native { get { return false; } }
        /// Verdadeiro no Windows 11; no 10 a janela fica de cantos retos.
        protected bool Round11;
        [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int what, ref int value, int size);
        bool Dwm(int what, int value) { try { return DwmSetWindowAttribute(Handle, what, ref value, 4) == 0; } catch (DllNotFoundException) { return false; } }
        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            // Janela de computador: quem arredonda é o próprio Windows, sem serrilhado e sem sobras ao redimensionar.
            if (Native) { Region = null; Round11 = Dwm(33, 2) && Dwm(34, ColorTranslator.ToWin32(Look.Gold)); Invalidate(); return; }
            if (Round11) { Dwm(33, 0); Round11 = false; }
            using (var p = Look.Round(new RectangleF(0, 0, Width, Height), Corner)) Region = new Region(p);
            Invalidate();
        }
    }
}
