using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace Cometa
{
    /// Um aparelho conectado: a ligação, o que está passando e o que se pode fazer nele.
    class Session
    {
        readonly Hub root;
        public Link Link;
        public Peer Phone;
        public State State = State.Idle;
        public Progress Progress;
        public string DoneA = "", DoneB = ""; public bool DoneGood;
        /// Algo mudou neste aparelho.
        public Action Changed = () => { };
        public Action Peek = () => { };
        /// Trazer a janelinha deste aparelho para a frente.
        public Action Front = () => { };
        /// A conexão caiu, mas a janelinha continua na tela até a pessoa fechar.
        public bool Lost, Closed;
        /// Muda a cada conexão nova, para a tela saber quando abrir.
        public int Turn;
        public bool Outgoing; public Nearby Last;
        public Pulls Pulls = new Pulls();
        long lastTick;

        public Session(Hub root, Peer p) { this.root = root; Phone = p; }

        void Set(State s) { State = s; Changed(); }
        public string Name { get { return root.Name; } }
        public bool Computer { get { return PhoneKind == "pc" || PhoneKind == "mac"; } }
        /// Como chamar o aparelho conectado nas mensagens.
        public string Device { get { return Computer ? "computador" : PhoneKind == "tv" ? "TV" : PhoneKind == "tab" ? "tablet" : "celular"; } }
        public string OnDevice { get { return PhoneKind == "tv" ? "na TV" : "no " + Device; } }
        public string TheDevice { get { return PhoneKind == "tv" ? "a TV" : "o " + Device; } }
        /// O tipo ("cel", "tab", "tv", "pc" ou "mac"), aprendido na busca, para desenhar o ícone certo.
        public string PhoneKind { get { return Hub.Kind(Phone); } }

        public void Attach(Link k, Peer p, bool mine)
        {
            var old = Link;
            Phone = p;
            bool computer = Computer;
            if (old != null)
            {
                // Os dois clicaram ao mesmo tempo: os dois lados ficam com a ligação de quem tem o menor código.
                if (computer && mine != Outgoing)
                {
                    bool iAmLower = string.CompareOrdinal(B.Hex(root.Store.Me), B.Hex(p.Id)) < 0;
                    if (mine != iAmLower) { ThreadPool.QueueUserWorkItem(_ => k.Close()); return; }
                }
                old.Closed = () => { }; ThreadPool.QueueUserWorkItem(_ => old.Close());
            }
            if (!mine) Last = null;
            Link = k; Outgoing = mine; Lost = false; Turn++;
            var folder = root.Downloads;
            var home = root.Personal;
            var targets = new List<FileTarget>();           // só a thread de leitura mexe
            var pulls = new Pulls(); Pulls = pulls;
            k.Poked = () => root.Post(() => { if (Link == k) Peek(); });
            // Só outro computador vê as pastas pessoais; um celular nunca.
            if (computer) k.Answer = (op, body) => Share.Answer(home, op, body, items => k.Send(items));
            k.Create = (n, size, tag) =>
            {
                // "=" na frente: é a volta de um arquivo editado lá, e toma o lugar do antigo.
                if (tag != null && computer && (tag.StartsWith("/") || tag.StartsWith("=/")))
                {
                    var into = new FileTarget(Share.Resolve(home, tag.TrimStart('=')), n, tag[0] == '='); targets.Add(into); return into;
                }
                if (tag != null) return pulls.Target(tag, n);
                var t = new FileTarget(folder, n); targets.Add(t); return t;
            };
            k.Progress = pr =>
            {
                long now = DateTime.UtcNow.Ticks;
                if (now - lastTick < 500000 && pr.Done != pr.Total) return;
                lastTick = now;
                root.Post(() => { if (Link == k) { Progress = pr; Set(State.Busy); } });
            };
            k.Finished = o =>
            {
                var saved = new List<string>();
                if (!o.Sending) { pulls.BatchEnded(!o.Cancelled); saved = targets.Select(t => t.Final).Where(File.Exists).ToList(); targets.Clear(); }
                root.Post(() => { if (Link == k) Finish(o, saved); });
            };
            k.Closed = () => { pulls.FailAll(); root.Post(() => { if (Link == k) {
                Link = null; Lost = true; Set(State.Idle);
                // O outro fechou o Cometa ou a rede caiu: depois de 3 segundos sem voltar, a janela sai.
                root.Later(3000, () => { if (Lost && !Closed && Link == null) Disconnect(); });
            } }); };
            k.Start(); Set(State.Idle);
        }

        void Finish(Outcome o, List<string> saved)
        {
            bool good = o.Ok == o.Count && !o.Cancelled;
            var n = o.Ok == 1 ? "1 arquivo" : o.Ok + " arquivos";
            if (saved.Count > 0) { root.Received = saved; System.Media.SystemSounds.Asterisk.Play(); }
            if (o.Cancelled) { DoneA = "Cancelado"; DoneB = ""; DoneGood = false; }
            else if (good) { DoneA = n; DoneB = o.Sending ? char.ToUpper(OnDevice[0]) + OnDevice.Substring(1) : saved.Count == 0 ? "No computador" : "Em Downloads"; DoneGood = true; }
            else { DoneA = o.Ok + " de " + o.Count; DoneB = "Tente de novo"; DoneGood = false; }
            Set(State.Done);
            root.Later(2500, () => { if (State == State.Done) Set(State.Idle); });
        }

        /// Envia o que foi solto ou escolhido. [into]: pasta aberta do outro. [replace]: toma o lugar do que já está lá.
        public void Send(IEnumerable<string> paths, string into = null, bool replace = false)
        {
            var k = Link; var list = paths.ToList();
            if (k == null || list.Count == 0) { System.Media.SystemSounds.Beep.Play(); return; }
            bool computer = Computer;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var items = Files.Expand(list);
                // Num computador a pasta vai com "/" na frente, para não se confundir com o número de um pedido.
                var tag = into == null && !replace ? null : (replace ? "=" : "") + (computer ? "/" + into : into);
                if (tag != null) foreach (var i in items) i.Name = Wire.Tagged(tag, i.Name);
                if (items.Count == 0) System.Media.SystemSounds.Beep.Play(); else k.Send(items);
            });
        }

        /// Copia de outro aparelho conectado para este, passando por uma pasta temporária deste computador.
        public void CopyFrom(Session source, List<Entry> what, string into)
        {
            if (source == null || Link == null || what.Count == 0) { System.Media.SystemSounds.Beep.Play(); return; }
            var temp = Path.Combine(Passing, Guid.NewGuid().ToString("N"));
            var got = new List<string>(); int left = what.Count;
            for (int i = 0; i < what.Count; i++)
            {
                var e = what[i]; var dest = Path.Combine(temp, i.ToString(), Files.CleanName(e.n));
                source.Pull(e.Path, e.Dir, dest, ok => root.Post(() =>
                {
                    if (ok) got.Add(dest);
                    if (--left > 0) return;
                    if (got.Count == what.Count) Send(got, into);
                    else { if (got.Count > 0) Send(got, into); System.Media.SystemSounds.Beep.Play(); }
                }));
            }
        }
        public static string Passing { get { return Path.Combine(Path.GetTempPath(), "Cometa-passagem"); } }

        // MARK: Ver, puxar e mexer no outro

        public void Ask(byte op, object query, Action<int, byte[]> done)
        {
            var k = Link;
            if (k == null) { done(3, new byte[0]); return; }
            k.Ask(op, Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(query)), (s, d) => root.Post(() => done(s, d)));
        }

        /// Apaga lá (vai para a lixeira do outro). [done]: nulo se deu certo, senão o motivo.
        public void Delete(List<string> paths, Action<string> done)
        {
            Ask(5, new Dictionary<string, object> { { "p", paths.ToArray() } }, (s, d) =>
            {
                Reply r = null;
                if (s == 0) try { r = new JavaScriptSerializer().Deserialize<Reply>(Encoding.UTF8.GetString(d)); } catch (Exception) { }
                done(r == null ? Why(s) : r.f != null && r.f.Count > 0 ? "Não consegui apagar tudo." : null);
            });
        }
        public void Rename(string path, string name, Action<string> done)
        {
            Ask(6, new Dictionary<string, object> { { "p", path }, { "n", name } }, (s, d) => done(s == 0 ? null : Why(s)));
        }
        string Why(int status)
        {
            return status == 3 ? "Sem resposta " + (Computer ? "do " : "de ") + Phone.Name + "." : status == 1 ? "Falta liberar o acesso aos arquivos no outro aparelho."
                : "Não deu certo. Confira se o nome já existe e se o Cometa do outro aparelho está atualizado.";
        }

        class Wanted { public string Path, Dest; public bool Dir; public Action<bool> Done; }
        class Reply { public List<int> f { get; set; } public List<int> v { get; set; } }
        List<Wanted> asked = new List<Wanted>(); int group;
        /// Copia de lá para [dest]. Vários pedidos seguidos viram um envio só.
        public void Pull(string path, bool dir, string dest, Action<bool> done)
        {
            asked.Add(new Wanted { Path = path, Dest = dest, Dir = dir, Done = done });
            if (asked.Count == 1) root.Later(120, Flush);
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
            var k = Link; Link = null; Lost = false; Closed = true;
            if (k != null) ThreadPool.QueueUserWorkItem(_ => k.Close());
            root.Remove(this);
        }
        public bool CanReconnect { get { return Lost && Last != null; } }
        public void Reconnect(Action<string> say) { if (CanReconnect) root.Reach(Last, new List<string>(), say, ok => { }); }

        public List<string> ConnectedInfo()
        {
            var ip = Link != null ? Link.Address : ""; Nearby d;
            if (!root.Seen.TryGetValue(B.Hex(Phone.Id), out d)) d = new Nearby { Id = Phone.Id, Name = Phone.Name, Kind = PhoneKind, Hosts = new List<string>() };
            var copy = new Nearby { Id = d.Id, Name = Phone.Name, Kind = d.Kind, System = d.System, Version = d.Version, Hosts = ip.Length > 0 ? new List<string> { ip } : d.Hosts };
            var l = root.Info(copy);
            l.Add(Link != null ? "Situação: conectado" : "Situação: desconectado");
            return l;
        }
        public void ShowReceived() { root.ShowReceived(); }
    }
}
