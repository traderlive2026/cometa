using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows.Forms;

// Sobe o Cometa do Windows de verdade, com um "celular" de teste, e fotografa as telas. Uso: Visual.exe <pasta das imagens>
namespace Cometa
{
    static class Visual
    {
        static string output;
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

        static void Drag(Hub hub)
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
            hub.AskPair = p => { Say("codigo " + p.Code + " " + p.Peer.Name); p.Answer(true); };
            hub.PairDone = (p, ok) => Say("autorizado " + ok);
            hub.Start();
            Say("porta " + hub.Listener.Port);
            var phone = tray.Phone; var radar = tray.Radar;
            var downloads = Folders.Downloads;

            var wait = new Timer { Interval = 300 };
            wait.Tick += (o, e) => { if (hub.Link != null) { wait.Stop(); Next(); } };

            After(700, () => { Shot(phone, "1-pequeno"); phone.Toggle(); });
            After(4000, () => { Shot(phone, "2-galeria"); phone.Browser.Show(true); });
            After(2000, () => { Shot(phone, "3-arquivos"); phone.Browser.Open("DCIM/Camera"); });
            After(3000, () =>
            {
                Shot(phone, "4-pasta"); Say("itens " + phone.Browser.Items.Count);
                hub.Pull("DCIM/Camera/foto 1.jpg", false, Path.Combine(output, "puxada.jpg"), ok => Say("puxou arquivo " + ok));
                hub.Pull("Documentos", true, Path.Combine(output, "Docs"), ok => Say("puxou pasta " + ok));
                hub.Pull("naoexiste", false, Path.Combine(output, "x"), ok => Say("inexistente falha " + !ok));
                hub.Pull("Vazia", true, Path.Combine(output, "Vazia"), ok => Say("pasta vazia " + ok));
            });
            After(3000, () => Drag(hub));
            After(1000, () => hub.Send(new[] { Path.Combine(output, "puxada.jpg") }, "Documentos"));
            After(2000, () => { Shot(phone, "5-enviado"); phone.Toggle(); });
            After(1000, () => Shot(phone, "6-pequeno de novo"));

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
                Say("celular conectado: " + (hub.Phone == null ? "nenhum" : hub.Phone.Name) + " janela aberta: " + radar.Visible);
                Shot(phone, "9-tablet-conectado");
                radar.Open(); radar.Size = new Size((int)(560 * radar.K), (int)(350 * radar.K));
            });
            After(4000, () => { Shot(radar, "10-pequena"); radar.Shut(); });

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
                other.Downloads = shared; hub.Downloads = mine;
                hub.Disconnect(); radar.Open();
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
                Check("ligou no computador", hub.Link != null && hub.Computer && other.Link != null);
                Check("janelinha grande na tela", phone.Visible && phone.Big);
                var names = phone.Browser.Items.Select(x => x.n).ToList();
                Say("lista: " + string.Join(", ", names.ToArray()));
                Check("mostra a pasta Downloads do outro, sem ocultos", names.SequenceEqual(new[] { "Fotos", "grande.bin", "praia.jpg", "relatorio de dezembro.txt" }));
                Shot(phone, "12-computador");
                hub.Pull("relatorio de dezembro.txt", false, Path.Combine(output, "relatorio.txt"), ok => Check("puxou um arquivo do outro computador", ok));
                hub.Pull("grande.bin", false, Path.Combine(output, "grande.bin"), ok => Check("puxou 20 MB", ok && new FileInfo(Path.Combine(output, "grande.bin")).Length == 20000000));
                hub.Pull("Fotos", true, Path.Combine(output, "FotosDoOutro"), ok => Check("puxou uma pasta", ok && File.Exists(Path.Combine(output, "FotosDoOutro", "dentro.txt"))));
                hub.Pull("../segredo.txt", false, Path.Combine(output, "s1"), ok => Check("nao sai da pasta (..)", !ok));
                hub.Pull("Fotos/../../segredo.txt", false, Path.Combine(output, "s2"), ok => Check("nao sai da pasta (../..)", !ok));
                hub.Pull("..\\segredo.txt", false, Path.Combine(output, "s3"), ok => Check("nao sai da pasta (barra invertida)", !ok));
                hub.Pull(Path.Combine(temp, "segredo.txt"), false, Path.Combine(output, "s4"), ok => Check("nao aceita caminho completo", !ok));
                hub.Ask(1, new Dictionary<string, object> { { "p", ".." }, { "o", 0 } }, (st, d) => Check("nao lista acima da pasta", st == 2));
            });
            After(5000, () =>
            {
                Shot(phone, "13-miniatura");
                hub.Fetch(new[] { "praia.jpg" });
                phone.Browser.Open("Fotos");
            });
            After(3000, () =>
            {
                Check("abriu a subpasta", phone.Browser.Items.Count == 1 && phone.Browser.Items[0].n == "dentro.txt");
                Check("baixar vai para os meus Downloads", File.Exists(Path.Combine(mine, "praia.jpg")));
                hub.Send(new[] { Path.Combine(output, "puxada.jpg") }, phone.Browser.DropFolder);
            });
            After(3000, () =>
            {
                Check("soltar na subpasta grava nela", File.Exists(Path.Combine(shared, "Fotos", "puxada.jpg")));
                hub.Send(new[] { Path.Combine(output, "relatorio.txt") }, null);
            });
            After(3000, () =>
            {
                Check("soltar na janela grava em Downloads do outro", File.Exists(Path.Combine(shared, "relatorio.txt")));
                Check("o outro lado nao ve meu disco inteiro", other.Computer);
                other.Disconnect();
            });
            After(3000, () =>
            {
                Check("caiu a conexao e a janelinha fica", phone.Visible && hub.Lost && hub.Link == null);
                Check("oferece reconectar", hub.CanReconnect);
                Shot(phone, "14-desconectado");
                phone.ShowMenu(new Point(10, 10));
                Say("menu: " + string.Join(", ", phone.Menu_.Items.OfType<ToolStripMenuItem>().Select(x => x.Text).ToArray()));
                phone.Menu_.Close();
                Say("info: " + string.Join(" | ", hub.ConnectedInfo().ToArray()));
                hub.Reconnect(t => Say(t));
            });
            After(5000, () =>
            {
                Check("reconectou", hub.Link != null && !hub.Lost && phone.Big && phone.Browser.Items.Count > 0);
                phone.Toggle();
            });
            After(1500, () => { Shot(phone, "15-computador-pequeno"); hub.Disconnect(); });
            After(1500, () =>
            {
                Check("fechar tira a janelinha", !phone.Visible && hub.Link == null && !hub.Lost);
                Check("o outro continua com a janela dele, desconectado", other.Lost);
            });
            // Os dois clicam ao mesmo tempo: tem que sobrar uma ligação funcionando.
            for (int round = 1; round <= 5; round++)
            {
                int n = round;
                After(500, () => { hub.Disconnect(); other.Disconnect(); });
                After(1500, () =>
                {
                    var me = new Nearby { Id = hub.Store.Me, Name = hub.Name, Kind = "pc", Hosts = new List<string> { "127.0.0.1" }, Port = hub.Listener.Port, Browses = true };
                    hub.Reach(pc2, new List<string>(), t => { }, ok => { });
                    other.Reach(me, new List<string>(), t => { }, ok => { });
                });
                After(3000, () =>
                {
                    Check("clique ao mesmo tempo " + n, hub.Link != null && other.Link != null);
                    hub.Ask(1, new Dictionary<string, object> { { "p", "" }, { "o", 0 } }, (st, d) => Check("lista depois do clique duplo " + n, st == 0));
                });
            }
            After(1500, () => { hub.Disconnect(); other.Disconnect(); });
            After(200, () => Updater.Check((v, reached) => Say("atualizacao: consultou " + reached + " nova " + (v ?? "nenhuma"))));
            After(8000, () => { if (hub.Link != null) hub.Link.Close(); Say("FIM"); Application.Exit(); });
            wait.Start();
            var limit = new Timer { Interval = 220000 }; limit.Tick += (o, e) => { Say("FALHA tempo esgotado"); Application.Exit(); }; limit.Start();
            Application.Run();
        }
    }
}
