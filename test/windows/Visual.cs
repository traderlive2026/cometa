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
            After(200, () => Updater.Check((v, reached) => Say("atualizacao: consultou " + reached + " nova " + (v ?? "nenhuma"))));
            After(8000, () => { if (hub.Link != null) hub.Link.Close(); Say("FIM"); Application.Exit(); });
            wait.Start();
            var limit = new Timer { Interval = 100000 }; limit.Tick += (o, e) => { Say("FALHA tempo esgotado"); Application.Exit(); }; limit.Start();
            Application.Run();
        }
    }
}
