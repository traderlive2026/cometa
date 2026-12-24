using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Cometa
{
    /// O celular no canto da tela: solte arquivos em cima dele e eles vão direto.
    class PhoneForm : Floating
    {
        // Celular e tablet: em pé. TV e computador: deitados.
        bool Tv { get { return hub.PhoneKind == "tv" || hub.Computer; } }
        float SmallW { get { return Tv ? 310 : 178; } }
        float SmallH { get { return Tv ? 238 : 306; } }
        float Ratio { get { return SmallW / SmallH; } }
        float Line { get { return Tv ? 340 : 430; } }
        string Saved { get { return Tv ? "alturaTV" : "altura"; } }
        bool wasTv; int turn;
        readonly Session hub;
        public readonly Browser Browser;
        public bool Big;
        bool hot;
        readonly ContextMenuStrip menu = new ContextMenuStrip();

        public PhoneForm(Session h)
        {
            hub = h; Browser = new Browser(h, K) { Visible = false };
            Browser.Shrink = () => Toggle();
            Controls.Add(Browser);
            Radius = 30;
            Size = Scale(SmallW, SmallH);
        }
        protected override bool Native { get { return hub.Computer; } }
        /// Aparece sem tirar o teclado do programa em uso.
        protected override bool ShowWithoutActivation { get { return true; } }
        new Size Scale(float w, float h) { return new Size((int)Math.Round(w * K), (int)Math.Round(h * K)); }

        public void Place()
        {
            wasTv = Tv;
            if (hub.Computer) { PlaceComputer(); return; }
            SetBig(false); Size = Scale(SmallW, SmallH);
            var s = Screen.PrimaryScreen.WorkingArea;
            var at = new Point(s.Right - Width - 8, s.Bottom - Height - 8);
            var saved = Settings.Get("lugar").Split(',');
            int x, y;
            if (saved.Length == 2 && int.TryParse(saved[0], out x) && int.TryParse(saved[1], out y))
                foreach (var sc in Screen.AllScreens)
                {
                    var i = Rectangle.Intersect(sc.WorkingArea, new Rectangle(x, y, Width, Height));
                    if (i.Width > 90 && i.Height > 90) at = new Point(x, y);
                }
            Location = at;
        }
        /// Outro computador: uma janela só, do tamanho que a pessoa deixar, onde ela puser.
        void PlaceComputer()
        {
            var s = Screen.PrimaryScreen.WorkingArea;
            var size = Settings.Get("janelaPC").Split(','); var at = Settings.Get("lugarPC").Split(',');
            int w, h, x, y;
            if (size.Length != 2 || !int.TryParse(size[0], out w) || !int.TryParse(size[1], out h)) { w = (int)(760 * K); h = (int)(520 * K); }
            w = Math.Min(Math.Max(w, (int)(360 * K)), s.Width); h = Math.Min(Math.Max(h, (int)(300 * K)), s.Height);
            var where = new Point(s.Left + (s.Width - w) / 2, s.Top + (s.Height - h) / 2);
            if (at.Length == 2 && int.TryParse(at[0], out x) && int.TryParse(at[1], out y))
                foreach (var sc in Screen.AllScreens)
                {
                    var i = Rectangle.Intersect(sc.WorkingArea, new Rectangle(x, y, w, h));
                    if (i.Width > 90 && i.Height > 90) where = new Point(x, y);
                }
            Big = true; Browser.Visible = true; Bounds = new Rectangle(where, new Size(w, h)); PerformLayout();
        }
        public void Remember() { if (hub.Computer) Settings.Set("lugarPC", Left + "," + Top); }
        void SetBig(bool big)
        {
            if (big == Big) return;
            Big = big; Browser.Visible = big;
            if (big) Browser.Show(Browser.Files); else Browser.Clear();
            Invalidate();
        }
        /// Muda o tamanho mantendo a proporção de celular e o canto oposto parado.
        void Stretch(float height, Rectangle from, bool keepRight, bool keepTop)
        {
            var max = Screen.FromControl(this).WorkingArea.Height;
            var h = (int)Math.Min(Math.Max(height, SmallH * K), max); var w = (int)Math.Round(h * Ratio);
            SetBig(h >= Line * K);
            Bounds = new Rectangle(keepRight ? from.Right - w : from.Left, keepTop ? from.Top : from.Bottom - h, w, h);
        }
        void Fit(float h)
        {
            var s = Screen.FromControl(this).WorkingArea; var c = new Point(Left + Width / 2, Top + Height / 2);
            Stretch(h, Bounds, c.X > s.Left + s.Width / 2, c.Y < s.Top + s.Height / 2);
            var b = Bounds;
            Location = new Point(Math.Max(s.Left, Math.Min(b.X, s.Right - b.Width)), Math.Max(s.Top, Math.Min(b.Y, s.Bottom - b.Height)));
        }
        /// Cabe num espaço, para várias ficarem lado a lado.
        public void FitInside(int w, int h)
        {
            if (hub.Computer) { Size = new Size(Math.Max((int)(360 * K), Math.Min(Width, w)), Math.Max((int)(300 * K), Math.Min(Height, h))); return; }
            int height = (int)Math.Min(Math.Min(Height, h), w / Ratio);
            Stretch(Math.Max(height, SmallH * K), Bounds, false, true);
        }
        public void Toggle() { Toggle(true); }
        void Toggle(bool focus)
        {
            if (hub.Computer) { if (focus) Activate(); return; }
            if (Big) Fit(SmallH * K);
            else { float h; if (!float.TryParse(Settings.Get(Saved), out h) || h < Line * K) h = (Tv ? 480 : 640) * K; Fit(h); if (focus) Activate(); }
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (Browser != null && hub.Computer) Browser.Bounds = new Rectangle((int)(16 * K), (int)(12 * K), Width - (int)(32 * K), Height - (int)(24 * K));
            else if (Browser != null) Browser.Bounds = new Rectangle((int)(28 * K), (int)(24 * K), Width - (int)(56 * K), Height - (int)((Tv ? 58 : 48) * K));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Look.Smooth(g); g.ScaleTransform(K, K);
            float w = Width / K, h = Height / K;
            if (hub.Computer)
            {
                // Só a tela: cantos redondos e um aro dourado.
                g.Clear(Look.Dark);
                // No Windows 11 a borda é desenhada pelo sistema; aqui só o realce de quando se solta um arquivo.
                if (hot || !Round11)
                    using (var shape = Look.Round(new RectangleF(1.5f, 1.5f, w - 3, h - 3), Round11 ? 7 : 1)) Look.Stroke(g, shape, Look.A(hot ? 1 : 0.7), hot ? 2.5f : 1.4f);
                return;
            }
            var body = new RectangleF(14, 14, w - 28, h - (Tv ? 38 : 28));
            var c = new PointF(w / 2, body.Y + (Tv ? 74 : 118));
            // A moldura da janela e, dentro dela, o corpo do celular.
            float glow = Big ? 190 : 105;
            using (var shape = Look.Round(body, Tv ? 6 : 28))
            {
                var state = g.Save(); g.SetClip(shape, CombineMode.Intersect);
                using (var circle = new GraphicsPath())
                {
                    circle.AddEllipse(c.X - glow, c.Y - glow, 2 * glow, 2 * glow);
                    using (var b = new PathGradientBrush(circle))
                    {
                        b.CenterPoint = c;
                        var blend = new ColorBlend(); blend.Colors = new[] { Look.Dark, Color.FromArgb(51, 38, 26), Color.FromArgb(107, 79, 46) }; blend.Positions = new[] { 0f, 0.65f, 1f };
                        b.InterpolationColors = blend; g.FillPath(b, circle);
                    }
                }
                if (!Big) Small(g, body, c);
                g.Restore(state);
                Look.Stroke(g, shape, Look.A(hot ? 1 : 0.6), hot ? 2.5f : 1.2f);
            }
            if (Tv)
            {
                // Moldura fina por dentro e dois pés.
                using (var inner = Look.Round(RectangleF.Inflate(body, -7, -7), 3)) Look.Stroke(g, inner, Look.A(0.25), 1);
                using (var gold = new SolidBrush(Look.Gold))
                {
                    if (hub.Computer)
                    {
                        // Monitor: um pé no meio.
                        g.FillRectangle(gold, body.X + body.Width / 2 - 3, body.Bottom, 6, 11);
                        g.FillRectangle(gold, body.X + body.Width / 2 - 30, body.Bottom + 11, 60, 4);
                    }
                    else
                    {
                        g.FillRectangle(gold, body.X + 40, body.Bottom, 4, 14);
                        g.FillRectangle(gold, body.Right - 44, body.Bottom, 4, 14);
                    }
                }
            }
            Grip(g, body);
            if (!Big) Look.Dots(g, DotsAt);
        }
        PointF DotsAt { get { return new PointF(Width / K - 34, 30); } }
        bool OnDots(Point p) { return !Big && Math.Abs(p.X / K - DotsAt.X) < 17 && Math.Abs(p.Y / K - DotsAt.Y) < 14; }
        void Small(Graphics g, RectangleF body, PointF c)
        {
            string a = hub.Phone != null ? hub.Phone.Name : "", b = hub.Lost ? "Desconectado" : "Conectado", icon = hub.PhoneKind; var tint = Look.Text;
            if (hub.State == State.Busy && !hot)
            {
                var p = hub.Progress;
                Look.Ring(g, c, 54, Look.A(0.25), 1); Look.Ring(g, c, 70, Look.A(0.16), 1);
                float f = p.Total > 0 ? Math.Min(1f, (float)p.Done / p.Total) : 0;
                using (var pen = new Pen(Look.Gold, 5) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawArc(pen, c.X - 54, c.Y - 54, 108, 108, -90, 360 * Math.Max(f, 0.001f));
                Look.Write(g, p.Total > 0 ? (int)(f * 100) + "%" : "…", 30, Look.Text, false, new RectangleF(body.X, c.Y - 20, body.Width, 40));
                var parts = p.Name.Split('/'); a = parts[parts.Length - 1];
                b = (p.Sending ? "Enviando" : "Recebendo") + (p.Count > 1 ? " " + p.Index + " de " + p.Count : "…");
            }
            else
            {
                float[] rs = { 32, 52, 70 }; double[] os = { 0.6, 0.36, 0.18 };
                for (int i = 0; i < 3; i++) Look.Ring(g, c, rs[i], Look.A(hot ? os[i] * 1.8 : os[i]), 1);
                if (hot) { a = "Solte aqui"; b = "Vai direto"; icon = "down"; tint = Look.Gold; }
                else if (hub.State == State.Done) { a = hub.DoneA; b = hub.DoneB; icon = hub.DoneGood ? "ok" : "alert"; tint = Look.Gold; }
                using (var back = new SolidBrush(Look.Dark)) g.FillEllipse(back, c.X - 21, c.Y - 21, 42, 42);
                Look.Ring(g, c, 21, Look.A(0.55), 1);
                Look.Device(g, icon, c, 22, tint);
            }
            Look.Write(g, a, 14, Look.Text, true, new RectangleF(body.X + 8, body.Y + (Tv ? 140 : 214), body.Width - 16, 20));
            Look.Write(g, b, 12, Look.Soft, false, new RectangleF(body.X + 8, body.Y + (Tv ? 161 : 235), body.Width - 16, 18));
        }
        /// Um arco dourado no canto virado para o centro da tela mostra por onde puxar.
        void Grip(Graphics g, RectangleF body)
        {
            var s = Screen.FromControl(this).WorkingArea;
            bool left = Left + Width / 2 > s.Left + s.Width / 2, top = Top + Height / 2 > s.Top + s.Height / 2;
            if (top && !left) return;   // ali ficam os três pontinhos
            var c = new PointF(left ? body.X + 28 : body.Right - 28, top ? body.Y + 28 : body.Bottom - 28);
            float start = left ? (top ? 180 : 90) : (top ? 270 : 0);
            using (var p = new Pen(Look.Gold, 3) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawArc(p, c.X - 23, c.Y - 23, 46, 46, start + 18, 54);
        }

        // MARK: Mouse

        class Pull { public bool Left, Top; public Rectangle From; public Point Mouse; }
        Pull pulling; Point? moving;
        Pull Corner(Point p)
        {
            float z = 40 * K;
            if ((p.X > z && p.X < Width - z) || (p.Y > z && p.Y < Height - z)) return null;
            return new Pull { Left = p.X < Width / 2, Top = p.Y < Height / 2, From = Bounds, Mouse = MousePosition };
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right || OnDots(e.Location)) { ShowMenu(e.Location); return; }
            pulling = Corner(e.Location);
            if (pulling == null) moving = new Point(e.X, e.Y);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (pulling != null && hub.Computer)
            {
                var now = MousePosition; var f = pulling.From;
                int dx = (now.X - pulling.Mouse.X) * (pulling.Left ? -1 : 1), dy = (now.Y - pulling.Mouse.Y) * (pulling.Top ? -1 : 1);
                int nw = Math.Max((int)(360 * K), f.Width + dx), nh = Math.Max((int)(300 * K), f.Height + dy);
                Bounds = new Rectangle(pulling.Left ? f.Right - nw : f.Left, pulling.Top ? f.Bottom - nh : f.Top, nw, nh);
            }
            else if (pulling != null)
            {
                var now = MousePosition;
                float dx = (now.X - pulling.Mouse.X) * (pulling.Left ? -1 : 1), dy = (now.Y - pulling.Mouse.Y) * (pulling.Top ? -1 : 1);
                Stretch(Math.Max(pulling.From.Height + dy, (pulling.From.Width + dx) / Ratio), pulling.From, pulling.Left, !pulling.Top);
            }
            else if (moving != null && e.Button == MouseButtons.Left) Location = new Point(MousePosition.X - moving.Value.X, MousePosition.Y - moving.Value.Y);
            else Cursor = OnDots(e.Location) ? Cursors.Hand : Corner(e.Location) != null ? Cursors.SizeAll : Cursors.Default;
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (pulling != null && hub.Computer) { Settings.Set("janelaPC", Width + "," + Height); Remember(); }
            else if (pulling != null) { if (Height < Line * K) Fit(SmallH * K); else Settings.Set(Saved, ((float)Height).ToString()); }
            else if (moving != null && hub.Computer) Remember();
            else if (moving != null && !Big) Settings.Set("lugar", Left + "," + Top);
            pulling = null; moving = null; Invalidate();
        }
        protected override void OnMouseDoubleClick(MouseEventArgs e) { base.OnMouseDoubleClick(e); if (!Big && e.Button == MouseButtons.Left) hub.ShowReceived(); }
        public ContextMenuStrip Menu_ { get { return menu; } }
        public void ShowMenu(Point at)
        {
            menu.Items.Clear();
            if (hub.State == State.Busy) menu.Items.Add("Cancelar envio", null, (s, e) => hub.Cancel());
            if (hub.CanReconnect) menu.Items.Add("Reconectar", null, (s, e) => hub.Reconnect(t => { }));
            if (hub.Computer) Browser.AddViews(menu.Items);
            if (!hub.Computer) menu.Items.Add(Big ? "Deixar pequeno" : "Ver fotos e arquivos", null, (s, e) => Toggle());
            menu.Items.Add("Mostrar recebidos", null, (s, e) => hub.ShowReceived());
            menu.Items.Add("Informações do aparelho", null, (s, e) => MessageBox.Show(this, string.Join("\n", hub.ConnectedInfo().ToArray()), "Informações do aparelho"));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Fechar", null, (s, e) => hub.Disconnect());
            menu.Show(this, at);
        }

        // MARK: Soltar arquivos

        /// Arrastando do aparelho de outra janelinha para esta.
        bool Between { get { return VirtualDrag.Active && VirtualDrag.Source != hub; } }

        public static string[] Dropped(DragEventArgs e) { return VirtualDrag.Active ? null : e.Data.GetData(DataFormats.FileDrop) as string[]; }
        void Hot(bool on) { if (hot != on) { hot = on; Invalidate(); } }
        public void Over(DragEventArgs e) { bool ok = hub.Link != null && (Dropped(e) != null || Between); e.Effect = ok ? DragDropEffects.Copy : DragDropEffects.None; Hot(ok); }
        public void Drop(DragEventArgs e)
        {
            var u = Dropped(e); Hot(false);
            if (u != null) hub.Send(u, Big ? Browser.DropFolder : null);
            else if (Between) hub.CopyFrom(VirtualDrag.Source, VirtualDrag.All, Big ? Browser.DropFolder : null);
        }
        protected override void OnDragEnter(DragEventArgs e) { Over(e); }
        protected override void OnDragOver(DragEventArgs e) { Over(e); }
        protected override void OnDragLeave(EventArgs e) { Hot(false); }
        protected override void OnDragDrop(DragEventArgs e) { Drop(e); }
        public void Refresh2()
        {
            if (Visible && wasTv != Tv) Place();
            if (hub.Lost) Browser.Off();
            Invalidate(); Browser.Invalidate();
        }
        /// Conexão nova: computador já abre mostrando a pasta Downloads dele.
        public void Connected()
        {
            if (turn == hub.Turn) return;
            turn = hub.Turn;
            if (hub.Computer) { Browser.Folder = ""; Browser.Show(false); }
            else if (Big) Browser.Show(Browser.Files);
        }
    }
}
