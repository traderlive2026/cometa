using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

// Sobe o Cometa do Windows de verdade, com um "celular" de teste, e fotografa as telas. Uso: Visual.exe <pasta das imagens>
namespace Cometa
{
    static class Visual
    {
        static string output;
        static Hub H; static Tray T;
        /// O primeiro aparelho conectado e a janelinha dele.
        static Session S { get { return H.Sessions.FirstOrDefault(); } }
        static Link L { get { return S == null ? null : S.Link; } }
        static PhoneForm Win { get { return T.Windows[S]; } }
        static void Off(Hub h) { foreach (var x in h.Sessions.ToList()) x.Disconnect(); }
        static Session With(Hub h, Hub peer) { return h.Sessions.FirstOrDefault(x => B.Same(x.Phone.Id, peer.Store.Me)); }
        static void Say(string s) { Console.WriteLine(s); Console.Out.Flush(); }
        static void Shot(Form f, string name)
        {
            f.Refresh(); Application.DoEvents();
            using (var b = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(b, new Rectangle(0, 0, f.Width, f.Height)); b.Save(Path.Combine(output, name + ".png"), ImageFormat.Png); }
            Say("foto " + name + " " + f.Width + "x" + f.Height);
        }
        static readonly Queue<Tuple<int, Action>> steps = new Queue<Tuple<int, Action>>();
        static void After(int ms, Action a) { steps.Enqueue(Tuple.Create(ms, a)); }
        static void Next()
        {
            if (steps.Count == 0) return;
            var s = steps.Dequeue();
            var t = new Timer { Interval = s.Item1 };
            t.Tick += (o, e) =>
            {
                t.Stop();
                try { s.Item2(); } catch (Exception x) { Say("FALHA " + x); }
                Next();
            };
            t.Start();
        }

        static void Check(string what, bool ok) { Say((ok ? "OK    " : "FALHA ") + what); }

        [DllImport("ole32.dll")] static extern void ReleaseStgMedium(ref STGMEDIUM m);

        static void Drag(Session hub)
        {
            var e = new Entry { n = "foto 2.jpg", p = "DCIM/Camera/foto 2.jpg", s = 1000 };
            var d = new VirtualDrag(hub, new List<Entry> { e });
            var f = new FORMATETC { cfFormat = VirtualDrag.Descriptor, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL };
            STGMEDIUM m; d.GetData(ref f, out m);
            Say("arrastar: itens " + Marshal.ReadInt32(m.unionmember)); ReleaseStgMedium(ref m);
            f = new FORMATETC { cfFormat = VirtualDrag.Contents, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = 0, tymed = TYMED.TYMED_ISTREAM };
            d.GetData(ref f, out m);
            var stream = (IStream)Marshal.GetObjectForIUnknown(m.unionmember);
            System.Runtime.InteropServices.ComTypes.STATSTG st; stream.Stat(out st, 1);
            Say("arrastar: copiou " + (st.cbSize > 1000 ? "OK" : "FALHA") + " " + st.cbSize + " bytes");
        }

        [STAThread]
        static void Main(string[] args)
        {
            output = Path.GetFullPath(args[0]); Directory.CreateDirectory(output);
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            var temp = Path.Combine(Path.GetTempPath(), "cometa-teste-" + Guid.NewGuid().ToString("N"));
            var hub = new Hub(new Store(Path.Combine(temp, "a")));
            var tray = new Tray(hub);
            H = hub; T = tray;
            hub.AskPair = p => { Say("codigo " + p.Code + " " + p.Peer.Name); p.Answer(true); };
            hub.PairDone = (p, ok) => Say("autorizado " + ok);
            hub.Start();
            Say("porta " + hub.Listener.Port);
            var radar = tray.Radar;
            var downloads = Folders.Downloads;

            var wait = new Timer { Interval = 300 };
            wait.Tick += (o, e) => { if (L != null) { wait.Stop(); Next(); } };

            After(700, () => { Shot(Win, "1-pequeno"); Win.Toggle(); });
            After(4000, () => { Shot(Win, "2-galeria"); Win.Browser.Show(true); });
            After(2000, () => { Shot(Win, "3-arquivos"); Win.Browser.Open("DCIM/Camera"); });
            After(3000, () =>
            {
                Shot(Win, "4-pasta"); Say("itens " + Win.Browser.Items.Count);
                S.Pull("DCIM/Camera/foto 1.jpg", false, Path.Combine(output, "puxada.jpg"), ok => Say("puxou arquivo " + ok));
                S.Pull("Documentos", true, Path.Combine(output, "Docs"), ok => Say("puxou pasta " + ok));
                S.Pull("naoexiste", false, Path.Combine(output, "x"), ok => Say("inexistente falha " + !ok));
                S.Pull("Vazia", true, Path.Combine(output, "Vazia"), ok => Say("pasta vazia " + ok));
            });
            After(3000, () => Drag(S));
            After(1000, () => S.Send(new[] { Path.Combine(output, "puxada.jpg") }, "Documentos"));
            After(2000, () => { Shot(Win, "5-enviado"); Win.Toggle(); });
            After(1000, () => Shot(Win, "6-pequeno de novo"));

            // A janela dos aparelhos por perto: outro computador (um segundo Cometa), um Android e uma TV.
            Hub other = null;
            After(200, () =>
            {
                other = new Hub(new Store(Path.Combine(temp, "b")));
                other.AskPair = p => { Say("outro pc: codigo " + p.Code + " " + p.Peer.Name); p.Answer(true); };
                other.Start(47802);
                new Mdns(Enumerable.Repeat((byte)9, 16).ToArray(), "Tablet", 47801, "tab").Start();
                radar.Open();
            });
            After(7000, () =>
            {
                Say("achou " + string.Join(", ", radar.Devices.Select(d => d.Name + "/" + d.Kind + "/" + d.Port)));
                Shot(radar, "7-por-perto");
                // O segundo Cometa usa o mesmo nome do computador.
                var pc = radar.Devices.FirstOrDefault(d => d.Port == 47802);
                if (pc != null) radar.Go(pc, new List<string> { Path.Combine(output, "puxada.jpg") }); else Say("FALHA sem o outro computador");
            });
            After(6000, () =>
            {
                Say("aviso: " + radar.Note); Shot(radar, "8-enviado-ao-pc");
                Say("recebido em downloads: " + Directory.GetFiles(downloads, "puxada*.jpg").Length);
                var t = radar.Devices.FirstOrDefault(d => d.Name == "Tablet");
                if (t != null) radar.Go(t, new List<string> { Path.Combine(output, "puxada.jpg") }); else Say("FALHA sem o tablet");
            });
            After(7000, () =>
            {
                Say("conectados: " + string.Join(", ", hub.Sessions.Select(x => x.Phone.Name)));
                Check("celular e tablet ao mesmo tempo, uma janelinha cada", hub.Sessions.Count == 2 && tray.Windows.Values.Count(f => f.Visible) == 2 && hub.Sessions.All(x => x.Link != null));
                var two = tray.Windows.Values.ToArray();
                if (two.Length == 2) Check("uma nao cobre a outra", !two[0].Bounds.IntersectsWith(two[1].Bounds));
                Shot(tray.Windows[hub.Sessions.Last()], "9-tablet-conectado");
                radar.Open(); radar.Size = new Size((int)(560 * radar.K), (int)(350 * radar.K));
            });
            After(4000, () =>
            {
                Shot(radar, "10-pequena");
                // O recorte dos cantos tem que acompanhar o tamanho: o meio do canto continua dentro da janela.
                foreach (var w in new[] { 520, 760, 900 })
                {
                    radar.Size = new Size((int)(w * radar.K), (int)(w * radar.K / 1.6f));
                    float z = radar.Width / 1000f; var p = (int)Math.Ceiling(28 * z - 26 * z * 0.707f);
                    Check("cantos inteiros na largura " + w, radar.Region.IsVisible(p, p) && radar.Region.IsVisible(radar.Width - p - 1, radar.Height - p - 1));
                }
                var items = radar.Options().Items.OfType<ToolStripMenuItem>().Select(x => x.Text).ToList();
                Say("menu da busca: " + string.Join(", ", items.ToArray()));
                Check("tres pontinhos tem fechar e desconectar", items.Contains("Fechar") && items.Any(x => x.StartsWith("Desconectar ")));
                Check("continua aberta depois de conectar", radar.Visible);
                var other_ = new Form(); other_.Show(); other_.Activate(); Application.DoEvents();
                Check("continua aberta ao clicar em outra janela", radar.Visible); other_.Close();
                radar.Options().Items.OfType<ToolStripMenuItem>().Last().PerformClick();
                Check("fechar pelos tres pontinhos", !radar.Visible);
            });

            // Dois computadores: o outro mostra a pasta Downloads dele, e a janelinha só sai quando a pessoa fecha.
            var shared = Path.Combine(temp, "downloads-do-outro");
            var mine = Path.Combine(temp, "meus-downloads");
            Nearby pc2 = null;
            After(500, () =>
            {
                Directory.CreateDirectory(Path.Combine(shared, "Fotos")); Directory.CreateDirectory(mine);
                Directory.CreateDirectory(Path.Combine(temp, "fora"));
                File.WriteAllText(Path.Combine(temp, "segredo.txt"), "segredo");
                File.WriteAllText(Path.Combine(shared, "relatorio de dezembro.txt"), "ola");
                File.WriteAllBytes(Path.Combine(shared, "grande.bin"), new byte[20000000]);
                File.WriteAllText(Path.Combine(shared, ".oculto"), "x");
                using (var b = new Bitmap(900, 600)) { using (var g = Graphics.FromImage(b)) g.Clear(Color.SteelBlue); b.Save(Path.Combine(shared, "praia.jpg"), ImageFormat.Jpeg); }
                File.WriteAllText(Path.Combine(shared, "Fotos", "dentro.txt"), "dentro");
                other.Downloads = shared; other.Personal = shared; hub.Downloads = mine; hub.Personal = mine;
                Directory.CreateDirectory(Path.Combine(shared, "AppData")); File.WriteAllText(Path.Combine(shared, "AppData", "chave.txt"), "x");
                Directory.CreateDirectory(Path.Combine(shared, "Documents"));
                // Aparelho ja visto aparece so pela batida na porta, sem aviso nenhum na rede; o desligado nao.
                Settings.Set("vistos", new string('a', 32) + "\tVisto antes\tpc\t47802\t127.0.0.1\tWindows 11\t0.6.1\t1\n" + new string('b', 32) + "\tDesligado\tmac\t9\t127.0.0.1\t\t\t0");
                var quick = new Mdns(Enumerable.Repeat((byte)7, 16).ToArray(), "Rapido", 1);
                List<Nearby> seen = new List<Nearby>(); var clock = System.Diagnostics.Stopwatch.StartNew(); long at = -1;
                quick.Changed = l => { seen = l; if (at < 0 && l.Count > 0) at = clock.ElapsedMilliseconds; };
                quick.Look(); Thread.Sleep(2000); quick.Stop();
                Check("ja visto aparece na hora (" + at + " ms)", seen.Count == 1 && seen[0].Name == "Visto antes" && at >= 0 && at < 1000);
                Settings.Set("vistos", "");
                // Caiu da rede: fica uns 3 segundos e some.
                var door = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 47990); door.Start();
                Settings.Set("vistos", new string('c', 32) + "\tVai cair\tpc\t47990\t127.0.0.1\t\t\t1");
                var watch = new Mdns(Enumerable.Repeat((byte)6, 16).ToArray(), "Olho", 1);
                List<Nearby> now = new List<Nearby>(); watch.Changed = l => now = l;
                watch.Look(); Thread.Sleep(1500);
                Check("aparece", now.Count == 1);
                door.Stop(); Settings.Set("vistos", ""); Thread.Sleep(1500);
                Check("um segundo e meio depois de cair ainda esta la", now.Count == 1);
                Thread.Sleep(4500);
                Check("depois some", now.Count == 0);
                watch.Stop();
                Off(hub); radar.Open();
            });
            After(7000, () =>
            {
                pc2 = radar.Devices.FirstOrDefault(d => d.Port == 47802);
                if (pc2 == null) { Say("FALHA nao achou o outro computador"); return; }
                Check("o outro computador avisa que deixa ver a pasta", pc2.Browses && pc2.Computer);
                radar.Details(new Point((int)(230 * radar.K), 0));
                var i = radar.Devices.IndexOf(pc2);
                var spots = new[] { new Point(230, 215), new Point(770, 215), new Point(185, 405), new Point(815, 405), new Point(500, 485) };
                var z = radar.Width / 1000f; radar.Card = null;
                radar.Details(new Point((int)(spots[i].X * z), (int)(spots[i].Y * z)));
                Check("botao direito mostra IP", radar.Card != null && radar.Card.Any(l => l.StartsWith("IP: ") && l.Length > 6));
                Say("cartao: " + (radar.Card == null ? "" : string.Join(" | ", radar.Card.ToArray())));
                Shot(radar, "11-informacoes");
                radar.Card = null;
                radar.Go(pc2, new List<string>());
            });
            After(5000, () =>
            {
                Check("ligou no computador", L != null && S.Computer && With(other, hub).Link != null);
                Check("janela do computador na tela", Win.Visible && Win.Big);
                Say("galeria: " + string.Join(", ", Win.Browser.Items.Select(x => x.n).ToArray()));
                Check("a galeria mostra as fotos", Win.Browser.Items.Count == 1 && Win.Browser.Items[0].n == "praia.jpg");
                Shot(Win, "12a-galeria-pc"); Win.Browser.Show(true);
            });
            After(3000, () =>
            {
                var names = Win.Browser.Items.Select(x => x.n).ToList();
                Say("lista: " + string.Join(", ", names.ToArray()));
                Check("mostra as pastas do outro, sem ocultos nem as do sistema", names.SequenceEqual(new[] { "Documents", "Fotos", "grande.bin", "praia.jpg", "relatorio de dezembro.txt" }));
                S.Pull("AppData/chave.txt", false, Path.Combine(output, "s5"), ok => Check("pasta do sistema nao abre", !ok));
                Shot(Win, "12-computador");
                S.Pull("relatorio de dezembro.txt", false, Path.Combine(output, "relatorio.txt"), ok => Check("puxou um arquivo do outro computador", ok));
                S.Pull("grande.bin", false, Path.Combine(output, "grande.bin"), ok => Check("puxou 20 MB", ok && new FileInfo(Path.Combine(output, "grande.bin")).Length == 20000000));
                S.Pull("Fotos", true, Path.Combine(output, "FotosDoOutro"), ok => Check("puxou uma pasta", ok && File.Exists(Path.Combine(output, "FotosDoOutro", "dentro.txt"))));
                S.Pull("../segredo.txt", false, Path.Combine(output, "s1"), ok => Check("nao sai da pasta (..)", !ok));
                S.Pull("Fotos/../../segredo.txt", false, Path.Combine(output, "s2"), ok => Check("nao sai da pasta (../..)", !ok));
                S.Pull("..\\segredo.txt", false, Path.Combine(output, "s3"), ok => Check("nao sai da pasta (barra invertida)", !ok));
                S.Pull(Path.Combine(temp, "segredo.txt"), false, Path.Combine(output, "s4"), ok => Check("nao aceita caminho completo", !ok));
                S.Ask(1, new Dictionary<string, object> { { "p", ".." }, { "o", 0 } }, (st, d) => Check("nao lista acima da pasta", st == 2));
            });
            After(5000, () =>
            {
                Shot(Win, "13-miniatura");
                S.Fetch(new[] { "praia.jpg" });
                Win.Browser.Open("Fotos");
            });
            After(3000, () =>
            {
                Shot(Win, "13b-subpasta"); Check("abriu a subpasta", Win.Browser.Items.Count == 1 && Win.Browser.Items[0].n == "dentro.txt");
                Check("baixar vai para os meus Downloads", File.Exists(Path.Combine(mine, "praia.jpg")));
                S.Send(new[] { Path.Combine(output, "puxada.jpg") }, Win.Browser.DropFolder);
            });
            After(3000, () =>
            {
                Check("soltar na subpasta grava nela", File.Exists(Path.Combine(shared, "Fotos", "puxada.jpg")));
                S.Send(new[] { Path.Combine(output, "relatorio.txt") }, null);
            });
            After(3000, () =>
            {
                Check("soltar na janela grava em Downloads do outro", File.Exists(Path.Combine(shared, "relatorio.txt")));
                Win.Browser.Open(""); Win.Browser.Show(true); Win.Browser.Search = "dentro";
            });
            After(3000, () =>
            {
                Say("busca: " + string.Join(", ", Win.Browser.Items.Select(x => x.p).ToArray()));
                Check("a busca acha dentro das pastas", Win.Browser.Items.Count == 1 && Win.Browser.Items[0].p == "Fotos/dentro.txt");
                Shot(Win, "13c-busca"); Win.Browser.Search = "chave";
            });
            After(3000, () =>
            {
                Check("a busca nao entra na pasta do sistema", Win.Browser.Items.Count == 0);
                Check("sem recorte serrilhado na janela do computador", Win.Region == null);
                Win.Bounds = new Rectangle(40, 30, 900, 560);
                Check("a janela muda de lugar e de tamanho", Win.Left == 40 && Win.Width == 900 && Win.Height == 560);
                Win.Browser.Search = "";
            });
            After(2000, () =>
            {
                Shot(Win, "13d-grande");
                Win.Browser.SetMode(1); Shot(Win, "13e-lista");
                Win.Browser.SetMode(2);
            });
            After(2500, () =>
            {
                Shot(Win, "13f-miniaturas");
                Check("troca o modo de exibir", Win.Browser.Mode == 2);
                Win.Browser.SetMode(0);
                Off(other);
            });
            After(1000, () => Check("logo que cai a janela ainda esta la", tray.Windows.Count == 1));
            After(4000, () =>
            {
                Check("o outro fechou: a janela some sozinha", tray.Windows.Count == 0 && hub.Sessions.Count == 0);
                radar.Open(); radar.Go(pc2, new List<string>());
            });
            After(5000, () => Check("ligou de novo pelo radar", L != null && Win.Visible && Win.Big));

            // Mexer nos arquivos do outro: renomear, apagar, editar, copiar e colar.
            Func<string, string> there = n => Path.Combine(shared, n);
            var questions = new List<string>();
            After(2500, () =>
            {
                File.WriteAllText(there("nota.txt"), "antes");
                Directory.CreateDirectory(there("Velha")); File.WriteAllText(there("Velha\\a.txt"), "a");
                });
            After(1500, () => Win.Browser.Show(true));
            After(2500, () =>
            {
                Win.Browser.Select("relatorio de dezembro.txt");
                Browser.AskName = old => "novo nome.txt";
                Win.Browser.RenameChosen();
            });
            After(2500, () =>
            {
                Check("renomear no outro", File.Exists(there("novo nome.txt")) && !File.Exists(there("relatorio de dezembro.txt")));
                Browser.Confirm = q => { questions.Add(q); return false; };
                Win.Browser.Select("novo nome.txt"); Win.Browser.DeleteChosen();
            });
            After(1500, () =>
            {
                Check("apagar pergunta antes, e 'nao' nao apaga", questions.Count == 1 && File.Exists(there("novo nome.txt")));
                Browser.Confirm = q => true;
                Win.Browser.Select("novo nome.txt", "Velha"); Win.Browser.DeleteChosen();
            });
            After(3000, () =>
            {
                Check("apagar arquivo e pasta no outro", !File.Exists(there("novo nome.txt")) && !Directory.Exists(there("Velha")));
                S.Delete(new List<string> { "Documents" }, why => Check("nao apaga pasta principal", why != null));
                S.Delete(new List<string> { "..", "../segredo.txt", "", ".oculto" }, why => Check("nao apaga fora da pasta nem a propria pasta", why != null));
                S.Rename("nota.txt", "..\\fora.txt", why => Check("renomear nao sai da pasta", why != null));
                S.Rename("nota.txt", "praia.jpg", why => Check("renomear nao passa por cima de outro", why != null));
            });
            After(2000, () =>
            {
                Check("o que estava protegido continua", File.Exists(Path.Combine(temp, "segredo.txt")) && Directory.Exists(shared) && File.Exists(there(".oculto")) && File.Exists(there("nota.txt")));
                Editing.Launch = path => File.WriteAllText(path, "depois de editar");
                Editing.Open(S, new Entry { n = "nota.txt", p = "nota.txt" }, why => Say("FALHA " + why));
            });
            After(6000, () =>
            {
                Check("editar aqui grava la", File.ReadAllText(there("nota.txt")) == "depois de editar" && !File.Exists(there("nota 2.txt")));
                Win.Browser.Show(true);
            });
            After(2000, () => { Win.Browser.Select("praia.jpg"); Win.Browser.Copy(); Win.Browser.Open("Fotos"); });
            After(2000, () => Win.Browser.Paste());
            After(5000, () => { Check("copiar e colar em outra pasta", File.Exists(there("Fotos\\praia.jpg"))); Shot(Win, "16-arquivos-do-outro"); });
            After(500, () => Off(hub));
            After(1500, () =>
            {
                Check("fechar tira a janelinha", tray.Windows.Count == 0 && hub.Sessions.Count == 0);
                Check("o outro percebe que fechou", With(other, hub) == null || With(other, hub).Lost);
            });
            // Os dois clicam ao mesmo tempo: tem que sobrar uma ligação funcionando.
            for (int round = 1; round <= 5; round++)
            {
                int n = round;
                After(500, () => { Off(hub); Off(other); });
                After(1500, () =>
                {
                    var me = new Nearby { Id = hub.Store.Me, Name = hub.Name, Kind = "pc", Hosts = new List<string> { "127.0.0.1" }, Port = hub.Listener.Port, Browses = true };
                    hub.Reach(pc2, new List<string>(), t => { }, ok => { });
                    other.Reach(me, new List<string>(), t => { }, ok => { });
                });
                After(3000, () =>
                {
                    Check("clique ao mesmo tempo " + n, L != null && With(other, hub).Link != null);
                    S.Ask(1, new Dictionary<string, object> { { "p", "" }, { "o", 0 } }, (st, d) => Check("lista depois do clique duplo " + n, st == 0));
                });
            }
            After(1500, () => { Off(hub); Off(other); });
            Hub third = null, fourth = null; var dirs = new[] { "um", "dois", "tres" }.Select(n => Path.Combine(temp, "pc-" + n)).ToArray();
            Func<int, Session> tri = i => With(hub, new[] { other, third, fourth }[i]);
            After(1500, () =>
            {
                for (int i = 0; i < 3; i++) { Directory.CreateDirectory(dirs[i]); File.WriteAllText(Path.Combine(dirs[i], "do-" + i + ".txt"), "n" + i); }
                Func<string, int, Hub> make = (store, port) =>
                {
                    var h = new Hub(new Store(Path.Combine(temp, store))); h.AskPair = p => p.Answer(true); h.Start(port); return h;
                };
                third = make("c", 47803); fourth = make("d", 47804);
                other.Personal = dirs[0]; third.Personal = dirs[1]; fourth.Personal = dirs[2];
                other.Downloads = dirs[0]; third.Downloads = dirs[1]; fourth.Downloads = dirs[2];
                var all = new[] { other, third, fourth };
                for (int i = 0; i < 3; i++)
                    hub.Reach(new Nearby { Id = all[i].Store.Me, Name = "PC " + (i + 1), Kind = "pc", Hosts = new List<string> { "127.0.0.1" }, Port = all[i].Listener.Port, Browses = true },
                        new List<string>(), t => { }, ok => Say("ligou " + ok));
            });
            After(9000, () => { foreach (var f in tray.Windows.Values) f.Browser.Show(true); });
            After(3000, () =>
            {
                var wins = tray.Windows.Values.Where(f => f.Visible).ToList();
                Check("tres aparelhos ao mesmo tempo, tres telas", hub.Sessions.Count == 3 && wins.Count == 3);
                Say("telas: " + string.Join(" ", wins.Select(f => f.Bounds.ToString())) + " area " + Screen.PrimaryScreen.WorkingArea);
                Check("as tres nao se cobrem", wins.All(a => wins.All(b => a == b || !a.Bounds.IntersectsWith(b.Bounds))));
                Check("cada uma mostra os seus arquivos", Enumerable.Range(0, 3).All(i => tray.Windows[tri(i)].Browser.Items.Any(x => x.n == "do-" + i + ".txt")));
                radar.Shut();
                var screen = Screen.PrimaryScreen.Bounds;
                try { using (var b = new Bitmap(screen.Width, screen.Height)) { using (var g = Graphics.FromImage(b)) g.CopyFromScreen(0, 0, 0, 0, b.Size); b.Save(Path.Combine(output, "17-tres-telas.png"), ImageFormat.Png); } }
                catch (Exception x) { Say("sem foto da tela " + x.Message); }
                // De um para o outro, passando por este computador.
                tri(1).CopyFrom(tri(0), new List<Entry> { new Entry { n = "do-0.txt", p = "do-0.txt" } }, null);
                tri(2).Delete(new List<string> { "do-2.txt" }, why => Check("apaga no terceiro", why == null));
            });
            After(5000, () =>
            {
                Check("arquivo passou do primeiro para o segundo", File.Exists(Path.Combine(dirs[1], "do-0.txt")));
                Check("so o terceiro perdeu o arquivo", !File.Exists(Path.Combine(dirs[2], "do-2.txt")) && File.Exists(Path.Combine(dirs[0], "do-0.txt")));
                tri(1).Disconnect();
            });
            After(2000, () =>
            {
                Check("fechar uma deixa as outras ligadas", hub.Sessions.Count == 2 && hub.Sessions.All(x => x.Link != null) && tray.Windows.Count == 2);
                Off(hub);
            });
            After(200, () => Updater.Check((v, reached) => Say("atualizacao: consultou " + reached + " nova " + (v ?? "nenhuma"))));
            After(8000, () => { if (L != null) L.Close(); Say("FIM"); Application.Exit(); });
            wait.Start();
            var limit = new Timer { Interval = 280000 }; limit.Tick += (o, e) => { Say("FALHA tempo esgotado"); Application.Exit(); }; limit.Start();
            Application.Run();
        }
    }
}
