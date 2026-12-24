using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Cometa
{
    /// Um arquivo, pasta ou foto do celular.
    class Entry
    {
        public string n { get; set; } public string p { get; set; } public int d { get; set; }
        public long s { get; set; } public double t { get; set; } public long i { get; set; } public long? v { get; set; }
        public bool Dir { get { return d == 1; } }
        public string Path { get { return p ?? n; } }
    }
    class Page { public List<Entry> e { get; set; } public int o { get; set; } }

    /// A Galeria e os Arquivos do celular, desenhados inteiros por aqui: só o que aparece na tela é pintado.
    class Browser : Control
    {
        readonly Session hub; readonly float k;
        public bool Files; public string Folder = "";
        public readonly List<Entry> Items = new List<Entry>();
        int more = -1, turn; bool busy; string note = "";
        float scroll; readonly HashSet<int> selected = new HashSet<int>(); int anchor = -1;
        public Action Shrink = () => { };
        /// Pasta onde cai o que for solto aqui; nulo = Downloads do celular.
        public string DropFolder { get { return Files && Folder.Length > 0 && Query.Length == 0 ? Folder : null; } }

        public Browser(Session h, float scale)
        {
            hub = h; k = scale; AllowDrop = true; BackColor = Look.Dark;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Selectable, true);
            find = new TextBox { BorderStyle = BorderStyle.None, BackColor = Look.Lit, ForeColor = Look.Text, Visible = false, Font = new Font("Segoe UI", 10f) };
            Controls.Add(find);
            // Só procura quando a pessoa para de digitar.
            wait.Tick += (s, e) => { wait.Stop(); Show(true); };
            find.TextChanged += (s, e) => { if (!quiet) { wait.Stop(); wait.Start(); } };
        }
        readonly TextBox find; bool quiet;
        readonly System.Windows.Forms.Timer wait = new System.Windows.Forms.Timer { Interval = 350 };
        public string Search { get { return find.Text; } set { find.Text = value; } }
        void Unfind() { quiet = true; find.Text = ""; quiet = false; wait.Stop(); }
        void PlaceFind()
        {
            find.Visible = Pc && Files;
            find.Bounds = new Rectangle((int)(34 * k), (int)(40 * k), Math.Max(10, Width - (int)(46 * k)), (int)(20 * k));
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); if (find != null) { PlaceFind(); scroll = Math.Max(0, Math.Min(scroll, Content - Area.Height)); Invalidate(); } }

        float W { get { return Width / k; } }
        float H { get { return Height / k; } }
        bool Pc { get { return hub.Computer; } }
        bool Rows { get { return Pc ? Mode == 1 : Files; } }
        /// Como mostrar os arquivos de um computador: 0 ícones, 1 lista, 2 miniaturas grandes.
        public int Mode { get { int m; return int.TryParse(Settings.Get("modo"), out m) && m >= 0 && m <= 2 ? m : 0; } }
        bool Large { get { return Pc && Mode == 2; } }
        public void SetMode(int m)
        {
            Settings.Set("modo", m.ToString()); scroll = 0; waiting.Clear(); asked.Clear();
            foreach (var b in cache.Values) b.Dispose(); cache.Clear(); Invalidate();
        }
        public void AddViews(ToolStripItemCollection to)
        {
            var names = new[] { "Ícones", "Lista", "Miniaturas grandes" };
            for (int i = 0; i < 3; i++) { int m = i; var one = new ToolStripMenuItem(names[i], null, (s, e) => SetMode(m)) { Checked = Mode == i }; to.Add(one); }
        }
        RectangleF Views { get { return new RectangleF(4, 3, 28, 22); } }
        string Query { get { return Pc && Files ? find.Text.Trim() : ""; } }
        float Top_ { get { return (Files && Folder.Length > 0 ? 66 : 36) + (Pc && Files ? 32 : 0); } }
        RectangleF Area { get { return new RectangleF(0, Top_, W, Math.Max(0, H - Top_ - 72)); } }
        RectangleF Tabs { get { float w = Math.Min(W, 300); return new RectangleF((W - w) / 2, H - 36, w, 35); } }
        RectangleF Back { get { return new RectangleF(0, Pc ? 66 : 34, 78, 24); } }
        RectangleF Minus { get { return new RectangleF(W - 28, 3, 26, 22); } }
        RectangleF Stop { get { return new RectangleF(W - 84, H - 66, 84, 24); } }
        int Columns { get { return Pc ? Math.Max(2, (int)(W / (Large ? 196 : 122))) : Math.Max(3, (int)(W / 125)); } }
        float CellW { get { return Rows ? W : (float)Math.Floor((W - (Columns - 1) * 2) / Columns); } }
        float CellH { get { return Rows ? 40 : Large ? 190 : Pc ? 118 : CellW; } }
        RectangleF Cell(int i)
        {
            var a = Area;
            if (Rows) return new RectangleF(0, a.Y + i * 40 - scroll, W, 40);
            return new RectangleF((i % Columns) * (CellW + 2), a.Y + (i / Columns) * (CellH + 2) - scroll, CellW, CellH);
        }
        float Content { get { return Rows ? Items.Count * 40 : ((Items.Count + Columns - 1) / Columns) * (CellH + 2); } }
        int At(PointF p)
        {
            if (!Area.Contains(p)) return -1;
            int first = Rows ? (int)(scroll / 40) : (int)(scroll / (CellH + 2)) * Columns;
            for (int i = Math.Max(0, first); i < Items.Count && Cell(i).Top < Area.Bottom; i++) if (Cell(i).Contains(p)) return i;
            return -1;
        }

        // MARK: Conteúdo

        public void Show(bool files)
        {
            Files = files; PlaceFind(); Items.Clear(); more = -1; turn++; busy = false; waiting.Clear(); selected.Clear(); anchor = -1; scroll = 0;
            Load(0); Invalidate();
        }
        /// Sem conexão a lista fica vazia, com o aviso, até reconectar ou fechar.
        public void Off() { if (Items.Count > 0 || note != Gone) { Clear(); note = Gone; Invalidate(); } }
        const string Gone = "Desconectado.\nOs três pontinhos têm as opções.";
        public void Open(string p) { Unfind(); Folder = p; Show(true); }
        public void Clear() { Unfind(); turn++; Items.Clear(); more = -1; Folder = ""; waiting.Clear(); selected.Clear(); foreach (var b in cache.Values) b.Dispose(); cache.Clear(); }

        void Load(int from)
        {
            if (busy) return;
            busy = true; int mine = turn;
            if (from == 0) note = "Abrindo…";
            var q = new Dictionary<string, object> { { "o", from } };
            byte op = (byte)(Files ? 1 : 2); bool searching = false;
            if (Files) q["p"] = Folder;
            // No computador, a galeria e a busca olham todas as pastas.
            if (Pc && (!Files || Query.Length > 0)) { op = 7; searching = true; q = new Dictionary<string, object> { { "q", Query } }; if (!Files) q["m"] = 1; if (Query.Length > 0) note = "Procurando…"; }
            hub.Ask(op, q, (s, d) =>
            {
                if (turn != mine) return;
                busy = false;
                Page g = null;
                if (s == 0) try { g = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Page>(Encoding.UTF8.GetString(d)); } catch (Exception) { }
                if (g == null || g.e == null)
                {
                    note = s == 1 ? "Libere " + hub.OnDevice + ":\nabra o Cometa e escolha Liberar." : s == 3 ? "Sem resposta.\nVeja se o Cometa " + (hub.PhoneKind == "tv" ? "da TV" : "do " + hub.Device) + " está atualizado." : "Não consegui abrir esta pasta.";
                }
                else
                {
                    if (Files && !searching) foreach (var e in g.e) e.p = Folder.Length == 0 ? e.n : Folder + "/" + e.n;
                    note = g.e.Count == 0 && from == 0 ? (searching && Files ? "Nada encontrado." : "Nada por aqui.") : "";
                    more = g.o; Items.AddRange(g.e);
                }
                Invalidate();
            });
        }

        // MARK: Miniaturas

        // As que estão na tela primeiro; o que já rolou para longe é esquecido.
        readonly Dictionary<string, Bitmap> cache = new Dictionary<string, Bitmap>();
        readonly List<Entry> waiting = new List<Entry>(); readonly HashSet<string> asked = new HashSet<string>(); int flying;
        static readonly string[] Pictures = { ".jpg", ".jpeg", ".png", ".webp", ".heic", ".heif", ".gif", ".mp4", ".mov", ".mkv", ".webm", ".3gp" };
        Bitmap Thumb(Entry e)
        {
            Bitmap b;
            if (cache.TryGetValue(e.Path, out b)) return b;
            if ((Files || Pc) && (e.Dir || !Pictures.Contains(System.IO.Path.GetExtension(e.n).ToLowerInvariant()))) return null;
            if (asked.Add(e.Path)) { waiting.Add(e); if (waiting.Count > 120) { asked.Remove(waiting[0].Path); waiting.RemoveAt(0); } Pump(); }
            return null;
        }
        void Pump()
        {
            while (flying < 6 && waiting.Count > 0)
            {
                var e = waiting[waiting.Count - 1]; waiting.RemoveAt(waiting.Count - 1); flying++;
                var q = new Dictionary<string, object> { { "p", e.Path }, { "i", e.i }, { "m", e.v == null ? 0 : 1 }, { "z", Rows ? 96 : 256 } };
                hub.Ask(3, q, (s, d) =>
                {
                    flying--; asked.Remove(e.Path);
                    if (s == 0)
                        try
                        {
                            if (cache.Count > 500) { foreach (var old in cache.Values) old.Dispose(); cache.Clear(); }
                            using (var m = new MemoryStream(d)) using (var img = Image.FromStream(m)) cache[e.Path] = new Bitmap(img);
                            Invalidate();
                        }
                        catch (ArgumentException) { }
                    Pump();
                });
            }
        }

        // MARK: Desenho

        static string Size_(long n) { return n >= 1000000000 ? (n / 1e9).ToString("0.#") + " GB" : n >= 1000000 ? (n / 1e6).ToString("0.#") + " MB" : n >= 1000 ? (n / 1000) + " KB" : n + " B"; }
        void Fill(Graphics g, Bitmap b, RectangleF r)
        {
            float s = Math.Min(b.Width / r.Width, b.Height / r.Height);
            float w = r.Width * s, h = r.Height * s;
            g.DrawImage(b, r, new RectangleF((b.Width - w) / 2, (b.Height - h) / 2, w, h), GraphicsUnit.Pixel);
        }
        void Pill(Graphics g, RectangleF r, string t, bool full, bool edge)
        {
            using (var p = Look.Round(r, r.Height / 2)) { if (full) Look.Fill(g, p, Look.Gold); else if (edge) Look.Stroke(g, p, Look.A(0.45), 1); }
            Look.Write(g, t, 12, full ? Look.Dark : Look.Text, true, r);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Look.Smooth(g); g.ScaleTransform(k, k);
            Look.Write(g, hub.Phone != null ? hub.Phone.Name : "", 15, Look.Text, true, new RectangleF(34, 3, W - 68, 24));
            Look.Dots(g, new PointF(Minus.X + Minus.Width / 2, Minus.Y + Minus.Height / 2));
            if (find.Visible)
            {
                using (var p = Look.Round(new RectangleF(0, 36, W, 28), 14)) Look.Fill(g, p, Look.Lit);
                Look.Device(g, "search", new PointF(18, 50), 14, Look.Gold);
            }
            if (Files && Folder.Length > 0)
            {
                Pill(g, Back, "‹ Voltar", false, true);
                var parts = Folder.Split('/');
                Look.Write(g, parts[parts.Length - 1], 13, Look.Gold, true, new RectangleF(84, Back.Y + 2, W - 168, 20));
            }
            if (Pc)
            {
                // O botão mostra o modo atual: quadradinhos, linhas ou um quadro grande.
                using (var gold = new SolidBrush(Look.Gold))
                    if (Mode == 1) for (int y = 0; y < 3; y++) g.FillRectangle(gold, 11, 8 + y * 5, 14, 2);
                    else if (Mode == 2) g.FillRectangle(gold, 11, 7, 14, 14);
                    else for (int y = 0; y < 2; y++) for (int x = 0; x < 2; x++) g.FillRectangle(gold, 11 + x * 8, 7 + y * 8, 6, 6);
            }
            var area = Area; var state = g.Save(); g.SetClip(area, System.Drawing.Drawing2D.CombineMode.Intersect);
            int first = Rows ? (int)(scroll / 40) : (int)(scroll / (CellH + 2)) * Columns;
            for (int i = Math.Max(0, first); i < Items.Count; i++)
            {
                var r = Cell(i); if (r.Top > area.Bottom) break;
                var it = Items[i]; bool on = selected.Contains(i); var picture = Thumb(it);
                if (Pc && !Rows)
                {
                    if (on) using (var p = Look.Round(r, 10)) Look.Fill(g, p, Look.A(0.25));
                    float side = Large ? Math.Min(148, r.Width - 12) : 76; var tile = new RectangleF(r.X + (r.Width - side) / 2, r.Y + 6, side, side);
                    using (var p = Look.Round(tile, 10))
                    {
                        Look.Fill(g, p, Look.Lit);
                        if (picture != null) { var st = g.Save(); g.SetClip(p, System.Drawing.Drawing2D.CombineMode.Intersect); Fill(g, picture, tile); g.Restore(st); }
                        else Look.Device(g, it.Dir ? "folder" : "file", new PointF(tile.X + side / 2, tile.Y + side / 2 - (it.Dir ? 0 : 6)), side * 0.45f, Look.Gold);
                    }
                    var dot = System.IO.Path.GetExtension(it.n);
                    if (picture == null && !it.Dir && dot.Length > 1 && dot.Length < 7) Look.Write(g, dot.Substring(1).ToUpperInvariant(), 10, Look.Soft, true, new RectangleF(tile.X, tile.Bottom - 20, tile.Width, 14));
                    Look.Write(g, it.n, 11, Look.Text, false, new RectangleF(r.X + 3, tile.Bottom + 3, r.Width - 6, 16));
                    if (!it.Dir) Look.Write(g, Size_(it.s), 10, Look.Soft, false, new RectangleF(r.X + 3, tile.Bottom + 19, r.Width - 6, 14));
                }
                else if (Rows)
                {
                    if (on) using (var p = Look.Round(r, 8)) Look.Fill(g, p, Look.A(0.22));
                    var ic = new RectangleF(8, r.Y + 6, 28, 28);
                    if (picture != null) Fill(g, picture, ic);
                    else Look.Device(g, it.Dir ? "folder" : "file", new PointF(ic.X + 14, ic.Y + 14), 22, it.Dir ? Look.Gold : Look.Soft);
                    bool wide = r.Width > 330 && !it.Dir;
                    Look.Write(g, it.n, 13, Look.Text, false, new RectangleF(44, r.Y, r.Width - (it.Dir ? 50 : wide ? 205 : 126), r.Height), StringAlignment.Near);
                    if (!it.Dir) Look.Write(g, Size_(it.s), 11, Look.Soft, false, new RectangleF(r.Width - 82, r.Y, 76, r.Height), StringAlignment.Far);
                    if (wide && it.t > 0) Look.Write(g, new DateTime(1970, 1, 1).AddSeconds(it.t).ToLocalTime().ToString("d"), 11, Look.Soft, false, new RectangleF(r.Width - 162, r.Y, 76, r.Height), StringAlignment.Far);
                }
                else
                {
                    if (picture != null) Fill(g, picture, r); else using (var b = new SolidBrush(Color.FromArgb(15, 255, 255, 255))) g.FillRectangle(b, r);
                    if (it.v != null)
                    {
                        var s = (int)(it.v.Value / 1000); var tag = new RectangleF(r.Right - 45, r.Bottom - 20, 40, 16);
                        using (var p = Look.Round(tag, 8)) Look.Fill(g, p, Color.FromArgb(150, 0, 0, 0));
                        Look.Write(g, s / 60 + ":" + (s % 60).ToString("00"), 10, Look.Text, true, tag);
                    }
                    if (on) using (var pen = new Pen(Look.Gold, 3)) g.DrawRectangle(pen, r.X + 1.5f, r.Y + 1.5f, r.Width - 3, r.Height - 3);
                }
            }
            g.Restore(state);
            if (Items.Count == 0) Look.Write(g, note, 13, Look.Soft, false, new RectangleF(8, H / 2 - 45, W - 16, 90));
            if (Content > area.Height && area.Height > 0)
            {
                float len = Math.Max(30, area.Height * area.Height / Content), y = area.Y + (area.Height - len) * scroll / (Content - area.Height);
                using (var p = Look.Round(new RectangleF(W - 4, y, 4, len), 2)) Look.Fill(g, p, Look.A(0.5));
            }
            float line = H - 66;
            if (hub.State == State.Busy)
            {
                var p = hub.Progress; float f = p.Total > 0 ? Math.Min(1f, (float)p.Done / p.Total) : 0;
                var what = p.Count > 1 ? p.Index + " de " + p.Count : System.IO.Path.GetFileName(p.Name);
                Look.Write(g, (p.Sending ? "Enviando " : "Copiando ") + what + "  " + (int)(f * 100) + "%", 11, Look.Text, false, new RectangleF(0, line, W - 94, 16), StringAlignment.Near);
                using (var b = new SolidBrush(Look.A(0.2))) g.FillRectangle(b, 0, line + 18, W - 94, 2);
                using (var b = new SolidBrush(Look.Gold)) g.FillRectangle(b, 0, line + 18, (W - 94) * f, 2);
                Pill(g, Stop, "Cancelar", false, true);
            }
            else if (hub.State == State.Done) Look.Write(g, hub.DoneB.Length == 0 ? hub.DoneA : hub.DoneA + " · " + hub.DoneB, 12, Look.Gold, true, new RectangleF(0, line, W, 20));
            else if (note != Gone) Look.Write(g, "Arraste para o computador ou solte aqui", 11, Look.Soft, false, new RectangleF(0, line, W, 18));
            var tabs = Tabs;
            using (var p = Look.Round(tabs, 17.5f)) Look.Stroke(g, p, Look.A(0.45), 1);
            float half = (tabs.Width - 8) / 2;
            Pill(g, new RectangleF(tabs.X + 4, tabs.Y + 4, half, 27), "Galeria", !Files, false);
            Pill(g, new RectangleF(tabs.X + 4 + half, tabs.Y + 4, half, 27), "Arquivos", Files, false);
        }

        // MARK: Mouse

        Point down; int pressed = -1; bool keepSelection;
        PointF Logical(Point p) { return new PointF(p.X / k, p.Y / k); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Focus(); }   // para a roda do mouse rolar
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            scroll = Math.Max(0, Math.Min(scroll - e.Delta / 120f * 80, Content - Area.Height));
            if (scroll < 0) scroll = 0;
            if (more >= 0 && Content - scroll - Area.Height < 600) Load(more);
            Invalidate();
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e); Focus();
            var p = Logical(e.Location); down = e.Location; keepSelection = false;
            pressed = At(p);
            if (pressed >= 0)
            {
                if ((ModifierKeys & Keys.Control) != 0) { if (!selected.Remove(pressed)) selected.Add(pressed); anchor = pressed; }
                else if ((ModifierKeys & Keys.Shift) != 0 && anchor >= 0) { selected.Clear(); for (int i = Math.Min(anchor, pressed); i <= Math.Max(anchor, pressed); i++) selected.Add(i); }
                else if (selected.Contains(pressed)) keepSelection = true;
                else { selected.Clear(); selected.Add(pressed); anchor = pressed; }
                if (e.Button == MouseButtons.Right) Menu_(e.Location);
                Invalidate(); return;
            }
            if (e.Button == MouseButtons.Right && Area.Contains(p)) { selected.Clear(); Invalidate(); Menu_(e.Location); return; }
            if (e.Button != MouseButtons.Left) return;
            // No computador, a janela anda pela tela puxando a parte de cima.
            if (Pc && Views.Contains(p)) { var v = new ContextMenuStrip(); AddViews(v.Items); v.Show(this, e.Location); return; }
            if (Pc && p.Y < 34 && !Minus.Contains(p)) { movingFrom = MousePosition; windowAt = Parent.Location; return; }
            var tabs = Tabs;
            if (Minus.Contains(p)) ((PhoneForm)Parent).ShowMenu(Parent.PointToClient(PointToScreen(e.Location)));
            else if (Files && Folder.Length > 0 && Back.Contains(p)) { var cut = Folder.LastIndexOf('/'); Open(cut < 0 ? "" : Folder.Substring(0, cut)); }
            else if (hub.State == State.Busy && Stop.Contains(p)) hub.Cancel();
            else if (tabs.Contains(p))
            {
                bool files = p.X > tabs.X + tabs.Width / 2;
                if (files && Files) { Folder = ""; Unfind(); }
                Show(files);
            }
            else { selected.Clear(); Invalidate(); }
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (movingFrom != null) { movingFrom = null; ((PhoneForm)Parent).Remember(); }
            if (keepSelection && pressed >= 0 && e.Button == MouseButtons.Left) { selected.Clear(); selected.Add(pressed); Invalidate(); }
            pressed = -1;
        }
        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            int i = At(Logical(e.Location));
            if (i < 0 || e.Button != MouseButtons.Left) return;
            var it = Items[i];
            if (it.Dir) Open(it.Path); else hub.Fetch(new[] { it.Path });
        }
        Point? movingFrom; Point windowAt;
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (movingFrom != null && e.Button == MouseButtons.Left) { var now = MousePosition; Parent.Location = new Point(windowAt.X + now.X - movingFrom.Value.X, windowAt.Y + now.Y - movingFrom.Value.Y); return; }
            if (e.Button != MouseButtons.Left || pressed < 0) return;
            var d = SystemInformation.DragSize;
            if (Math.Abs(e.X - down.X) < d.Width && Math.Abs(e.Y - down.Y) < d.Height) return;
            var files = Chosen();
            pressed = -1; keepSelection = false;
            if (files.Count > 0) VirtualDrag.Start(hub, files);
        }
        List<Entry> Chosen() { return selected.Where(i => i < Items.Count).OrderBy(i => i).Select(i => Items[i]).ToList(); }
        /// Menu do botão direito. Sem nada escolhido, só o que vale para a pasta aberta.
        public ContextMenuStrip Options()
        {
            var chosen = Chosen();
            var m = new ContextMenuStrip();
            if (chosen.Count > 0)
            {
                m.Items.Add("Baixar para Downloads", null, (s, e) => hub.Fetch(chosen.Select(c => c.Path)));
                m.Items.Add("Salvar em…", null, (s, e) =>
                {
                    using (var d = new FolderBrowserDialog())
                    {
                        if (d.ShowDialog() != DialogResult.OK) return;
                        foreach (var c in chosen) hub.Pull(c.Path, c.Dir, Free(Path.Combine(d.SelectedPath, Cometa.Files.CleanName(c.n))), ok => { });
                    }
                });
                if (chosen.Count == 1 && !chosen[0].Dir) m.Items.Add("Abrir e editar", null, (s, e) => Editing.Open(hub, chosen[0], Complain));
                if (chosen.Count == 1) m.Items.Add("Renomear…", null, (s, e) => RenameChosen());
                m.Items.Add("Copiar", null, (s, e) => Copy());
            }
            var paste = m.Items.Add("Colar aqui", null, (s, e) => Paste());
            paste.Enabled = CanPaste;
            if (chosen.Count > 0)
            {
                m.Items.Add(new ToolStripSeparator());
                m.Items.Add("Apagar…", null, (s, e) => DeleteChosen());
            }
            return m;
        }
        void Menu_(Point at) { Options().Show(this, at); }

        /// Perguntas ao usuário; o teste troca por respostas prontas.
        public static Func<string, bool> Confirm = t => MessageBox.Show(t, "Cometa", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        public static Func<string, string> AskName = old =>
        {
            using (var f = new Form { Text = "Renomear", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, TopMost = true, StartPosition = FormStartPosition.CenterScreen, AutoScaleMode = AutoScaleMode.Dpi, AutoScaleDimensions = new SizeF(96, 96), ClientSize = new Size(360, 96), Font = new Font("Segoe UI", 9.5f) })
            {
                var box = new TextBox { Bounds = new Rectangle(12, 14, 336, 24), Text = old };
                var ok = new Button { Text = "Renomear", Bounds = new Rectangle(162, 52, 90, 30), DialogResult = DialogResult.OK };
                var no = new Button { Text = "Cancelar", Bounds = new Rectangle(258, 52, 90, 30), DialogResult = DialogResult.Cancel };
                f.Controls.AddRange(new Control[] { box, ok, no }); f.AcceptButton = ok; f.CancelButton = no;
                // Já vem escolhido só o nome, sem a extensão.
                f.Shown += (s, e) => { box.Focus(); var dot = old.LastIndexOf('.'); box.Select(0, dot > 0 ? dot : old.Length); };
                return f.ShowDialog() == DialogResult.OK ? box.Text.Trim() : null;
            }
        };
        static void Complain(string why) { if (why != null) MessageBox.Show(why, "Cometa"); }
        void After(string why) { Complain(why); Show(Files); }

        public void DeleteChosen()
        {
            var chosen = Chosen(); if (chosen.Count == 0) return;
            var what = chosen.Count == 1 ? "\"" + chosen[0].n + "\"" : chosen.Count + " itens";
            var where = hub.Computer ? "Vai para a Lixeira do outro computador." : "Vai para a pasta \"Lixeira do Cometa\" " + hub.OnDevice + ".";
            if (!Confirm("Apagar " + what + " de " + hub.Phone.Name + "?\n\n" + where)) return;
            hub.Delete(chosen.Select(c => c.Path).ToList(), After);
        }
        public void RenameChosen()
        {
            var chosen = Chosen(); if (chosen.Count != 1) return;
            var name = AskName(chosen[0].n);
            if (string.IsNullOrEmpty(name) || name == chosen[0].n) return;
            hub.Rename(chosen[0].Path, name, After);
        }

        // Copiar numa janelinha e colar em qualquer outra (ou em outra pasta).
        static Session copiedFrom; static List<Entry> copied;
        public void Copy()
        {
            var chosen = Chosen(); if (chosen.Count == 0) return;
            copiedFrom = hub; copied = chosen;
            try { Clipboard.Clear(); } catch (System.Runtime.InteropServices.ExternalException) { }
        }
        bool CanPaste { get { return Clipboard.ContainsFileDropList() || (copied != null && copiedFrom.Link != null); } }
        public void Paste()
        {
            // O que foi copiado no Explorador de Arquivos vale mais, porque é mais novo.
            if (Clipboard.ContainsFileDropList()) hub.Send(Clipboard.GetFileDropList().Cast<string>().ToArray(), DropFolder);
            else if (copied != null) hub.CopyFrom(copiedFrom, copied, DropFolder);
        }
        public void Select(params string[] names)
        {
            selected.Clear();
            for (int i = 0; i < Items.Count; i++) if (names.Contains(Items[i].n)) selected.Add(i);
            Invalidate();
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Delete) DeleteChosen();
            else if (e.KeyCode == Keys.F2) RenameChosen();
            else if (e.KeyCode == Keys.F5) Show(Files);
            else if (e.Control && e.KeyCode == Keys.C) Copy();
            else if (e.Control && e.KeyCode == Keys.V) Paste();
            else if (e.Control && e.KeyCode == Keys.A) { for (int i = 0; i < Items.Count; i++) selected.Add(i); Invalidate(); }
        }

        static string Free(string path)
        {
            var p = path;
            for (int n = 2; File.Exists(p) || Directory.Exists(p); n++)
                p = Path.Combine(Path.GetDirectoryName(path), Path.GetFileNameWithoutExtension(path) + " " + n + Path.GetExtension(path));
            return p;
        }

        protected override void OnDragEnter(DragEventArgs e) { ((PhoneForm)Parent).Over(e); }
        protected override void OnDragOver(DragEventArgs e) { ((PhoneForm)Parent).Over(e); }
        protected override void OnDragDrop(DragEventArgs e) { ((PhoneForm)Parent).Drop(e); }
    }
}
