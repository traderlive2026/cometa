using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.VisualBasic.FileIO;

namespace Cometa
{
    /// O que outro computador autorizado pode ver daqui: só a pasta Downloads, e nada fora dela.
    static class Share
    {
        static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        static bool Hidden(FileSystemInfo f) { return f.Name.StartsWith(".") || (f.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0; }

        /// O caminho vem da rede: cada pedaço precisa ser um nome simples, e atalhos de pasta não são seguidos.
        public static string Resolve(string root, string path)
        {
            var at = root;
            foreach (var part in path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (part.StartsWith(".") || part.EndsWith(".") || part.EndsWith(" ") || part.IndexOfAny(new[] { '\\', ':', '\0' }) >= 0 || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new IOException("caminho inválido");
                at = Path.Combine(at, part);
                if ((File.Exists(at) || Directory.Exists(at)) && (File.GetAttributes(at) & FileAttributes.ReparsePoint) != 0) throw new IOException("atalho");
            }
            return at;
        }

        public static KeyValuePair<int, byte[]> Answer(string root, int op, byte[] body, Action<List<Item>> send)
        {
            try
            {
                var json = new JavaScriptSerializer();
                var q = json.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(body));
                if (op == 1) return Ok(json.Serialize(List(root, (string)q["p"], q.ContainsKey("o") ? Convert.ToInt32(q["o"]) : 0)));
                if (op == 3) return new KeyValuePair<int, byte[]>(0, Thumb(Resolve(root, (string)q["p"]), q.ContainsKey("z") ? Convert.ToInt32(q["z"]) : 96));
                if (op == 5) return Ok(json.Serialize(Delete(root, (System.Collections.IEnumerable)q["p"])));
                if (op == 6) { Rename(root, (string)q["p"], (string)q["n"]); return Ok("{}"); }
                if (op == 4) return Ok(json.Serialize(Pull(root, (System.Collections.IEnumerable)q["i"], send)));
            }
            catch (Exception) { }
            return new KeyValuePair<int, byte[]>(2, new byte[0]);
        }
        static KeyValuePair<int, byte[]> Ok(string s) { return new KeyValuePair<int, byte[]>(0, Encoding.UTF8.GetBytes(s)); }

        static Dictionary<string, object> List(string root, string path, int from)
        {
            var all = new DirectoryInfo(Resolve(root, path)).GetFileSystemInfos().Where(f => !Hidden(f))
                .OrderBy(f => f is DirectoryInfo ? 0 : 1).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            var e = new List<Dictionary<string, object>>(); int size = 0, i = Math.Max(0, from);
            // A resposta tem que caber em uma mensagem.
            for (; i < all.Count && e.Count < 300 && size < 150000; i++)
            {
                var f = all[i]; var file = f as FileInfo;
                var one = new Dictionary<string, object> { { "n", f.Name }, { "t", (long)(f.LastWriteTimeUtc - Epoch).TotalSeconds } };
                if (file == null) one["d"] = 1; else one["s"] = file.Length;
                e.Add(one); size += Encoding.UTF8.GetByteCount(f.Name) + 60;
            }
            return new Dictionary<string, object> { { "e", e }, { "o", i < all.Count ? i : -1 } };
        }

        public static void Recycle(string path)
        {
            if (Directory.Exists(path)) FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            else FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        }
        /// Um item que existe dentro da pasta, nunca a própria pasta.
        static string Item_(string root, string path)
        {
            var at = Resolve(root, path);
            if (at == root || !(File.Exists(at) || Directory.Exists(at))) throw new IOException("não existe");
            return at;
        }
        static Dictionary<string, object> Delete(string root, System.Collections.IEnumerable paths)
        {
            var failed = new List<int>(); int n = 0;
            foreach (string p in paths)
            {
                try { Recycle(Item_(root, p)); } catch (Exception) { failed.Add(n); }
                n++;
            }
            return new Dictionary<string, object> { { "f", failed } };
        }
        static void Rename(string root, string path, string name)
        {
            var from = Item_(root, path);
            if (name.IndexOf('/') >= 0) throw new IOException("nome inválido");
            var to = Resolve(Path.GetDirectoryName(from), name);
            if (to == Path.GetDirectoryName(from)) throw new IOException("nome inválido");
            // Só mudar maiúsculas é permitido; passar por cima de outro, não.
            if (!string.Equals(from, to, StringComparison.OrdinalIgnoreCase) && (File.Exists(to) || Directory.Exists(to))) throw new IOException("já existe");
            if (Directory.Exists(from))
            {
                var step = from + " " + Guid.NewGuid().ToString("N"); Directory.Move(from, step);
                try { Directory.Move(step, to); } catch { Directory.Move(step, from); throw; }
            }
            else File.Move(from, to);
        }

        static byte[] Thumb(string file, int z)
        {
            z = Math.Max(64, Math.Min(z, 512));
            if (new FileInfo(file).Length > 60000000) throw new IOException("grande demais");
            using (var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var img = Image.FromStream(s, false, false))
            {
                if ((long)img.Width * img.Height > 80000000L) throw new IOException("grande demais");
                float k = Math.Min(1f, (float)z / Math.Max(1, Math.Min(img.Width, img.Height)));
                using (var small = new Bitmap(Math.Max(1, (int)(img.Width * k)), Math.Max(1, (int)(img.Height * k))))
                {
                    using (var g = Graphics.FromImage(small)) { g.Clear(Color.Black); g.DrawImage(img, 0, 0, small.Width, small.Height); }
                    using (var m = new MemoryStream()) { small.Save(m, ImageFormat.Jpeg); if (m.Length > 200000) throw new IOException("grande demais"); return m.ToArray(); }
                }
            }
        }

        /// Manda o que o outro puxou. Cada item volta com o número que ele deu.
        static Dictionary<string, object> Pull(string root, System.Collections.IEnumerable wanted, Action<List<Item>> send)
        {
            var items = new List<Item>(); var missing = new List<int>(); var empty = new List<int>();
            foreach (Dictionary<string, object> w in wanted)
            {
                int k = Convert.ToInt32(w["k"]); string at = null;
                try { at = Resolve(root, (string)w["p"]); } catch (IOException) { }
                Func<string, string> tag = n => k > 0 ? Wire.Tagged(k.ToString(), n) : n;
                if (at != null && File.Exists(at)) items.Add(new Item { Name = tag(Path.GetFileName(at)), Path = at, Size = new FileInfo(at).Length });
                else if (at != null && Directory.Exists(at) && at != root)
                {
                    var found = Files.Expand(new[] { at });
                    // Um atalho de arquivo lá dentro não pode levar para fora da pasta, nem os ocultos saem junto.
                    found.RemoveAll(f => f.Name.Contains("/.") || (File.GetAttributes(f.Path) & FileAttributes.ReparsePoint) != 0);
                    foreach (var f in found)
                    {
                        // O nome vem como "pasta/dentro/arquivo"; quem pediu com número já sabe a pasta.
                        var rest = f.Name.Substring(f.Name.IndexOf('/') + 1);
                        f.Name = k > 0 ? Wire.Tagged(k.ToString(), rest) : f.Name;
                        items.Add(f);
                    }
                    if (found.Count == 0) empty.Add(k);
                }
                else missing.Add(k);
            }
            if (items.Count > 0) send(items);
            return new Dictionary<string, object> { { "f", missing }, { "v", empty } };
        }
    }
}
