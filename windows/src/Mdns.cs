using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Cometa
{
    /// Um aparelho com o Cometa que apareceu na rede.
    class Nearby
    {
        public byte[] Id; public string Name, Kind; public List<string> Hosts; public int Port;
        /// Sistema e versão do Cometa, quando o aparelho conta; [Browses]: computador que deixa ver a pasta Downloads.
        public string System = "", Version = ""; public bool Browses;
        public bool Computer { get { return Kind == "mac" || Kind == "pc"; } }
        public Sock Dial()
        {
            foreach (var h in Hosts) try { return Wire.Dial(h, Port); } catch (Exception) { }
            throw new IOException("sem resposta");
        }
    }

    /// Busca e anúncio do serviço _cometa._tcp (mDNS), sem depender de nada instalado.
    /// Parado ele só dorme esperando um pacote; só pergunta pela rede entre [Look] e [Stop].
    class Mdns
    {
        const string Service = "_cometa._tcp.local";
        static readonly IPAddress Group = IPAddress.Parse("224.0.0.251");
        const int Port = 5353;

        readonly byte[] id; readonly string name, instance, host; readonly int tcp;
        Socket socket;
        readonly object gate = new object();
        Timer asking; int wait;
        public Action<List<Nearby>> Changed = l => { };

        class Svc { public string Host; public int Port; public Dictionary<string, string> Txt; public DateTime Seen; public string From; }
        readonly Dictionary<string, Svc> services = new Dictionary<string, Svc>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, List<string>> addresses = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        bool looking; string told = "";

        readonly string kind;
        public Mdns(byte[] id, string name, int tcpPort, string kind = "pc")
        {
            this.kind = kind; this.id = id; this.name = name; tcp = tcpPort;
            var label = name.Replace('.', ' ');
            while (Encoding.UTF8.GetByteCount(label) > 60) label = label.Substring(0, label.Length - 1);
            instance = label;
            host = "cometa-" + B.Hex(id).Substring(0, 8) + ".local";
        }

        static List<IPAddress> Mine()
        {
            var l = new List<IPAddress>();
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var a in n.GetIPProperties().UnicastAddresses)
                    if (a.Address.AddressFamily == AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254")) l.Add(a.Address);
            }
            return l;
        }

        public static List<string> Addresses() { return Mine().Select(a => a.ToString()).Take(3).ToList(); }

        public void Start()
        {
            try
            {
                socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                socket.ExclusiveAddressUse = false;
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                socket.Bind(new IPEndPoint(IPAddress.Any, Port));
                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
                socket.MulticastLoopback = true;
            }
            catch (SocketException) { socket = null; return; }
            Join();
            new Thread(Listen) { IsBackground = true, Name = "cometa.mdns" }.Start();
            NetworkChange.NetworkAddressChanged += (s, e) => ThreadPool.QueueUserWorkItem(_ => { Join(); Announce(120); });
            Announce(120);
            // A segunda vez cobre um pacote perdido no Wi-Fi.
            System.Threading.Tasks.Task.Delay(1200).ContinueWith(_ => Announce(120));
        }
        void Join()
        {
            foreach (var a in Mine())
                try { socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(Group, a)); }
                catch (SocketException) { }
        }
        public void Quit() { Announce(0); }

        public void Look()
        {
            lock (gate)
            {
                services.Clear(); addresses.Clear(); looking = true; told = ""; wait = 1000;
                if (asking == null) asking = new Timer(_ => Ask(), null, 0, Timeout.Infinite);
                else asking.Change(0, Timeout.Infinite);
            }
        }
        public void Stop() { lock (gate) { looking = false; if (asking != null) asking.Change(Timeout.Infinite, Timeout.Infinite); } }

        void Ask()
        {
            lock (gate) if (!looking) return;
            var q = new Packet(false);
            q.Question(Service, 12);
            SendAll(q, null);
            lock (gate)
            {
                if (!looking) return;
                asking.Change(wait, Timeout.Infinite);
                wait = Math.Min(wait * 2, 16000);
            }
            Tell();
        }

        // MARK: Envio

        class Packet
        {
            readonly MemoryStream m = new MemoryStream(); int questions, answers; readonly bool response;
            public Packet(bool response) { this.response = response; m.Write(new byte[12], 0, 12); }
            void U16(int v) { m.WriteByte((byte)(v >> 8)); m.WriteByte((byte)v); }
            static void Name(Stream s, string name, string first)
            {
                var labels = new List<string>(); if (first != null) labels.Add(first); labels.AddRange(name.Split('.'));
                foreach (var l in labels) { var b = Encoding.UTF8.GetBytes(l); s.WriteByte((byte)b.Length); s.Write(b, 0, b.Length); }
                s.WriteByte(0);
            }
            public void Question(string name, int type) { Name(m, name, null); U16(type); U16(1); questions++; }
            public void Record(string first, string name, int type, bool unique, int ttl, Action<MemoryStream> data)
            {
                Name(m, name, first); U16(type); U16(unique ? 0x8001 : 1); U16(ttl >> 16); U16(ttl);
                var d = new MemoryStream(); data(d); U16((int)d.Length); d.WriteTo(m); answers++;
            }
            public static void Target(MemoryStream s, string name, string first) { Name(s, name, first); }
            public byte[] Bytes()
            {
                var b = m.ToArray();
                if (response) { b[2] = 0x84; }
                b[5] = (byte)questions; b[7] = (byte)answers;
                return b;
            }
        }

        Packet Mine(IPAddress address, int ttl)
        {
            var p = new Packet(true);
            p.Record(null, Service, 12, false, ttl, d => Packet.Target(d, Service, instance));
            p.Record(instance, Service, 33, true, ttl, d => { d.Write(new byte[4], 0, 4); d.WriteByte((byte)(tcp >> 8)); d.WriteByte((byte)tcp); Packet.Target(d, host, null); });
            p.Record(instance, Service, 16, true, ttl, d =>
            {
                foreach (var t in new[] { "id=" + B.Hex(id), "nome=" + name, "tipo=" + kind, "so=" + OsName(), "v=" + Build.Version, "navega=1" })
                {
                    var b = B.Utf(t, 255); d.WriteByte((byte)b.Length); d.Write(b, 0, b.Length);
                }
            });
            p.Record(null, host, 1, true, ttl, d => { var a = address.GetAddressBytes(); d.Write(a, 0, 4); });
            return p;
        }

        static string OsName()
        {
            int build;
            var b = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuildNumber", null) as string;
            return int.TryParse(b, out build) ? "Windows " + (build >= 22000 ? "11" : "10") : "Windows";
        }

        readonly object sending = new object();
        void SendAll(Packet question, IPEndPoint to)
        {
            if (socket == null) return;
            foreach (var a in Mine())
                lock (sending)
                    try
                    {
                        socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, a.GetAddressBytes());
                        socket.SendTo(question.Bytes(), to ?? new IPEndPoint(Group, Port));
                    }
                    catch (SocketException) { }
        }
        void Announce(int ttl) { Announce(ttl, null); }
        void Announce(int ttl, IPEndPoint to)
        {
            if (socket == null) return;
            foreach (var a in Mine())
                lock (sending)
                    try
                    {
                        socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, a.GetAddressBytes());
                        socket.SendTo(Mine(a, ttl).Bytes(), to ?? new IPEndPoint(Group, Port));
                    }
                    catch (SocketException) { }
        }

        // MARK: Recebimento

        void Listen()
        {
            var buf = new byte[9000];
            while (true)
            {
                EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                int n;
                try { n = socket.ReceiveFrom(buf, ref from); }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { Thread.Sleep(100); continue; }
                try { Read(B.Cut(buf, 0, n), (IPEndPoint)from); } catch (Exception) { /* pacote estranho */ }
            }
        }

        static string ReadName(byte[] d, ref int at)
        {
            var labels = new List<string>(); int p = at, jumps = 0; bool jumped = false;
            while (true)
            {
                int len = d[p];
                if (len == 0) { p++; break; }
                if ((len & 0xC0) == 0xC0)
                {
                    if (++jumps > 20) throw new IOException();
                    if (!jumped) at = p + 2;
                    jumped = true; p = (len & 0x3F) << 8 | d[p + 1]; continue;
                }
                labels.Add(Encoding.UTF8.GetString(d, p + 1, len)); p += 1 + len;
            }
            if (!jumped) at = p;
            return string.Join(".", labels);
        }

        void Read(byte[] d, IPEndPoint from)
        {
            if (d.Length < 12) return;
            Func<int, int> u16 = i => d[i] << 8 | d[i + 1];
            bool response = (d[2] & 0x80) != 0;
            int at = 12, questions = u16(4), records = u16(6) + u16(8) + u16(10);
            string mine = instance + "." + Service;
            for (int i = 0; i < questions; i++)
            {
                var q = ReadName(d, ref at); at += 4;
                if (!response && (q.Equals(Service, StringComparison.OrdinalIgnoreCase) || q.Equals(mine, StringComparison.OrdinalIgnoreCase) || q.Equals(host, StringComparison.OrdinalIgnoreCase)))
                {
                    Announce(120);
                    if (from.Port != Port) Announce(10, from);
                    return;
                }
            }
            if (!response) return;
            lock (gate) if (!looking) return;
            for (int i = 0; i < records; i++)
            {
                var owner = ReadName(d, ref at);
                int type = u16(at), ttl = u16(at + 4) << 16 | u16(at + 6), len = u16(at + 8), start = at + 10;
                at = start + len;
                bool ours = owner.EndsWith("." + Service, StringComparison.OrdinalIgnoreCase);
                lock (gate)
                {
                    if (type == 12 && owner.Equals(Service, StringComparison.OrdinalIgnoreCase))
                    {
                        int p = start; var target = ReadName(d, ref p);
                        if (ttl == 0) services.Remove(target); else Get(target).From = from.Address.ToString();
                    }
                    else if (ours && ttl > 0 && type == 33)
                    {
                        var s = Get(owner); s.Port = u16(start + 4); int p = start + 6; s.Host = ReadName(d, ref p); s.From = from.Address.ToString();
                    }
                    else if (ours && ttl > 0 && type == 16)
                    {
                        var t = new Dictionary<string, string>();
                        for (int p = start; p < start + len; p += 1 + d[p])
                        {
                            var line = Encoding.UTF8.GetString(d, p + 1, d[p]); int e = line.IndexOf('=');
                            if (e > 0) t[line.Substring(0, e)] = line.Substring(e + 1);
                        }
                        Get(owner).Txt = t;
                    }
                    else if (type == 1 && len == 4 && ttl > 0)
                    {
                        List<string> l; if (!addresses.TryGetValue(owner, out l)) addresses[owner] = l = new List<string>();
                        var a = new IPAddress(B.Cut(d, start, start + 4)).ToString();
                        if (!l.Contains(a)) l.Add(a);
                    }
                }
            }
            // Quem respondeu só com o nome: pergunta o resto.
            List<string> missing;
            lock (gate) missing = services.Where(s => s.Value.Txt == null || s.Value.Host == null).Select(s => s.Key).Take(8).ToList();
            if (missing.Count > 0)
            {
                var q = new Packet(false);
                foreach (var m in missing) { q.Question(m, 33); q.Question(m, 16); }
                SendAll(q, null);
            }
            Tell();
        }
        Svc Get(string name)
        {
            Svc s; if (!services.TryGetValue(name, out s)) services[name] = s = new Svc();
            s.Seen = DateTime.UtcNow; return s;
        }

        static byte[] Unhex(string s)
        {
            if (s == null || s.Length != 32 || !s.All(Uri.IsHexDigit)) return null;
            return Enumerable.Range(0, 16).Select(i => Convert.ToByte(s.Substring(2 * i, 2), 16)).ToArray();
        }

        void Tell()
        {
            var found = new Dictionary<string, Nearby>();
            lock (gate)
            {
                if (!looking) return;
                foreach (var s in services.Values)
                {
                    if (s.Txt == null || s.Host == null || s.Port == 0) continue;
                    string hex, nome, tipo;
                    s.Txt.TryGetValue("id", out hex); s.Txt.TryGetValue("nome", out nome); s.Txt.TryGetValue("tipo", out tipo);
                    var other = Unhex(hex);
                    if (other == null || B.Same(other, id)) continue;
                    var hosts = new List<string>(); List<string> l;
                    if (addresses.TryGetValue(s.Host, out l)) hosts.AddRange(l);
                    // O endereço de quem mandou o pacote é o que certamente alcança.
                    hosts.Remove(s.From); hosts.Insert(0, s.From);
                    string so, v, navega;
                    s.Txt.TryGetValue("so", out so); s.Txt.TryGetValue("v", out v); s.Txt.TryGetValue("navega", out navega);
                    found[B.Hex(other)] = new Nearby { Id = other, Name = nome ?? "Aparelho", Kind = tipo ?? "mac", Port = s.Port, Hosts = hosts, System = so ?? "", Version = v ?? "", Browses = navega == "1" };
                }
            }
            var list = found.Values.OrderBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(n => B.Hex(n.Id)).ToList();
            var key = string.Join("|", list.Select(n => B.Hex(n.Id) + n.Name + n.Port + n.Hosts[0]));
            lock (gate) { if (key == told) return; told = key; }
            Changed(list);
        }
    }
}
