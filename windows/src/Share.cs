using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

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
