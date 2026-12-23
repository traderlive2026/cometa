using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Cometa
{
    /// Abrir um arquivo do outro aparelho, editar aqui e, a cada vez que salvar, ele volta para lá.
    static class Editing
    {
        class One { public Session Hub; public string Local, Folder; public DateTime Saved; public long Size; public DateTime Seen; }
        static readonly List<One> open = new List<One>();
        static Timer watch;
        /// Programas nunca são executados a partir do outro aparelho.
        static readonly string[] Programs = { ".exe", ".msi", ".scr", ".com", ".pif", ".lnk", ".url", ".jar", ".reg", ".hta", ".cpl", ".msc", ".appx", ".msix", ".application", ".apk" };
        static readonly string[] Scripts = { ".bat", ".cmd", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh" };
        /// Como abrir o arquivo; o teste troca.
        public static Action<string> Launch = path =>
        {
            if (Scripts.Contains(Path.GetExtension(path).ToLowerInvariant())) Process.Start("notepad.exe", "\"" + path + "\"");
            else Process.Start(path);
        };

        public static void Open(Session hub, Entry e, Action<string> complain)
        {
            var name = Cometa.Files.CleanName(e.n);
            if (Programs.Contains(Path.GetExtension(name).ToLowerInvariant())) { complain("Programas não abrem por aqui. Use \"Baixar para Downloads\"."); return; }
            var local = Path.Combine(Path.GetTempPath(), "Cometa-editar", Guid.NewGuid().ToString("N"), name);
            var cut = e.Path.LastIndexOf('/');
            var folder = cut < 0 ? "" : e.Path.Substring(0, cut);
            hub.Pull(e.Path, false, local, ok =>
            {
                if (!ok) return;
                Application.OpenForms.Cast<Form>().First().BeginInvoke((Action)(() =>
                {
                    var f = new FileInfo(local);
                    open.Add(new One { Hub = hub, Local = local, Folder = folder, Saved = f.LastWriteTimeUtc, Size = f.Length, Seen = f.LastWriteTimeUtc });
                    if (watch == null) { watch = new Timer { Interval = 1000 }; watch.Tick += (s, a) => Watch(); }
                    watch.Start();
                    try { Launch(local); }
                    catch (Exception) { complain("O Windows não tem um programa para abrir este arquivo."); }
                }));
            });
        }

        static void Watch()
        {
            foreach (var one in open.ToArray())
            {
                if (one.Hub.Closed) { open.Remove(one); continue; }
                var f = new FileInfo(one.Local);
                if (!f.Exists || one.Hub.Link == null) continue;
                var now = f.LastWriteTimeUtc;
                if (now == one.Saved && f.Length == one.Size) continue;
                // Espera o programa terminar de gravar: a data tem que ficar igual por uma volta.
                if (now != one.Seen) { one.Seen = now; continue; }
                try { using (new FileStream(one.Local, FileMode.Open, FileAccess.Read, FileShare.Read)) { } } catch (IOException) { continue; }
                one.Saved = now; one.Size = f.Length;
                one.Hub.Send(new[] { one.Local }, one.Folder, true);
            }
            if (open.Count == 0) watch.Stop();
        }
    }
}
