using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Cometa
{
    static class Settings
    {
        const string Key = @"Software\Cometa";
        public static string Get(string name) { using (var k = Registry.CurrentUser.OpenSubKey(Key)) return k == null ? "" : (k.GetValue(name) as string ?? ""); }
        public static void Set(string name, string value) { using (var k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue(name, value); }
    }

    /// Coloca o Cometa no Windows: menu Iniciar, "Enviar para" e, se a pessoa quiser, junto com o sistema.
    static class Install
    {
        public static string Folder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cometa"); } }
        public static string Exe { get { return Path.Combine(Folder, "Cometa.exe"); } }
        const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";

        static void Shortcut(string link, string args, string description)
        {
            var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            var s = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { link });
            Action<string, object> set = (n, v) => s.GetType().InvokeMember(n, BindingFlags.SetProperty, null, s, new[] { v });
            set("TargetPath", Exe); set("Arguments", args); set("Description", description); set("WorkingDirectory", Folder);
            s.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, s, null);
        }
        public static void Shortcuts()
        {
            try
            {
                Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Cometa.lnk"), "", "Cometa");
                Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SendTo), "Celular (Cometa).lnk"), "--enviar", "Enviar para o celular");
            }
            catch (Exception) { }
        }
        public static bool AtLogin
        {
            get { using (var k = Registry.CurrentUser.OpenSubKey(Run)) return k != null && k.GetValue("Cometa") != null; }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(Run))
                    if (value) k.SetValue("Cometa", "\"" + Exe + "\""); else k.DeleteValue("Cometa", false);
            }
        }
    }

    /// Atualização pelo GitHub Releases. Só instala pacotes assinados com a chave deste app.
    static class Updater
    {
        public static bool Newer(string a, string b) { Version x, y; return Version.TryParse(a, out x) && Version.TryParse(b, out y) && x > y; }

        /// Só quando a pessoa pede. [done]: versão nova (ou nulo) e se deu para consultar.
        public static void Check(Action<string, bool> done)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string found = null; bool reached = false;
                try
                {
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    var q = (HttpWebRequest)WebRequest.Create("https://github.com/" + Build.Repo + "/releases/latest");
                    q.Method = "HEAD"; q.AllowAutoRedirect = false; q.Timeout = 15000; q.UserAgent = "Cometa";
                    using (var r = (HttpWebResponse)q.GetResponse())
                    {
                        var m = Regex.Match(r.Headers["Location"] ?? "", @"/v(\d+(\.\d+){1,2})$");
                        if (m.Success) { reached = true; if (Newer(m.Groups[1].Value, Build.Version)) found = m.Groups[1].Value; }
                    }
                }
                catch (WebException) { }
                done(found, reached);
            });
        }

        /// Baixa, confere e troca o programa. Devolve nulo se deu certo (falta só fechar este).
        public static string Apply(string version)
        {
            var url = "https://github.com/" + Build.Repo + "/releases/download/v" + version + "/Cometa-" + version + "-windows.exe";
            byte[] exe, sig;
            try
            {
                using (var w = new WebClient()) { exe = w.DownloadData(url); sig = w.DownloadData(url + ".sig"); }
            }
            catch (WebException) { return "Verifique a internet e tente de novo."; }
            if (Build.Key.Length == 0 || !Ed25519.Verify(Convert.FromBase64String(Build.Key), exe, sig)) return "A assinatura do pacote não confere. Nada foi instalado.";
            var me = Application.ExecutablePath; var fresh = me + ".novo"; var old = me + ".antigo";
            try
            {
                File.WriteAllBytes(fresh, exe);
                // Um pacote antigo, mesmo assinado, não pode substituir um mais novo.
                if (!(FileVersionInfo.GetVersionInfo(fresh).FileVersion ?? "").StartsWith(version + ".")) { File.Delete(fresh); return "O pacote baixado está com problema."; }
                if (File.Exists(old)) File.Delete(old);
                File.Move(me, old);   // o Windows deixa renomear o programa que está aberto
                try { File.Move(fresh, me); } catch { File.Move(old, me); throw; }
                return null;
            }
            catch (IOException) { return "Não consegui trocar o arquivo. Tente de novo."; }
            catch (UnauthorizedAccessException) { return "Não consegui trocar o arquivo. Tente de novo."; }
        }
    }

    /// Ícone perto do relógio e o que ele abre.
    class Tray : ApplicationContext
    {
        public readonly Hub Hub;
        public Radar Radar;
        /// Uma janelinha por aparelho conectado.
        public readonly Dictionary<Session, PhoneForm> Windows = new Dictionary<Session, PhoneForm>();
        readonly HashSet<Session> hidden = new HashSet<Session>();
        readonly NotifyIcon icon = new NotifyIcon();
        Form asking; Pairing askingFor;

        public Tray(Hub hub)
        {
            Hub = hub;
            Radar = new Radar(hub);
            hub.Changed = Sync;
            hub.AskPair = Ask;
            hub.PairDone = (p, ok) => { if (askingFor == p && asking != null) asking.Close(); };
            icon.Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            icon.Text = "Cometa"; icon.Visible = true;
            icon.ContextMenuStrip = new ContextMenuStrip();
            icon.ContextMenuStrip.Opening += (s, e) => { Menu_(); e.Cancel = false; };
            Menu_();
            icon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) Radar.Open(); };
            SystemEvents.PowerModeChanged += (s, e) => { if (e.Mode == PowerModes.Suspend) CloseLinks(); };
        }
        void CloseLinks() { foreach (var s in Hub.Sessions) if (s.Link != null) s.Link.Close(); }

        /// Cria a janelinha de quem entrou e tira a de quem saiu.
        void Sync()
        {
            foreach (var gone in Windows.Keys.Where(k => !Hub.Sessions.Contains(k)).ToList())
            {
                var f = Windows[gone]; Windows.Remove(gone); hidden.Remove(gone);
                gone.Changed = () => { }; f.Hide(); f.BeginInvoke((Action)(() => f.Dispose()));
            }
            foreach (var session in Hub.Sessions.Where(x => !Windows.ContainsKey(x)).ToList())
            {
                var s = session; var f = new PhoneForm(s); Windows[s] = f;
                var h = f.Handle;
                s.Changed = () => Refresh(s);
                s.Peek = () => { if (f.Big) f.Browser.Show(f.Browser.Files); };
                s.Front = () => { hidden.Remove(s); Refresh(s); f.Activate(); };
                if (s.Link != null) Refresh(s);
            }
        }
        void Refresh(Session s)
        {
            PhoneForm f; if (!Windows.TryGetValue(s, out f)) return;
            f.Refresh2();
            if (hidden.Contains(s)) { f.Hide(); return; }
            bool fresh = !f.Visible;
            if (fresh) { f.Place(); f.Show(); }
            if (s.Link != null) f.Connected();
            if (fresh) Arrange(f);
        }

        /// Várias ao mesmo tempo: se a nova cair em cima de outra, todas vão para lado a lado.
        void Arrange(PhoneForm added)
        {
            var shown = Hub.Sessions.Where(x => Windows.ContainsKey(x) && Windows[x].Visible).Select(x => Windows[x]).ToList();
            if (!shown.Any(o => o != added && o.Bounds.IntersectsWith(added.Bounds))) return;
            var area = Screen.PrimaryScreen.WorkingArea;
            // Primeiro tenta um lugar livre, sem mexer nas outras.
            for (int y = area.Bottom - added.Height - 8; y >= area.Top; y -= 40)
                for (int x = area.Right - added.Width - 8; x >= area.Left; x -= 40)
                {
                    var r = new Rectangle(x, y, added.Width, added.Height);
                    if (shown.All(o => o == added || !o.Bounds.IntersectsWith(r))) { added.Location = r.Location; return; }
                }
            Tile(shown, area);
        }
        public void Tile(List<PhoneForm> shown, Rectangle area)
        {
            if (shown.Count == 0) return;
            // Cada uma precisa de largura para mostrar os arquivos; em tela estreita, vão para duas fileiras.
            int per = Math.Max(1, Math.Min(shown.Count, area.Width / (int)(420 * Radar.K))), rows = (shown.Count + per - 1) / per;
            int cellW = area.Width / per, cellH = area.Height / rows;
            for (int i = 0; i < shown.Count; i++)
            {
                var f = shown[i];
                f.FitInside(cellW - 8, cellH - 8);
                f.Location = new Point(area.Right - (i % per + 1) * cellW + (cellW - f.Width) / 2, area.Bottom - (i / per + 1) * cellH + (cellH - f.Height));
            }
        }

        void Ask(Pairing p)
        {
            if (asking != null) { p.Answer(false); return; }
            var f = new Form
            {
                Text = "Cometa", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, TopMost = true,
                StartPosition = FormStartPosition.CenterScreen, BackColor = Look.Dark, ForeColor = Look.Text, AutoScaleMode = AutoScaleMode.Dpi,
                AutoScaleDimensions = new SizeF(96, 96), ClientSize = new Size(360, 250), Font = new Font("Segoe UI", 9.5f), Icon = icon.Icon
            };
            Func<string, int, int, float, Color, Label> label = (t, y, h, size, color) =>
            {
                var l = new Label { Text = t, Bounds = new Rectangle(16, y, 328, h), TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI", size), ForeColor = color };
                f.Controls.Add(l); return l;
            };
            label("Autorizar " + p.Peer.Name + "?", 14, 28, 12, Look.Text);
            label("Confira se o outro aparelho mostra este mesmo número:", 46, 36, 9.5f, Look.Soft);
            label(p.Code.Substring(0, 3) + " " + p.Code.Substring(3), 84, 52, 26, Look.Gold);
            label("Depois disso os dois conectam sem perguntar. Outro computador autorizado vê, muda e apaga os seus arquivos pessoais.", 138, 46, 9f, Look.Soft);
            Func<string, int, bool, Button> button = (t, x, full) =>
            {
                var b = new Button { Text = t, Bounds = new Rectangle(x, 190, 158, 38), FlatStyle = FlatStyle.Flat, BackColor = full ? Look.Gold : Look.Dark, ForeColor = full ? Look.Dark : Look.Text, TabStop = false };
                b.FlatAppearance.BorderColor = Look.Gold; f.Controls.Add(b); return b;
            };
            button("É igual, autorizar", 16, true).Click += (s, e) => { p.Answer(true); f.Close(); };
            button("Não autorizar", 186, false).Click += (s, e) => { p.Answer(false); f.Close(); };
            f.FormClosed += (s, e) => { if (asking == f) { asking = null; askingFor = null; } };
            asking = f; askingFor = p;
            f.Show(); f.Activate();
        }

        void Menu_()
        {
            var m = icon.ContextMenuStrip.Items; m.Clear();
            Func<string, Action, ToolStripMenuItem> add = (t, a) =>
            {
                var i = new ToolStripMenuItem(t); if (a != null) i.Click += (s, e) => a(); else i.Enabled = false; m.Add(i); return i;
            };
            foreach (var session in Hub.Sessions.ToList())
            {
                var h = session; bool off = hidden.Contains(h);
                var one = add((h.Lost ? "Desconectado: " : "Conectado: ") + h.Phone.Name, () => { });
                one.DropDownItems.Add(off ? "Mostrar na tela" : "Esconder da tela", null, (s, e) => { if (off) hidden.Remove(h); else hidden.Add(h); Refresh(h); });
                one.DropDownItems.Add("Enviar arquivos…", null, (s, e) => Pick(h));
                one.DropDownItems.Add("Fechar a janelinha", null, (s, e) => h.Disconnect());
            }
            if (Hub.Sessions.Count == 0) add("Nenhum aparelho conectado", null);
            if (Hub.Sessions.Count > 1) add("Organizar as janelinhas", () => Tile(Windows.Values.Where(f => f.Visible).ToList(), Screen.PrimaryScreen.WorkingArea));
            add("Dispositivos por perto", () => Radar.Open());
            add("Mostrar recebidos", () => Hub.ShowReceived());
            m.Add(new ToolStripSeparator());
            var peers = Hub.Store.Peers;
            if (peers.Count > 0)
            {
                var sub = add("Aparelhos autorizados", () => { });
                foreach (var peer in peers)
                {
                    var p = peer;
                    sub.DropDownItems.Add("Esquecer " + p.Name, null, (s, e) =>
                    {
                        Hub.Store.Forget(p.Id);
                        var linked = Hub.Find(p.Id);
                        if (linked != null) linked.Disconnect();
                    });
                }
            }
            add("Abrir quando ligar o computador", () => Install.AtLogin = !Install.AtLogin).Checked = Install.AtLogin;
            add("Procurar atualização", CheckNow);
            m.Add(new ToolStripSeparator());
            add("Cometa " + Build.Version, null);
            add("Sair", Quit);
        }

        void Pick(Session to)
        {
            using (var o = new OpenFileDialog { Multiselect = true, Title = "Enviar para " + to.Phone.Name })
                if (o.ShowDialog() == DialogResult.OK) to.Send(o.FileNames);
        }

        /// Arquivos que chegaram pelo botão direito ("Enviar para").
        public void FromShell(string[] paths)
        {
            if (paths.Length == 0) { Radar.Open(); return; }
            var on = Hub.Sessions.Where(x => x.Link != null).ToList();
            if (on.Count == 1) on[0].Send(paths);
            else if (on.Count > 1)
            {
                // Com vários conectados, a pessoa escolhe para qual vai.
                var m = new ContextMenuStrip();
                foreach (var session in on) { var h = session; m.Items.Add("Enviar para " + h.Phone.Name, null, (s, e) => h.Send(paths)); }
                m.Show(Cursor.Position); m.Focus();
            }
            else Say("Nenhum aparelho conectado", "Abra o Cometa no outro aparelho, na mesma rede Wi-Fi, e tente de novo.");
        }

        void Say(string title, string text)
        {
            MessageBox.Show(text, title, MessageBoxButtons.OK, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1, (MessageBoxOptions)0x40000);
        }

        bool updating;
        /// Só quando a pessoa pede: nada consulta a internet sozinho.
        void CheckNow()
        {
            if (updating) return;
            updating = true;
            Updater.Check((version, reached) =>
            {
                if (version != null && !Hub.Sessions.Any(x => x.State == State.Busy))
                {
                    var why = Updater.Apply(version);
                    Hub.Post(() =>
                    {
                        updating = false;
                        if (why != null) { Say("Não deu para atualizar", why); return; }
                        Process.Start(Application.ExecutablePath, "--depois " + Process.GetCurrentProcess().Id);
                        Quit();
                    });
                }
                else Hub.Post(() =>
                {
                    updating = false;
                    if (version != null) Say("Há um envio em andamento", "Atualize quando ele terminar.");
                    else if (!reached) Say("Não consegui verificar", "Veja a internet e tente de novo.");
                    else Say("Nenhuma atualização encontrada", "Você está na versão " + Build.Version + ".");
                });
            });
        }

        void Quit()
        {
            CloseLinks();
            foreach (var t in new[] { Session.Passing, Path.Combine(Path.GetTempPath(), "Cometa-editar") }) try { Directory.Delete(t, true); } catch (Exception) { }
            if (Hub.Mdns != null) Hub.Mdns.Quit();
            icon.Visible = false;
            ExitThread();
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length == 2 && args[0] == "--depois")
            {
                int pid; if (int.TryParse(args[1], out pid)) try { Process.GetProcessById(pid).WaitForExit(10000); } catch (ArgumentException) { }
                args = new string[0];
            }
            var files = args.Where(a => a != "--enviar" && (File.Exists(a) || Directory.Exists(a))).ToArray();
            var me = Application.ExecutablePath;
            bool installed = string.Equals(me, Install.Exe, StringComparison.OrdinalIgnoreCase), first = false;
            bool alone; var mutex = new Mutex(true, "Cometa.unico", out alone);
            var pipe = "Cometa." + Process.GetCurrentProcess().SessionId + "." + Environment.UserName;
            if (!alone)
            {
                // Já está aberto: entrega o pedido para ele.
                try
                {
                    using (var c = new NamedPipeClientStream(".", pipe, PipeDirection.Out))
                    {
                        c.Connect(5000);
                        var d = Encoding.UTF8.GetBytes(string.Join("\n", files)); c.Write(d, 0, d.Length);
                    }
                }
                catch (Exception) { }
                return;
            }
            if (!installed)
                try
                {
                    Directory.CreateDirectory(Install.Folder);
                    File.Copy(me, Install.Exe, true);
                    Install.Shortcuts();
                    mutex.Dispose();
                    Process.Start(Install.Exe, "--instalado");
                    return;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            first = args.Contains("--instalado") && Settings.Get("jaAbriu") == "";
            Install.Shortcuts();
            try { File.Delete(me + ".antigo"); } catch (Exception) { }

            var hub = new Hub(new Store(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Cometa")));
            var tray = new Tray(hub);
            hub.Start();
            new Thread(() =>
            {
                while (true)
                    try
                    {
                        using (var s = new NamedPipeServerStream(pipe, PipeDirection.In))
                        {
                            s.WaitForConnection();
                            var text = new StreamReader(s, Encoding.UTF8).ReadToEnd();
                            var paths = text.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
                            hub.Post(() => tray.FromShell(paths));
                        }
                    }
                    catch (IOException) { Thread.Sleep(500); }
            }) { IsBackground = true }.Start();
            if (files.Length > 0) hub.Post(() => tray.FromShell(files));
            if (first)
            {
                Settings.Set("jaAbriu", "1");
                hub.Post(() => MessageBox.Show("O Cometa fica perto do relógio (se não aparecer, clique na setinha ^).\n\nAbra o Cometa no celular, na mesma rede Wi-Fi, e toque neste computador.\n\nSe o Windows perguntar sobre o firewall, clique em Permitir acesso.", "Cometa instalado"));
            }
            Application.Run(tray);
            GC.KeepAlive(mutex);
        }
    }
}
