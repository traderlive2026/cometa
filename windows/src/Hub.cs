using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Cometa
{
    /// Aparelhos autorizados. As chaves ficam cifradas pelo Windows para este usuário.
    class Store
    {
        public class Saved { public string Id, Name, Key; }
        public class Box { public string Me; public List<Saved> Peers; }
        readonly string file; Box box; readonly object gate = new object();

        public Store(string folder)
        {
            Directory.CreateDirectory(folder);
            file = Path.Combine(folder, "aparelhos.json");
            try { box = new JavaScriptSerializer().Deserialize<Box>(File.ReadAllText(file)); } catch (Exception) { }
            if (box == null || box.Me == null) { box = new Box { Me = Convert.ToBase64String(B.Random(16)), Peers = new List<Saved>() }; Write(); }
        }
        void Write()
        {
            File.WriteAllText(file + ".novo", new JavaScriptSerializer().Serialize(box));
            if (File.Exists(file)) File.Delete(file);
            File.Move(file + ".novo", file);
        }
        public byte[] Me { get { lock (gate) return Convert.FromBase64String(box.Me); } }
        static Peer Open(Saved s)
        {
            try { return new Peer { Id = Convert.FromBase64String(s.Id), Name = s.Name, Key = ProtectedData.Unprotect(Convert.FromBase64String(s.Key), null, DataProtectionScope.CurrentUser) }; }
            catch (Exception) { return null; }
        }
        public List<Peer> Peers { get { lock (gate) return box.Peers.Select(Open).Where(p => p != null).ToList(); } }
        public Peer Find(byte[] id) { return Peers.FirstOrDefault(p => B.Same(p.Id, id)); }
        public void Save(Peer p)
        {
            lock (gate)
            {
                var id = Convert.ToBase64String(p.Id);
                box.Peers.RemoveAll(s => s.Id == id);
                box.Peers.Add(new Saved { Id = id, Name = p.Name, Key = Convert.ToBase64String(ProtectedData.Protect(p.Key, null, DataProtectionScope.CurrentUser)) });
                Write();
            }
        }
        public void Forget(byte[] id) { lock (gate) { var s = Convert.ToBase64String(id); box.Peers.RemoveAll(x => x.Id == s); Write(); } }
    }

    enum State { Idle, Busy, Done }

    static class Folders
    {
        [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, int flags, IntPtr token, out IntPtr path);
        public static string Downloads
        {
            get
            {
                IntPtr p;
                if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out p) == 0)
                {
                    var s = Marshal.PtrToStringUni(p); Marshal.FreeCoTaskMem(p); return s;
                }
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            }
        }
    }

    /// O que é comum a todos: autorizados, porta, busca e a lista de aparelhos conectados. Tudo na thread da interface.
    class Hub
    {
        public readonly Store Store;
        public readonly string Name = Environment.MachineName;
        readonly Control ui = new Control();
        public Listener Listener;
        public Mdns Mdns;
        /// Um por aparelho conectado; cada um tem a sua janelinha.
        public readonly List<Session> Sessions = new List<Session>();
        /// Entrou ou saiu um aparelho.
        public Action Changed = () => { };
        public Action<Pairing> AskPair = p => p.Answer(false);
        public Action<Pairing, bool> PairDone = (p, ok) => { };
        public List<string> Received = new List<string>();
        /// Onde caem os arquivos e o que outro computador pode ver.
        public string Downloads = Folders.Downloads;
        /// O que outro computador autorizado pode ver daqui.
        public string Personal = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        public Hub(Store s) { Store = s; ui.CreateControl(); var h = ui.Handle; }

        public void Post(Action a) { try { ui.BeginInvoke(a); } catch (InvalidOperationException) { } }
        public void Later(int ms, Action a) { System.Threading.Tasks.Task.Delay(ms).ContinueWith(_ => Post(a)); }
        public Session Find(byte[] id) { return Sessions.FirstOrDefault(x => B.Same(x.Phone.Id, id)); }

        public void Start(int port = 47800)
        {
            Listener = new Listener(port);
            var me = Store.Me;
            Listener.Run(sock =>
            {
                Incoming inc;
                try { inc = Wire.Accept(sock, me, Name, Known); } catch (Exception) { sock.Close(); return; }
                if (inc.Pairing != null)
                {
                    var p = inc.Pairing;
                    Post(() => AskPair(p));
                    expect = p.Peer.Id;
                    var ok = p.Wait();
                    if (ok != null) Store.Save(ok);
                    expect = null;
                    Post(() => PairDone(p, ok != null));
                }
                else if (inc.Delivery) Post(() => Receive(inc.Link));
                else Post(() =>
                {
                    if (inc.Computer != null) Remember(inc.Peer.Id, inc.Computer);
                    Attach(inc.Link, inc.Peer, false);
                });
            });
            Mdns = new Mdns(me, Name, Listener.Port);
            Mdns.Start();
        }

        /// Quem acabou de ser autorizado conecta no mesmo instante: espera a gravação terminar.
        volatile byte[] expect;
        Peer Known(byte[] id)
        {
            for (int n = 0; ; n++)
            {
                var p = Store.Find(id);
                var e = expect;
                if (p != null || n >= 50 || e == null || !B.Same(e, id)) return p ?? Store.Find(id);
                Thread.Sleep(100);
            }
        }

        static string KindOf(byte[] id) { return Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Cometa\Tipos", B.Hex(id), null) as string; }
        public static string Kind(Peer p)
        {
            return KindOf(p.Id) ?? (System.Text.RegularExpressions.Regex.IsMatch(p.Name, @"\bTV\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? "tv" : "cel");
        }
        static void Remember(byte[] id, string kind)
        {
            try { Microsoft.Win32.Registry.SetValue(@"HKEY_CURRENT_USER\Software\Cometa\Tipos", B.Hex(id), kind); } catch { }
        }

        Session Attach(Link k, Peer p, bool mine)
        {
            var s = Find(p.Id);
            if (s != null) { s.Attach(k, p, mine); return s; }
            s = new Session(this, p); Sessions.Add(s);
            s.Attach(k, p, mine);
            Changed();
            return s;
        }
        public void Remove(Session s) { if (Sessions.Remove(s)) Changed(); }

        /// Outro computador veio entregar arquivos: não mexe nos conectados.
        void Receive(Link k)
        {
            var folder = Downloads;
            var targets = new List<FileTarget>();
            k.Create = (n, size, tag) =>
            {
                if (tag != null) throw new IOException();
                var t = new FileTarget(folder, n); targets.Add(t); return t;
            };
            k.Finished = o =>
            {
                if (o.Sending) return;
                var saved = targets.Select(t => t.Final).Where(File.Exists).ToList(); targets.Clear();
                Post(() => { if (saved.Count > 0) { Received = saved; System.Media.SystemSounds.Asterisk.Play(); } });
            };
            k.Start();
        }

        public void ShowReceived()
        {
            var r = Received.Where(File.Exists).ToList();
            System.Diagnostics.Process.Start("explorer.exe", r.Count == 0 ? "\"" + Folders.Downloads + "\"" : "/select,\"" + r[0] + "\"");
        }

        /// O que dá para saber de um aparelho, em linhas "rótulo: valor".
        public List<string> Info(Nearby d)
        {
            var kinds = new Dictionary<string, string> { { "cel", "Celular" }, { "tab", "Tablet" }, { "tv", "TV" }, { "pc", "Computador Windows" }, { "mac", "Mac" } };
            string kind; if (!kinds.TryGetValue(d.Kind ?? "", out kind)) kind = "Aparelho";
            var l = new List<string> { "Nome: " + d.Name, "Tipo: " + kind, "IP: " + string.Join(", ", d.Hosts.Take(3).ToArray()) };
            if (d.Port > 0) l.Add("Porta: " + d.Port);
            if (d.System.Length > 0) l.Add("Sistema: " + d.System);
            if (d.Version.Length > 0) l.Add("Cometa: " + d.Version);
            l.Add("Autorizado: " + (Store.Find(d.Id) != null ? "sim" : "ainda não"));
            l.Add("Código: " + B.Hex(d.Id).Substring(0, 8));
            return l;
        }
        public readonly Dictionary<string, Nearby> Seen = new Dictionary<string, Nearby>();

        // MARK: Ir até um aparelho por perto

        readonly HashSet<string> reaching = new HashSet<string>();
        /// Conecta (autorizando na primeira vez) e envia [files].
        public void Reach(Nearby d, List<string> files, Action<string> say, Action<bool> done)
        {
            var key = B.Hex(d.Id);
            // Computador que deixa ver a pasta fica ligado, como um celular. Arquivos soltos nele são só entregues.
            bool computer = d.Computer && (files.Count > 0 || !d.Browses);
            byte mode = (byte)(computer ? 3 : d.Computer ? 4 : 2);
            Remember(d.Id, d.Kind); Seen[key] = d;
            var open1 = Find(d.Id);
            if (!computer && open1 != null && open1.Link != null) { if (files.Count > 0) open1.Send(files); open1.Front(); done(true); return; }
            if (!reaching.Add(key)) return;
            say("Conectando a " + d.Name + "…");
            var me = Store.Me;
            new Thread(() =>
            {
                Func<Peer, Link> open = peer2 =>
                {
                    var s = d.Dial();
                    try { return Wire.Connect(s, me, peer2, mode); } catch { s.Close(); throw; }
                };
                var peer = Store.Find(d.Id); Link link = null; var why = d.Name + " não respondeu";
                try
                {
                    if (peer != null) try { link = open(peer); } catch (NotAuthorized) { Store.Forget(peer.Id); peer = null; }
                    if (peer == null)
                    {
                        var pairing = Wire.Pair(d.Dial(), me, Name);
                        Post(() => { say("Confira o número nos dois aparelhos"); AskPair(pairing); });
                        var ok = pairing.Wait();
                        Post(() => PairDone(pairing, ok != null));
                        if (ok != null && B.Same(ok.Id, d.Id))
                        {
                            Store.Save(ok); peer = ok;
                            // O outro lado pode levar um instante para guardar a autorização.
                            for (int i = 0; i < 5 && link == null; i++) { Thread.Sleep(300); try { link = open(ok); } catch (Exception) { } }
                        }
                        else why = "Não foi autorizado";
                    }
                }
                catch (Exception) { }
                Post(() =>
                {
                    reaching.Remove(key);
                    if (link == null || peer == null) { say(why); done(false); return; }
                    var k = link;
                    if (computer) Deliver(k, d.Name, files, say, done);
                    else
                    {
                        var s = Find(peer.Id);
                        if (s != null && s.Link != null && s.Outgoing) ThreadPool.QueueUserWorkItem(_ => k.Close()); else s = Attach(k, peer, true);
                        s.Last = d;
                        if (files.Count > 0) s.Send(files);
                        say(""); done(true);
                    }
                });
            }) { IsBackground = true }.Start();
        }

        void Deliver(Link k, string name, List<string> files, Action<string> say, Action<bool> done)
        {
            long last = 0; bool over = false;
            Action<string, bool> end = (t, ok) => Post(() => { if (!over) { over = true; say(t); done(ok); } });
            k.Progress = p =>
            {
                long now = DateTime.UtcNow.Ticks;
                if (now - last < 2000000 || p.Total <= 0) return;
                last = now;
                Post(() => say("Enviando para " + name + "… " + (p.Done * 100 / p.Total) + "%"));
            };
            k.Finished = o =>
            {
                bool good = o.Ok == o.Count && !o.Cancelled;
                end(good ? "Enviado para " + name : "Chegaram " + o.Ok + " de " + o.Count, good);
                k.Close();
            };
            k.Closed = () => end("A conexão com " + name + " caiu", false);
            k.Start();
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var items = Files.Expand(files);
                if (items.Count == 0) { end("Nada para enviar", false); k.Close(); } else k.Send(items);
            });
        }
    }
}
