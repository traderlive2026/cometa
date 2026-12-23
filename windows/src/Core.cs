using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

// Núcleo sem interface: o mesmo protocolo do Android e do Mac (docs/PROTOCOLO.md).
namespace Cometa
{
    class NotAuthorized : Exception { }

    class Peer { public byte[] Id; public string Name; public byte[] Key; }

    static class B
    {
        public static byte[] Join(params byte[][] parts)
        {
            var d = new byte[parts.Sum(p => p.Length)]; int at = 0;
            foreach (var p in parts) { Buffer.BlockCopy(p, 0, d, at, p.Length); at += p.Length; }
            return d;
        }
        public static byte[] Cut(byte[] d, int from, int to) { var r = new byte[to - from]; Buffer.BlockCopy(d, from, r, 0, r.Length); return r; }
        public static byte[] Be32(int v) { return new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v }; }
        public static byte[] Be64(long v) { return Join(Be32((int)(v >> 32)), Be32((int)v)); }
        public static int U32(byte[] d, int at) { return d[at] << 24 | d[at + 1] << 16 | d[at + 2] << 8 | d[at + 3]; }
        public static long I64(byte[] d, int at) { return (long)(uint)U32(d, at) << 32 | (uint)U32(d, at + 4); }
        public static byte[] Random(int n) { var d = new byte[n]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(d); return d; }
        public static byte[] Utf(string s, int max) { var b = Encoding.UTF8.GetBytes(s); return b.Length > max ? Cut(b, 0, max) : b; }
        public static string Hex(byte[] d) { return string.Concat(d.Select(x => x.ToString("x2"))); }
        public static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            int x = 0; for (int i = 0; i < a.Length; i++) x |= a[i] ^ b[i];
            return x == 0;
        }
    }

    static class Crypt
    {
        public static byte[] Sha(byte[] d) { using (var h = SHA256.Create()) return h.ComputeHash(d); }
        public static byte[] Transcript(params byte[][] parts) { return Sha(B.Join(parts.SelectMany(p => new[] { B.Be32(p.Length), p }).ToArray())); }
        static byte[] Mac(byte[] key, byte[] data) { using (var h = new HMACSHA256(key)) return h.ComputeHash(data); }
        public static byte[] Hmac(byte[] key, string label, byte[] t) { return Mac(key, B.Join(Encoding.UTF8.GetBytes(label), t)); }
        public static byte[] Hkdf(byte[] ikm, byte[] salt, string info, int n)
        {
            var prk = Mac(salt, ikm); var output = new List<byte>(); var last = new byte[0];
            for (byte i = 1; output.Count < n; i++) { last = Mac(prk, B.Join(last, Encoding.UTF8.GetBytes(info), new[] { i })); output.AddRange(last); }
            return output.Take(n).ToArray();
        }
    }

    sealed class Sock : IDisposable
    {
        public readonly Socket S;
        int closed;
        public Sock(Socket s)
        {
            S = s; s.NoDelay = true; s.SendTimeout = 20000;
            s.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            s.SendBufferSize = 4 << 20;
            // Aparelho que sumiu da rede é percebido em até uns 2 minutos, sem tráfego constante.
            try { s.IOControl(IOControlCode.KeepAliveValues, B.Join(BitConverter.GetBytes(1), BitConverter.GetBytes(90000), BitConverter.GetBytes(10000)), null); } catch { }
        }
        public void Timeout(int seconds) { S.ReceiveTimeout = seconds * 1000; }
        public void Close() { if (Interlocked.Exchange(ref closed, 1) == 0) { try { S.Shutdown(SocketShutdown.Both); } catch { } S.Close(); } }
        public void Dispose() { Close(); }
        public void Read(byte[] d, int offset, int n)
        {
            int got = 0;
            while (got < n) { int r = S.Receive(d, offset + got, n - got, SocketFlags.None); if (r <= 0) throw new IOException("fechou"); got += r; }
        }
        public void Write(byte[] d, int n)
        {
            int sent = 0;
            while (sent < n) sent += S.Send(d, sent, n - sent, SocketFlags.None);
        }
        public void Frame(params byte[][] parts)
        {
            var body = B.Join(parts); var d = B.Join(B.Be32(body.Length), body); Write(d, d.Length);
        }
        public byte[] Frame(int max = 1024)
        {
            var h = new byte[4]; Read(h, 0, 4); int n = B.U32(h, 0);
            if (n < 1 || n > max) throw new IOException("inválido");
            var d = new byte[n]; Read(d, 0, n); return d;
        }
    }

    sealed class Listener
    {
        public readonly int Port;
        readonly Socket socket;
        public Listener(int preferred)
        {
            socket = new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp);
            socket.DualMode = true; socket.ReceiveBufferSize = 4 << 20;
            socket.ExclusiveAddressUse = true;
            try { socket.Bind(new IPEndPoint(IPAddress.IPv6Any, preferred)); } catch (SocketException) { socket.Bind(new IPEndPoint(IPAddress.IPv6Any, 0)); }
            socket.Listen(8);
            Port = ((IPEndPoint)socket.LocalEndPoint).Port;
        }
        public void Run(Action<Sock> handle)
        {
            var slots = new SemaphoreSlim(8);
            new Thread(() =>
            {
                while (true)
                {
                    Socket c;
                    try { c = socket.Accept(); } catch (ObjectDisposedException) { return; } catch (SocketException) { Thread.Sleep(50); continue; }
                    slots.Wait();
                    new Thread(() => { try { handle(new Sock(c)); } catch { c.Close(); } finally { slots.Release(); } }) { IsBackground = true }.Start();
                }
            }) { IsBackground = true, Name = "cometa.porta" }.Start();
        }
    }

    sealed class Pairing
    {
        public readonly string Code;
        public readonly Peer Peer;
        readonly Sock sock; readonly byte[] t; readonly string mine, other;
        readonly ManualResetEventSlim answered = new ManualResetEventSlim();
        readonly object gate = new object();
        bool? choice;
        /// [server]: quem foi encontrado. Muda só o rótulo de cada confirmação.
        public Pairing(Sock s, byte[] t, string code, Peer peer, bool server)
        {
            sock = s; this.t = t; Code = code; Peer = peer;
            mine = server ? "ok-s" : "ok-c"; other = server ? "ok-c" : "ok-s";
        }
        public void Answer(bool ok) { lock (gate) { if (choice == null) { choice = ok; answered.Set(); } } }
        /// Espera as duas confirmações. Só devolve o aparelho se os dois lados aceitaram.
        public Peer Wait()
        {
            try
            {
                if (!answered.Wait(120000) || choice != true) { sock.Frame(new byte[] { 0 }); return null; }
                sock.Frame(new byte[] { 1 }, Crypt.Hmac(Peer.Key, mine, t));
                sock.Timeout(120);
                var r = sock.Frame();
                return r.Length == 33 && r[0] == 1 && B.Same(B.Cut(r, 1, 33), Crypt.Hmac(Peer.Key, other, t)) ? Peer : null;
            }
            catch (Exception) { return null; }
            finally { sock.Close(); }
        }
    }

    /// Pairing: autorizar. Link: aparelho que fica conectado. Delivery: outro computador que só entrega arquivos.
    class Incoming { public Pairing Pairing; public Link Link; public Peer Peer; public bool Delivery; public string Computer; }

    static class Wire
    {
        public const int Chunk = 256 * 1024, MaxFrame = Chunk + 1024;
        static readonly byte[] Magic = Encoding.ASCII.GetBytes("PNT1");

        static string Code(byte[] z, byte[] t) { return ((uint)B.U32(Crypt.Hkdf(z, t, "cometa par codigo", 4), 0) % 1000000).ToString("000000"); }
        static string Who(byte[] f, int from, string other) { var s = Encoding.UTF8.GetString(f, from, f.Length - from); return s.Length == 0 ? other : s.Length > 60 ? s.Substring(0, 60) : s; }

        /// O lado que é encontrado.
        public static Incoming Accept(Sock s, byte[] id, string name, Func<byte[], Peer> known)
        {
            s.Timeout(10);
            var f1 = s.Frame();
            if (f1.Length < 21 || !B.Same(B.Cut(f1, 0, 4), Magic)) throw new IOException("não é o Cometa");
            var cid = B.Cut(f1, 5, 21);
            using (var keys = new Cng.Agreement())
            {
                var n = B.Random(32);
                if (f1[4] == 1)
                {
                    if (f1.Length < 53) throw new IOException("inválido");
                    var p2 = B.Join(keys.Public, n, id, B.Utf(name, 200));
                    s.Frame(p2);
                    var f3 = s.Frame();
                    if (f3.Length != 97 || !B.Same(Crypt.Sha(f3), B.Cut(f1, 21, 53))) throw new IOException("inválido");
                    var zp = keys.With(B.Cut(f3, 0, 65)); var tp = Crypt.Transcript(f1, p2, f3);
                    var who = new Peer { Id = cid, Name = Who(f1, 53, "Celular"), Key = Crypt.Hkdf(zp, tp, "cometa par chave", 32) };
                    return new Incoming { Pairing = new Pairing(s, tp, Code(zp, tp), who, true) };
                }
                if (f1[4] < 2 || f1[4] > 5 || f1.Length != 118) throw new IOException("inválido");
                var peer = known(cid);
                if (peer == null) { s.Frame(new byte[] { 0 }); throw new NotAuthorized(); }
                var f2 = B.Join(keys.Public, n); var t = Crypt.Transcript(f1, f2);
                s.Frame(f2, Crypt.Hmac(peer.Key, "s", t));
                if (!B.Same(s.Frame(), Crypt.Hmac(peer.Key, "c", t))) throw new NotAuthorized();
                var z = B.Join(keys.With(B.Cut(f1, 21, 86)), peer.Key);
                s.Timeout(0);
                var link = new Link(s, Crypt.Hkdf(z, t, "s2c", 32), Crypt.Hkdf(z, t, "c2s", 32));
                return new Incoming { Link = link, Peer = peer, Delivery = f1[4] == 3, Computer = f1[4] == 4 ? "pc" : f1[4] == 5 ? "mac" : null };
            }
        }

        public static Sock Dial(string host, int port, int ms = 2500)
        {
            IPAddress ip;
            var all = IPAddress.TryParse(host, out ip) ? new[] { ip } : Dns.GetHostAddresses(host);
            foreach (var a in all)
            {
                var s = new Socket(a.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                s.ReceiveBufferSize = 4 << 20;
                try
                {
                    var r = s.BeginConnect(a, port, null, null);
                    if (r.AsyncWaitHandle.WaitOne(ms)) { s.EndConnect(r); return new Sock(s); }
                }
                catch (SocketException) { }
                s.Close();
            }
            throw new IOException("sem resposta");
        }

        public static Pairing Pair(Sock s, byte[] id, string name)
        {
            s.Timeout(15);
            using (var keys = new Cng.Agreement())
            {
                var f3 = B.Join(keys.Public, B.Random(32));
                var f1 = B.Join(Magic, new byte[] { 1 }, id, Crypt.Sha(f3), B.Utf(name, 200));
                s.Frame(f1);
                var f2 = s.Frame();
                if (f2.Length < 113) throw new IOException("inválido");
                s.Frame(f3);
                var z = keys.With(B.Cut(f2, 0, 65)); var t = Crypt.Transcript(f1, f2, f3);
                var peer = new Peer { Id = B.Cut(f2, 97, 113), Name = Who(f2, 113, "Aparelho"), Key = Crypt.Hkdf(z, t, "cometa par chave", 32) };
                return new Pairing(s, t, Code(z, t), peer, false);
            }
        }

        /// [mode]: 2 liga a um celular; 3 só entrega arquivos a um computador; 4 liga um Windows a outro computador.
        public static Link Connect(Sock s, byte[] id, Peer peer, byte mode)
        {
            s.Timeout(10);
            using (var keys = new Cng.Agreement())
            {
                var f1 = B.Join(Magic, new byte[] { mode }, id, keys.Public, B.Random(32));
                s.Frame(f1);
                var r = s.Frame();
                if (r.Length != 129) throw new NotAuthorized();
                var f2 = B.Cut(r, 0, 97); var t = Crypt.Transcript(f1, f2);
                if (!B.Same(B.Cut(r, 97, 129), Crypt.Hmac(peer.Key, "s", t))) throw new NotAuthorized();
                s.Frame(Crypt.Hmac(peer.Key, "c", t));
                var z = B.Join(keys.With(B.Cut(f2, 0, 65)), peer.Key);
                s.Timeout(0);
                return new Link(s, Crypt.Hkdf(z, t, "c2s", 32), Crypt.Hkdf(z, t, "s2c", 32));
            }
        }

        /// Um nome pode vir com destino: \u0001destino\u0001nome.
        public static string SplitName(string raw, out string tag)
        {
            tag = null;
            if (raw.Length > 1 && raw[0] == '\u0001') { int e = raw.IndexOf('\u0001', 1); if (e > 0) { tag = raw.Substring(1, e - 1); return raw.Substring(e + 1); } }
            return raw;
        }
        public static string Tagged(string tag, string name) { return "\u0001" + tag + "\u0001" + name; }
    }

    class Item { public string Name; public string Path; public long Size; }
    class Progress { public bool Sending; public string Name; public int Index, Count; public long Done, Total; }
    class Outcome { public bool Sending, Cancelled; public int Ok, Count; }
    interface ITarget { void Write(byte[] d, int offset, int n); void Commit(); void Abort(); }

    /// Conexão cifrada, usada nos dois sentidos ao mesmo tempo. Parada, não gasta processador.
    sealed class Link
    {
        public Func<string, long, string, ITarget> Create = (n, s, t) => { throw new IOException(); };
        public Action<Progress> Progress = p => { };
        public Action<Outcome> Finished = o => { };
        public Action Closed = () => { };
        /// Pedido do outro lado (abrir uma pasta, puxar um arquivo). Só computadores ligados entre si respondem.
        public Func<int, byte[], KeyValuePair<int, byte[]>> Answer = (op, d) => new KeyValuePair<int, byte[]>(2, new byte[0]);
        public string Address
        {
            get
            {
                try { var a = ((IPEndPoint)sock.S.RemoteEndPoint).Address; return (a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a).ToString(); }
                catch (Exception) { return ""; }
            }
        }
        /// O celular avisou que vale a pena olhar de novo.
        public Action Poked = () => { };

        readonly Sock sock; readonly Cng.Cipher seal, open;
        readonly object output = new object(), gate = new object();
        // Protegidos por `gate`.
        readonly HashSet<int> waiting = new HashSet<int>();
        int okCount; bool isOpen = true, stopSend, refused;
        int nextId = 1, nextAsk = 1;
        readonly Dictionary<int, Action<int, byte[]>> asks = new Dictionary<int, Action<int, byte[]>>();
        readonly Queue<List<Item>> batches = new Queue<List<Item>>();
        bool sending;
        byte[] sendBuffer = new byte[1024];

        public Link(Sock s, byte[] sendKey, byte[] recvKey) { sock = s; seal = new Cng.Cipher(sendKey); open = new Cng.Cipher(recvKey); }

        public void Start() { new Thread(ReadLoop) { IsBackground = true, Name = "cometa.le" }.Start(); }

        public void Send(List<Item> items)
        {
            if (items.Count == 0) return;
            lock (gate) { batches.Enqueue(items); if (sending) return; sending = true; }
            new Thread(() =>
            {
                while (true)
                {
                    List<Item> next;
                    lock (gate) { if (batches.Count == 0) { sending = false; return; } next = batches.Dequeue(); }
                    SendBatch(next);
                }
            }) { IsBackground = true, Name = "cometa.envia" }.Start();
        }

        /// Pergunta algo ao celular. Situação: 0 certo, 1 falta liberar no celular, 2 erro, 3 sem resposta.
        public void Ask(byte op, byte[] body, Action<int, byte[]> done)
        {
            int id;
            lock (gate) { id = isOpen ? nextAsk++ : -1; if (id > 0) asks[id] = done; }
            if (id < 0) { done(3, new byte[0]); return; }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { Put(8, B.Be32(id), new[] { op }, body); } catch { Answered(id, 3, new byte[0]); }
            });
            // Um Cometa antigo no celular não responde.
            System.Threading.Tasks.Task.Delay(25000).ContinueWith(_ => Answered(id, 3, new byte[0]));
        }
        void Answered(int id, int status, byte[] d)
        {
            Action<int, byte[]> f;
            lock (gate) { if (!asks.TryGetValue(id, out f)) return; asks.Remove(id); }
            f(status, d);
        }

        public void CancelSend() { lock (gate) { stopSend = true; Monitor.PulseAll(gate); } }
        public void CancelReceive() { lock (gate) refused = true; try { Put(6, new byte[] { 2 }); } catch { } }
        public void Close() { try { Put(7); } catch { } Shut(); }

        void Shut()
        {
            List<Action<int, byte[]>> left;
            lock (gate)
            {
                if (!isOpen) return;
                isOpen = false; left = asks.Values.ToList(); asks.Clear(); Monitor.PulseAll(gate);
            }
            sock.Close();
            foreach (var f in left) f(3, new byte[0]);
            Closed();
        }

        void Put(byte type, params byte[][] parts)
        {
            int body = 1; foreach (var p in parts) body += p.Length;
            lock (output)
            {
                if (sendBuffer.Length < body + 20) sendBuffer = new byte[Math.Max(body + 20, Wire.MaxFrame + 32)];
                var f = sendBuffer;
                Buffer.BlockCopy(B.Be32(body + 16), 0, f, 0, 4);
                f[4] = type; int at = 5;
                foreach (var p in parts) { Buffer.BlockCopy(p, 0, f, at, p.Length); at += p.Length; }
                seal.Run(true, f, 4, body);
                sock.Write(f, body + 20);
            }
        }

        void SendBatch(List<Item> items)
        {
            bool open1;
            lock (gate) { stopSend = false; waiting.Clear(); okCount = 0; open1 = isOpen; }
            if (!open1) { Finished(new Outcome { Sending = true, Count = items.Count }); return; }
            try
            {
                long total = items.Sum(i => i.Size), done = 0;
                Put(1, B.Be32(items.Count), B.Be64(total));
                var buf = new byte[Wire.Chunk + 4];
                for (int i = 0; i < items.Count; i++)
                {
                    var it = items[i]; string tag; var shown = Wire.SplitName(it.Name, out tag);
                    int id;
                    lock (gate) { if (stopSend) break; id = nextId++; waiting.Add(id); }
                    Put(2, B.Be32(id), B.Be64(it.Size), Encoding.UTF8.GetBytes(it.Name));
                    Action tell = () => Progress(new Progress { Sending = true, Name = shown, Index = i + 1, Count = items.Count, Done = done, Total = total });
                    tell();
                    bool failed = false;
                    FileStream f = null;
                    try { f = new FileStream(it.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan); }
                    catch (Exception) { failed = true; }
                    if (f != null)
                        using (f)
                            while (true)
                            {
                                lock (gate) if (stopSend) break;
                                int n;
                                try { n = f.Read(buf, 0, Wire.Chunk); } catch (IOException) { failed = true; break; }
                                if (n <= 0) break;
                                var part = B.Cut(buf, 0, n);
                                Put(3, B.Be32(id), part);
                                done += n; tell();
                            }
                    bool stop; lock (gate) stop = stopSend;
                    if (!stop || failed) Put(4, B.Be32(id), new byte[] { (byte)(failed ? 1 : 0) });
                }
                int ok; bool cancelled;
                lock (gate)
                {
                    while (isOpen && !stopSend && waiting.Count > 0) Monitor.Wait(gate);
                    ok = okCount; cancelled = stopSend;
                }
                if (cancelled) Put(6, new byte[] { 1 });
                Finished(new Outcome { Sending = true, Ok = ok, Count = items.Count, Cancelled = cancelled });
            }
            catch (Exception) { Finished(new Outcome { Sending = true, Count = items.Count }); Shut(); }
        }

        void ReadLoop()
        {
            ITarget target = null; int cur = 0, count = 0, index = 0, saved = 0; long size = 0, got = 0, total = 0, done = 0; string name = ""; bool active = false;
            Action drop = () => { if (target != null) target.Abort(); target = null; };
            Action tell = () => { bool r; lock (gate) r = refused; if (!r) Progress(new Progress { Name = name, Index = index, Count = count, Done = done, Total = total }); };
            var head = new byte[4]; var b = new byte[Wire.MaxFrame + 32];
            try
            {
                while (true)
                {
                    sock.Read(head, 0, 4); int frame = B.U32(head, 0);
                    if (frame < 17 || frame > Wire.MaxFrame) throw new IOException("inválido");
                    sock.Read(b, 0, frame);
                    int len = frame - 16;
                    open.Run(false, b, 0, len);
                    Action<int> need = k => { if (len < k) throw new IOException("inválido"); };
                    bool no;
                    switch (b[0])
                    {
                        case 1:
                            need(13); drop(); lock (gate) refused = false; active = true;
                            count = B.U32(b, 1); total = B.I64(b, 5); index = 0; done = 0; saved = 0; break;
                        case 2:
                            need(14); drop();
                            cur = B.U32(b, 1); size = B.I64(b, 5); got = 0; index++;
                            string tag; name = Wire.SplitName(Encoding.UTF8.GetString(b, 13, len - 13), out tag);
                            lock (gate) no = refused;
                            if (!no) try { target = Create(Files.CleanName(name), size, tag); } catch (Exception) { target = null; }
                            tell(); break;
                        case 3:
                            need(5); int n = len - 5; got += n; done += n;
                            if (B.U32(b, 1) == cur && target != null) try { target.Write(b, 5, n); } catch (Exception) { drop(); }
                            tell(); break;
                        case 4:
                            need(6); var t = target; target = null; bool ok = false;
                            if (t != null)
                            {
                                if (b[5] == 0 && (size < 0 || got == size)) try { t.Commit(); ok = true; } catch (Exception) { }
                                if (!ok) t.Abort();
                            }
                            if (ok) saved++;
                            lock (gate) no = refused;
                            if (!no)
                            {
                                Put(5, B.Cut(b, 1, 5), new byte[] { (byte)(ok ? 0 : 1) });
                                if (index == count) { active = false; Finished(new Outcome { Ok = saved, Count = count }); }
                            }
                            break;
                        case 5:
                            need(6);
                            lock (gate) { if (waiting.Remove(B.U32(b, 1)) && b[5] == 0) okCount++; Monitor.PulseAll(gate); }
                            break;
                        case 6:
                            need(2);
                            if (b[1] == 1) { drop(); if (active) { active = false; Finished(new Outcome { Ok = saved, Count = count, Cancelled = true }); } }
                            else CancelSend();
                            break;
                        case 7: return;
                        case 8:
                            need(6); var asked = B.Cut(b, 1, 5); int op = b[5]; var query = B.Cut(b, 6, len);
                            ThreadPool.QueueUserWorkItem(_ =>
                            {
                                try { var r = Answer(op, query); Put(9, asked, new[] { (byte)r.Key }, r.Value); } catch (Exception) { }
                            });
                            break;
                        case 9: need(6); Answered(B.U32(b, 1), b[5], B.Cut(b, 6, len)); break;
                        case 10: Poked(); break;
                    }
                }
            }
            catch (Exception) { }
            finally
            {
                drop();
                if (active) Finished(new Outcome { Ok = saved, Count = count });
                Shut();
            }
        }
    }

    static class Files
    {
        /// Nada que venha da rede pode escrever fora da pasta de destino.
        public static string CleanName(string raw)
        {
            var bad = Path.GetInvalidFileNameChars();
            var parts = raw.Split('/', '\\').Select(p =>
            {
                var s = new string(p.Select(c => c < 32 ? ' ' : Array.IndexOf(bad, c) >= 0 || ":*?\"<>|".IndexOf(c) >= 0 ? '_' : c).ToArray()).Trim().TrimStart('.').TrimEnd('.', ' ');
                var stem = s.Split('.')[0].ToUpperInvariant();   // nomes reservados do Windows
                if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL" || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3]))) s = "_" + s;
                return s.Length > 120 ? s.Substring(0, 100) + s.Substring(s.Length - 20) : s;
            }).Where(s => s.Length > 0).ToArray();
            return parts.Length == 0 ? "arquivo" : string.Join("\\", parts.Skip(Math.Max(0, parts.Length - 8)));
        }

        /// Transforma arquivos e pastas soltos pelo usuário em uma lista de envio.
        public static List<Item> Expand(IEnumerable<string> paths)
        {
            var output = new List<Item>();
            foreach (var p in paths)
            {
                if (File.Exists(p)) { output.Add(new Item { Name = Path.GetFileName(p), Path = p, Size = new FileInfo(p).Length }); continue; }
                if (!Directory.Exists(p)) continue;
                var root = new DirectoryInfo(p);
                Walk(root, root.Name, output, 0);
            }
            return output;
        }
        static void Walk(DirectoryInfo d, string prefix, List<Item> output, int depth)
        {
            try
            {
                foreach (var f in d.GetFiles()) if ((f.Attributes & FileAttributes.Hidden) == 0) output.Add(new Item { Name = prefix + "/" + f.Name, Path = f.FullName, Size = f.Length });
                foreach (var s in d.GetDirectories())
                    if (depth < 20 && (s.Attributes & (FileAttributes.Hidden | FileAttributes.ReparsePoint)) == 0) Walk(s, prefix + "/" + s.Name, output, depth + 1);
            }
            catch (UnauthorizedAccessException) { } catch (IOException) { }
        }
    }

    sealed class FileTarget : ITarget
    {
        readonly FileStream h; readonly string tmp;
        public string Final;
        readonly bool replace;
        public FileTarget(string folder, string name, bool replace = false)
        {
            this.replace = replace;
            Final = Path.Combine(folder, name);
            var dir = Path.GetDirectoryName(Final);
            Directory.CreateDirectory(dir);
            tmp = Path.Combine(dir, ".cometa-" + Guid.NewGuid().ToString("N"));
            h = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
        }
        public void Write(byte[] d, int offset, int n) { h.Write(d, offset, n); }
        public void Commit()
        {
            h.Close();
            string dir = Path.GetDirectoryName(Final), stem = Path.GetFileNameWithoutExtension(Final), ext = Path.GetExtension(Final);
            // Voltando de uma edição: o antigo vai para a Lixeira e o novo fica com o nome dele.
            if (replace && File.Exists(Final)) Share.Recycle(Final);
            for (int n = 2; File.Exists(Final) || Directory.Exists(Final); n++) Final = Path.Combine(dir, stem + " " + n + ext);
            File.Move(tmp, Final);
        }
        public void Abort() { try { h.Close(); File.Delete(tmp); } catch (IOException) { } }
    }

    /// O que foi puxado do celular e onde cada coisa deve cair.
    sealed class Pulls
    {
        class One { public int Group; public string Dest; public bool Dir, Bad; public Action<bool> Done; }
        readonly object gate = new object();
        readonly Dictionary<int, One> all = new Dictionary<int, One>();
        int next = 1; int? active;

        public int Add(int group, string dest, bool dir, Action<bool> done)
        {
            lock (gate) { int k = next++; all[k] = new One { Group = group, Dest = dest, Dir = dir, Done = done }; return k; }
        }
        void End(int k, bool ok)
        {
            One o;
            lock (gate) { if (!all.TryGetValue(k, out o)) return; all.Remove(k); }
            o.Done(ok);
        }
        /// Chamado para cada arquivo que chega com número. Número desconhecido é recusado.
        public ITarget Target(string tag, string name)
        {
            int k; One o;
            if (!int.TryParse(tag, out k)) throw new IOException();
            lock (gate) { if (!all.TryGetValue(k, out o)) throw new IOException(); active = o.Group; }
            var t = o.Dir ? new FileTarget(o.Dest, name) : new FileTarget(Path.GetDirectoryName(o.Dest), Path.GetFileName(o.Dest));
            return new Watched(t, ok =>
            {
                if (!o.Dir) End(k, ok); else if (!ok) lock (gate) o.Bad = true;
            });
        }
        /// Acabou uma leva: o que era dela e não chegou, não chega mais.
        public void BatchEnded(bool whole)
        {
            List<KeyValuePair<int, One>> mine;
            lock (gate) { if (active == null) return; int g = active.Value; active = null; mine = all.Where(p => p.Value.Group == g).ToList(); }
            foreach (var p in mine) End(p.Key, whole && p.Value.Dir && !p.Value.Bad);
        }
        public void Missing(IEnumerable<int> keys) { foreach (var k in keys) End(k, false); }
        public void Empty(IEnumerable<int> keys)
        {
            foreach (var k in keys)
            {
                One o; lock (gate) if (!all.TryGetValue(k, out o)) continue;
                try { Directory.CreateDirectory(o.Dest); End(k, true); } catch (Exception) { End(k, false); }
            }
        }
        public void Fail(int group) { List<int> l; lock (gate) l = all.Where(p => p.Value.Group == group).Select(p => p.Key).ToList(); foreach (var k in l) End(k, false); }
        public void FailAll() { List<int> l; lock (gate) l = all.Keys.ToList(); foreach (var k in l) End(k, false); }

        sealed class Watched : ITarget
        {
            readonly FileTarget t; readonly Action<bool> end;
            public Watched(FileTarget t, Action<bool> end) { this.t = t; this.end = end; }
            public void Write(byte[] d, int o, int n) { t.Write(d, o, n); }
            public void Commit() { try { t.Commit(); } catch { t.Abort(); end(false); throw; } end(true); }
            public void Abort() { t.Abort(); end(false); }
        }
    }
}
