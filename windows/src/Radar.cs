using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Cometa
{
    /// Os aparelhos por perto. Desenhada em 1000 x 625 e ampliada ou reduzida inteira.
    /// Fica na tela até a pessoa fechar (três pontinhos), e só procura enquanto está aberta.
    class Radar : Floating
    {
        const float BaseW = 1000, BaseH = 625;
        readonly Hub hub;
        public List<Nearby> Devices = new List<Nearby>();
        public string Note = "";
        /// Cartão com as informações de um aparelho (botão direito); nulo = fechado.
        public List<string> Card;
        bool paused; string hot;
        readonly System.Windows.Forms.Timer rest = new System.Windows.Forms.Timer { Interval = 300000 }, clear = new System.Windows.Forms.Timer { Interval = 8000 };
        static readonly PointF[] Spots = {
            new PointF(230, 215), new PointF(770, 215), new PointF(185, 405), new PointF(815, 405),
            new PointF(500, 485), new PointF(85, 290), new PointF(915, 290), new PointF(335, 510), new PointF(665, 510) };

        public Radar(Hub h)
        {
            hub = h; BackColor = Color.Black; Radius = 26;
            // Sem achar ninguém em 5 minutos, para de procurar.
            rest.Tick += (s, e) => { rest.Stop(); hub.Mdns.Stop(); paused = true; Invalidate(); };
            clear.Tick += (s, e) => { clear.Stop(); Note = ""; Invalidate(); };
        }

        public void Open()
        {
            var s = Screen.PrimaryScreen.WorkingArea;
            float w; if (!float.TryParse(Settings.Get("larguraRadar"), out w)) w = 760 * K;
            if (!Visible) SizeTo(w, s);
            // Já aberta, fica onde a pessoa deixou.
            if (!Visible) Location = new Point(s.Left + (s.Width - Width) / 2, s.Top + (s.Height - Height) / 2);
            Note = ""; Card = null; if (!Visible) { Show(); Look_(); } Activate(); Invalidate();
        }
        void SizeTo(float width, Rectangle s)
        {
            var w = (int)Math.Min(Math.Min(Math.Max(width, 520 * K), s.Width), s.Height * 1.6f);
            Size = new Size(w, (int)(w / 1.6f));
        }
        public void Shut()
        {
            rest.Stop(); clear.Stop(); if (hub.Mdns != null) hub.Mdns.Stop();
            Devices = new List<Nearby>(); Hide();
        }
        void Look_()
        {
            paused = false;
            hub.Mdns.Changed = l => hub.Post(() =>
            {
                if (!Visible || paused) return;
                Devices = l;
                rest.Stop(); if (l.Count == 0) rest.Start();
                Invalidate();
            });
            hub.Mdns.Look(); rest.Start(); Invalidate();
        }

        /// O recorte dos cantos acompanha o tamanho, como o desenho.
        protected override float Corner { get { return Radius * Width / BaseW; } }

        // MARK: Três pontinhos

        static readonly PointF Dots = new PointF(BaseW - 50, 40);
        public ContextMenuStrip Options()
        {
            var m = new ContextMenuStrip();
            m.Items.Add("Buscar de novo", null, (s, e) => { Shut(); Open(); });
            m.Items.Add("Informações deste computador", null, (s, e) => { Card = Mine(); Invalidate(); });
            m.Items.Add("Mostrar recebidos", null, (s, e) => hub.ShowReceived());
            var front = (ToolStripMenuItem)m.Items.Add("Sempre na frente", null, (s, e) => { TopMost = !TopMost; });
            front.Checked = TopMost;
            foreach (var session in hub.Sessions.ToArray())
            {
                var h = session;
                m.Items.Add("Desconectar " + h.Phone.Name, null, (s, e) => h.Disconnect());
            }
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("Fechar", null, (s, e) => Shut());
            return m;
        }
        List<string> Mine() { return new List<string> { "Nome: " + hub.Name, "Este computador", "IP: " + string.Join(", ", Mdns.Addresses().ToArray()), "Porta: " + hub.Listener.Port, "Cometa: " + Build.Version }; }
        bool OnDots(Point p) { return Math.Abs(p.X / Z - Dots.X) < 28 && Math.Abs(p.Y / Z - Dots.Y) < 22; }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Escape) return;
            if (Card != null) { Card = null; Invalidate(); } else Shut();
        }

        float Z { get { return Width / BaseW; } }
        Nearby Device(Point p)
        {
            float x = p.X / Z, y = p.Y / Z;
            for (int i = 0; i < Devices.Count && i < Spots.Length; i++)
                if (Math.Pow(x - Spots[i].X, 2) + Math.Pow(y - Spots[i].Y, 2) < 62 * 62) return Devices[i];
            return null;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Look.Smooth(g); g.ScaleTransform(Z, Z);
            var c = new PointF(500, 330);
            float[] rs = { 85, 150, 218 }; double[] alphas = { 0.55, 0.34, 0.2 };
            for (int i = 0; i < 3; i++)
            {
                for (int glow = 5; glow >= 1; glow--) Look.Ring(g, c, rs[i], Look.A(alphas[i] * 0.07), glow * 5);
                Look.Ring(g, c, rs[i], Look.A(alphas[i]), 1.5f);
            }
            Look.Write(g, "Cometa", 28, Look.Text, true, new RectangleF(0, 30, 1000, 40));
            Look.Write(g, string.Join("\u2009", "DISPOSITIVOS POR PERTO".Select(x => x.ToString())), 12, Look.Gold, true, new RectangleF(0, 72, 1000, 22));
            Disc(g, c, 44, "pc", "Este computador", true, false);
            for (int i = 0; i < Devices.Count && i < Spots.Length; i++)
            {
                var d = Devices[i];
                // Cada sistema com a sua cor e o nome embaixo.
                var tint = d.Kind == "pc" ? Color.FromArgb(125, 183, 232) : d.Kind == "mac" ? Color.FromArgb(217, 217, 222) : Look.Gold;
                // Brilho em volta do aro, na cor do sistema.
                for (int glow = 9; glow >= 1; glow--) Look.Ring(g, Spots[i], 38, Color.FromArgb(13, tint), glow * 4);
                Disc(g, Spots[i], 38, d.Kind, d.Name, false, hot == B.Hex(d.Id), tint, 3);
                var system = d.Kind == "pc" ? "Windows" : d.Kind == "mac" ? "Mac" : d.Kind == "tv" ? "TV" : "Android";
                var linked = hub.Find(d.Id);
                if (linked != null && linked.Link != null) system += " · conectado";
                Look.Write(g, system, 12, tint, true, new RectangleF(Spots[i].X - 85, Spots[i].Y + 38 + 26, 170, 18));
            }
            var line = Note;
            if (line.Length == 0 && paused) line = "Busca pausada. Clique para buscar de novo.";
            else if (line.Length == 0 && Devices.Count == 0) line = "Abra o Cometa no outro aparelho, no mesmo Wi-Fi.";
            Look.Write(g, line, 14, paused || Note.Length > 0 ? Look.Gold : Look.Soft, false, new RectangleF(40, 576, 920, 24));
            Look.Dots(g, Dots);
            using (var edge = Look.Round(new RectangleF(2, 2, BaseW - 4, BaseH - 4), 26)) Look.Stroke(g, edge, Look.A(0.55), 3);
            // Por aqui se puxa para aumentar ou diminuir.
            using (var p = new Pen(Look.Gold, 3) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawArc(p, BaseW - 51, BaseH - 51, 38, 38, 18, 54);
            if (Card != null)
            {
                var box = new RectangleF(270, 160, 460, 46 + Card.Count * 30);
                using (var shade = new SolidBrush(Color.FromArgb(170, 0, 0, 0))) g.FillRectangle(shade, 0, 0, BaseW, BaseH);
                using (var path = Look.Round(box, 18)) { Look.Fill(g, path, Look.Dark); Look.Stroke(g, path, Look.A(0.7), 2); }
                for (int i = 0; i < Card.Count; i++)
                    Look.Write(g, Card[i], 17, i == 0 ? Look.Gold : Look.Text, i == 0, new RectangleF(box.X + 24, box.Y + 22 + i * 30, box.Width - 48, 28), StringAlignment.Near);
            }
        }
        /// Botão direito: informações do aparelho (ou deste computador).
        public void Details(Point at)
        {
            var d = Device(at); float x = at.X / Z, y = at.Y / Z;
            if (d != null) Card = hub.Info(d);
            else if (Math.Pow(x - 500, 2) + Math.Pow(y - 330, 2) < 62 * 62)
                Card = Mine();
            Invalidate();
        }
        void Disc(Graphics g, PointF c, float r, string icon, string name, bool strong, bool lit, Color? tint = null, float width = 1.5f)
        {
            var color = tint ?? Look.Gold;
            using (var b = new SolidBrush(lit ? Look.Lit : Look.Dark)) g.FillEllipse(b, c.X - r, c.Y - r, 2 * r, 2 * r);
            Look.Ring(g, c, r, color, lit ? width + 1.5f : strong ? 2.5f : width);
            Look.Device(g, icon, c, r * 0.82f, color);
            Look.Write(g, name, 14, Look.Text, true, new RectangleF(c.X - 85, c.Y + r + 6, 170, 22));
        }

        // MARK: Mouse

        Point? pulling, moving; int startW;
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (Card != null) { Card = null; Invalidate(); return; }
            if (e.Button == MouseButtons.Right) { Details(e.Location); return; }
            if (e.Button != MouseButtons.Left) return;
            if (OnDots(e.Location)) { Options().Show(this, e.Location); return; }
            float x = e.X / Z, y = e.Y / Z;
            var d = Device(e.Location);
            if (x > 945 && y > 570) { pulling = MousePosition; startW = Width; }
            else if (d != null) Tapped(d);
            else if (paused) Look_();
            else moving = e.Location;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (pulling != null)
                SizeTo(Math.Max(startW + MousePosition.X - pulling.Value.X, startW + (MousePosition.Y - pulling.Value.Y) * 1.6f), Screen.FromControl(this).WorkingArea);
            else if (moving != null) Location = new Point(MousePosition.X - moving.Value.X, MousePosition.Y - moving.Value.Y);
            else Cursor = e.X / Z > 945 && e.Y / Z > 570 ? Cursors.SizeNWSE : OnDots(e.Location) ? Cursors.Hand : Device(e.Location) != null ? Cursors.Hand : Cursors.Default;
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (pulling != null) Settings.Set("larguraRadar", ((float)Width).ToString());
            pulling = null; moving = null;
        }

        void Tapped(Nearby d)
        {
            if (!d.Computer || d.Browses) { Go(d, new List<string>()); return; }
            // Computador com Cometa antigo não mostra a pasta dele: avisa, em vez de abrir a pasta daqui sem explicar.
            var m = new ContextMenuStrip();
            m.Items.Add("O Cometa de " + d.Name + " é antigo: atualize lá para ver a pasta dele").Enabled = false;
            m.Items.Add("Só enviar arquivos para ele…", null, (s, e) =>
            {
                using (var o = new OpenFileDialog { Multiselect = true, Title = "Enviar para " + d.Name })
                    if (o.ShowDialog() == DialogResult.OK) Go(d, o.FileNames.ToList());
            });
            m.Show(Cursor.Position);
        }
        public void Go(Nearby d, List<string> files)
        {
            hub.Reach(d, files, Say, ok => { });
        }
        void Say(string t) { Note = t; clear.Stop(); clear.Start(); Invalidate(); }

        // MARK: Soltar arquivos em cima de um aparelho

        void Over(DragEventArgs e)
        {
            var d = PhoneForm.Dropped(e) == null ? null : Device(PointToClient(new Point(e.X, e.Y)));
            e.Effect = d == null ? DragDropEffects.None : DragDropEffects.Copy;
            var now = d == null ? null : B.Hex(d.Id);
            if (now != hot) { hot = now; Invalidate(); }
        }
        protected override void OnDragEnter(DragEventArgs e) { Over(e); }
        protected override void OnDragOver(DragEventArgs e) { Over(e); }
        protected override void OnDragLeave(EventArgs e) { hot = null; Invalidate(); }
        protected override void OnDragDrop(DragEventArgs e)
        {
            var u = PhoneForm.Dropped(e); var d = Device(PointToClient(new Point(e.X, e.Y)));
            hot = null; Invalidate();
            if (u != null && d != null) { Activate(); Go(d, u.ToList()); }
        }
    }
}
