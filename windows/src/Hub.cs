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

    /// Liga a rede à tela. Tudo aqui roda na thread da interface.
    class Hub
    {
        public readonly Store Store;
        public readonly string Name = Environment.MachineName;
        readonly Control ui = new Control();
        public Listener Listener;
        public Mdns Mdns;
        public Link Link;
        public Peer Phone;
        public State State = State.Idle;
        public Progress Progress;
        public string DoneA = "", DoneB = ""; public bool DoneGood;
        public Action Changed = () => { };
        public Action<Pairing> AskPair = p => p.Answer(false);
        public Action<Pairing, bool> PairDone = (p, ok) => { };
        public Action Peek = () => { };
        List<string> received = new List<string>();
        long lastTick;
        /// Onde caem os arquivos e o que outro computador pode ver.
        public string Downloads = Folders.Downloads;
        /// A conexão caiu, mas a janelinha continua na tela até a pessoa fechar.
        public bool Lost;
        /// Muda a cada conexão nova, para a tela saber quando abrir.
        public int Session;
        bool outgoing; Nearby last;
        public Pulls Pulls = new Pulls();

        public Hub(Store s) { Store = s; ui.CreateControl(); var h = ui.Handle; }

        public void Post(Action a) { try { ui.BeginInvoke(a); } catch (InvalidOperationException) { } }
        void Later(int ms, Action a) { System.Threading.Tasks.Task.Delay(ms).ContinueWith(_ => Post(a)); }
        void Set(State s) { State = s; Changed(); }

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

        public bool Computer { get { return PhoneKind == "pc" || PhoneKind == "mac"; } }
        /// Como chamar o aparelho conectado nas mensagens.
        public string Device { get { return Computer ? "computador" : PhoneKind == "tv" ? "TV" : PhoneKind == "tab" ? "tablet" : "celular"; } }
        public string OnDevice { get { return PhoneKind == "tv" ? "na TV" : "no " + Device; } }
        public string TheDevice { get { return PhoneKind == "tv" ? "a TV" : "o " + Device; } }
        /// O tipo de cada aparelho ("cel", "tab" ou "tv"), aprendido na busca, para desenhar o ícone certo.
        public string PhoneKind
        {
            get { return Phone == null ? "cel" : (Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Cometa\Tipos", B.Hex(Phone.Id), null) as string) ?? (System.Text.RegularExpressions.Regex.IsMatch(Phone.Name, @"\bTV\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ? "tv" : "cel"); }
        }
        static void Remember(byte[] id, string kind)
        {
            try { Microsoft.Win32.Registry.SetValue(@"HKEY_CURRENT_USER\Software\Cometa\Tipos", B.Hex(id), kind); } catch { }
        }

        void Attach(Link k, Peer p, bool mine)
        {
            var old = Link;
            var kind = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Cometa\Tipos", B.Hex(p.Id), null) as string;
            bool computer = kind == "pc" || kind == "mac";
            if (old != null)
            {
                bool refuse = false;
                // Os dois clicaram ao mesmo tempo: os dois lados ficam com a ligação de quem tem o menor código.
                if (computer && B.Same(Phone.Id, p.Id) && mine != outgoing)
                {
                    bool iAmLower = string.CompareOrdinal(B.Hex(Store.Me), B.Hex(p.Id)) < 0;
                    refuse = mine != iAmLower;
                }
                // No meio de um envio ninguém toma o lugar.
                else if (computer && State == State.Busy && !B.Same(Phone.Id, p.Id)) refuse = true;
                if (refuse) { ThreadPool.QueueUserWorkItem(_ => k.Close()); return; }
                old.Closed = () => { }; ThreadPool.QueueUserWorkItem(_ => old.Close());
            }
            if (!mine) last = null;
            Link = k; Phone = p; outgoing = mine; Lost = false; Session++; received = new List<string>();
            var folder = Downloads;
            var targets = new List<FileTarget>();           // só a thread de leitura mexe
            var pulls = new Pulls(); Pulls = pulls;
            k.Poked = () => Post(() => { if (Link == k) Peek(); });
            // Só outro computador vê a pasta Downloads; um celular nunca.
            if (computer) k.Answer = (op, body) => Share.Answer(folder, op, body, items => k.Send(items));
            k.Create = (n, size, tag) =>
            {
                if (tag != null && computer && tag.StartsWith("/"))
                {
                    var into = new FileTarget(Share.Resolve(folder, tag), n); targets.Add(into); return into;
                }
                if (tag != null) return pulls.Target(tag, n);
                var t = new FileTarget(folder, n); targets.Add(t); return t;
            };
            k.Progress = pr =>
            {
                long now = DateTime.UtcNow.Ticks;
                if (now - lastTick < 500000 && pr.Done != pr.Total) return;
                lastTick = now;
                Post(() => { if (Link == k) { Progress = pr; Set(State.Busy); } });
            };
            k.Finished = o =>
            {
                var saved = new List<string>();
                if (!o.Sending) { pulls.BatchEnded(!o.Cancelled); saved = targets.Select(t => t.Final).Where(File.Exists).ToList(); targets.Clear(); }
                Post(() => { if (Link == k) Finish(o, saved); });
            };
            k.Closed = () => { pulls.FailAll(); Post(() => { if (Link == k) { Link = null; Lost = true; Set(State.Idle); } }); };
            k.Start(); Set(State.Idle);
        }

        /// Outro computador veio entregar arquivos: não mexe no celular conectado.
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
                Post(() => { if (saved.Count > 0) { received = saved; System.Media.SystemSounds.Asterisk.Play(); } });
            };
            k.Start();
        }

        void Finish(Outcome o, List<string> saved)
        {
            bool good = o.Ok == o.Count && !o.Cancelled;
            var n = o.Ok == 1 ? "1 arquivo" : o.Ok + " arquivos";
            if (saved.Count > 0) { received = saved; System.Media.SystemSounds.Asterisk.Play(); }
            if (o.Cancelled) { DoneA = "Cancelado"; DoneB = ""; DoneGood = false; }
            else if (good) { DoneA = n; DoneB = o.Sending ? char.ToUpper(OnDevice[0]) + OnDevice.Substring(1) : saved.Count == 0 ? "No computador" : "Em Downloads"; DoneGood = true; }
            else { DoneA = o.Ok + " de " + o.Count; DoneB = "Tente de novo"; DoneGood = false; }
            Set(State.Done);
            Later(2500, () => { if (State == State.Done) Set(State.Idle); });
        }

        /// Envia o que foi solto no celular ou escolhido com o botão direito. [into]: pasta aberta do celular.
        public void Send(IEnumerable<string> paths, string into = null)
        {
            var k = Link; var list = paths.ToList();
            if (k == null || list.Count == 0) { System.Media.SystemSounds.Beep.Play(); return; }
            bool computer = Computer;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var items = Files.Expand(list);
                // Num computador a pasta vai com "/" na frente, para não se confundir com o número de um pedido.
                if (into != null) foreach (var i in items) i.Name = Wire.Tagged(computer ? "/" + into : into, i.Name);
                if (items.Count == 0) System.Media.SystemSounds.Beep.Play(); else k.Send(items);
            });
        }

        // MARK: Ver e puxar do celular

        public void Ask(byte op, object query, Action<int, byte[]> done)
        {
            var k = Link;
            if (k == null) { done(3, new byte[0]); return; }
            k.Ask(op, Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(query)), (s, d) => Post(() => done(s, d)));
        }

        class Wanted { public string Path, Dest; public bool Dir; public Action<bool> Done; }
        class Reply { public List<int> f { get; set; } public List<int> v { get; set; } }
        List<Wanted> asked = new List<Wanted>(); int group;
        /// Copia do celular para [dest]. Vários pedidos seguidos viram um envio só.
        public void Pull(string path, bool dir, string dest, Action<bool> done)
        {
            asked.Add(new Wanted { Path = path, Dest = dest, Dir = dir, Done = done });
            if (asked.Count == 1) Later(120, Flush);
        }
        void Flush()
        {
            var l = asked; asked = new List<Wanted>();
            if (Link == null) { foreach (var w in l) w.Done(false); return; }
            // Cada pedido cabe folgado em uma mensagem.
            for (int from = 0; from < l.Count; from += 400) Request(l.Skip(from).Take(400).ToList(), ++group, Link, Pulls);
        }
        void Request(List<Wanted> part, int g, Link k, Pulls p)
        {
            var items = part.Select(w => new Dictionary<string, object> { { "k", p.Add(g, w.Dest, w.Dir, w.Done) }, { "p", w.Path } }).ToArray();
            var body = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "i", items } }));
            k.Ask(4, body, (s, d) =>
            {
                Reply r = null;
                if (s == 0) try { r = new JavaScriptSerializer().Deserialize<Reply>(Encoding.UTF8.GetString(d)); } catch (Exception) { }
                if (r == null) p.Fail(g);
                else ThreadPool.QueueUserWorkItem(_ => { p.Missing(r.f ?? new List<int>()); p.Empty(r.v ?? new List<int>()); });
            });
        }
        /// Pede um arquivo agora, sem juntar com outros: usado quando o Windows está esperando por ele.
        public void PullNow(string path, string dest, Action<bool> done)
        {
            if (Link == null) { done(false); return; }
            Request(new List<Wanted> { new Wanted { Path = path, Dest = dest, Done = done } }, ++group, Link, Pulls);
        }
        /// Copia para a pasta Downloads, como qualquer recebimento.
        public void Fetch(IEnumerable<string> paths)
        {
            Ask(4, new Dictionary<string, object> { { "i", paths.Select(p => new Dictionary<string, object> { { "k", 0 }, { "p", p } }).ToArray() } },
                (s, d) => { if (s != 0) System.Media.SystemSounds.Beep.Play(); });
        }

        public void Cancel()
        {
            var k = Link; if (k == null || State != State.Busy) return;
            bool sending = Progress.Sending;
            ThreadPool.QueueUserWorkItem(_ => { if (sending) k.CancelSend(); else k.CancelReceive(); });
        }
        /// A pessoa fechou: desliga e a janelinha some.
        public void Disconnect()
        {
            var k = Link; Link = null; Phone = null; Lost = false;
            if (k != null) ThreadPool.QueueUserWorkItem(_ => k.Close());
            Set(State.Idle);
        }
        public bool CanReconnect { get { return Lost && last != null; } }
        public void Reconnect(Action<string> say) { if (CanReconnect) Reach(last, new List<string>(), say, ok => { }); }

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
        readonly Dictionary<string, Nearby> seen = new Dictionary<string, Nearby>();
        public List<string> ConnectedInfo()
        {
            if (Phone == null) return new List<string>();
            var ip = Link != null ? Link.Address : ""; Nearby d;
            if (!seen.TryGetValue(B.Hex(Phone.Id), out d)) d = new Nearby { Id = Phone.Id, Name = Phone.Name, Kind = PhoneKind, Hosts = new List<string>() };
            var copy = new Nearby { Id = d.Id, Name = Phone.Name, Kind = d.Kind, System = d.System, Version = d.Version, Hosts = ip.Length > 0 ? new List<string> { ip } : d.Hosts };
            var l = Info(copy);
            l.Add(Link != null ? "Situação: conectado" : "Situação: desconectado");
            return l;
        }
        public void ShowReceived()
        {
            var r = received.Where(File.Exists).ToList();
            System.Diagnostics.Process.Start("explorer.exe", r.Count == 0 ? "\"" + Folders.Downloads + "\"" : "/select,\"" + r[0] + "\"");
        }

        // MARK: Ir até um aparelho por perto

        readonly HashSet<string> reaching = new HashSet<string>();
        /// Conecta (autorizando na primeira vez) e envia [files].
        public void Reach(Nearby d, List<string> files, Action<string> say, Action<bool> done)
        {
            var key = B.Hex(d.Id);
            // Computador que deixa ver a pasta fica ligado, como um celular. Arquivos soltos nele são só entregues.
            bool computer = d.Computer && (files.Count > 0 || !d.Browses);
            byte mode = (byte)(computer ? 3 : d.Computer ? 4 : 2);
            Remember(d.Id, d.Kind); seen[key] = d;
            if (!computer && Link != null && B.Same(Phone.Id, d.Id)) { if (files.Count > 0) Send(files); Session++; Changed(); done(true); return; }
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
                        if (Link != null && B.Same(Phone.Id, peer.Id) && outgoing) ThreadPool.QueueUserWorkItem(_ => k.Close()); else Attach(k, peer, true);
                        last = d;
                        if (files.Count > 0) Send(files);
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
