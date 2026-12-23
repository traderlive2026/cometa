using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;
using System.Windows.Forms;

namespace Cometa
{
    [ComImport, Guid("00000121-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDropSource
    {
        [PreserveSig] int QueryContinueDrag([MarshalAs(UnmanagedType.Bool)] bool escape, int keys);
        [PreserveSig] int GiveFeedback(int effect);
    }

    /// Arrastar do celular para uma pasta do Windows: o arquivo só é copiado quando é solto.
    [ClassInterface(ClassInterfaceType.None)]
    class VirtualDrag : System.Runtime.InteropServices.ComTypes.IDataObject, IDropSource
    {
        [DllImport("ole32.dll")] static extern int DoDragDrop(System.Runtime.InteropServices.ComTypes.IDataObject data, IDropSource source, int allowed, out int effect);
        [DllImport("shell32.dll")] static extern int SHCreateStdEnumFmtEtc(uint n, FORMATETC[] formats, out IEnumFORMATETC e);
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] static extern int SHCreateStreamOnFileEx(string file, int mode, int attributes, bool create, IntPtr template, out IntPtr stream);

        public static bool Active;
        /// Quem está sendo arrastado e de onde, para soltar na janelinha de outro aparelho.
        public static Session Source; public static List<Entry> All;
        readonly Session hub; readonly List<Entry> files; readonly string folder;
        public static readonly short Descriptor = (short)DataFormats.GetFormat("FileGroupDescriptorW").Id, Contents = (short)DataFormats.GetFormat("FileContents").Id;
        const int NoFormat = unchecked((int)0x80040064), Failed = unchecked((int)0x80004005);

        public VirtualDrag(Session h, List<Entry> f)
        {
            hub = h; files = f;
            folder = Path.Combine(Path.GetTempPath(), "Cometa-" + Guid.NewGuid().ToString("N"));
        }

        public static void Start(Session hub, List<Entry> all)
        {
            var d = new VirtualDrag(hub, all.FindAll(x => !x.Dir)); int effect;
            Source = hub; All = all;
            Application.OleRequired();
            Active = true;
            try { DoDragDrop(d, d, 1, out effect); } finally { Active = false; }
        }

        public int QueryContinueDrag(bool escape, int keys) { return escape ? 0x00040101 : (keys & 1) == 0 ? 0x00040100 : 0; }
        public int GiveFeedback(int effect) { return 0x00040102; }

        static FORMATETC Format(short id, TYMED t) { return new FORMATETC { cfFormat = id, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = t }; }

        public void GetData(ref FORMATETC f, out STGMEDIUM m)
        {
            m = new STGMEDIUM();
            if (f.cfFormat == Descriptor && (f.tymed & TYMED.TYMED_HGLOBAL) != 0)
            {
                m.tymed = TYMED.TYMED_HGLOBAL; m.unionmember = Describe(); return;
            }
            if (f.cfFormat == Contents && (f.tymed & TYMED.TYMED_ISTREAM) != 0)
            {
                int i = f.lindex < 0 ? 0 : f.lindex;
                if (i >= files.Count) throw new COMException("", NoFormat);
                IntPtr stream;
                if (SHCreateStreamOnFileEx(Fetch(i), 0x40, 0, false, IntPtr.Zero, out stream) != 0) throw new COMException("", Failed);
                m.tymed = TYMED.TYMED_ISTREAM; m.unionmember = stream; return;
            }
            throw new COMException("", NoFormat);
        }

        /// Copia o arquivo do celular agora, mantendo a tela viva enquanto espera.
        string Fetch(int i)
        {
            var path = Path.Combine(folder, i.ToString(), Cometa.Files.CleanName(files[i].n));
            if (File.Exists(path)) return path;
            var done = new ManualResetEventSlim(); bool ok = false;
            hub.PullNow(files[i].Path, path, r => { ok = r; done.Set(); });
            while (!done.Wait(30)) Application.DoEvents();
            if (!ok || !File.Exists(path)) throw new COMException("", Failed);
            return path;
        }

        /// FILEGROUPDESCRIPTORW: a lista com nome e tamanho de cada arquivo.
        IntPtr Describe()
        {
            const int one = 592;
            var p = Marshal.AllocHGlobal(4 + one * files.Count);
            var all = new byte[4 + one * files.Count];
            Buffer.BlockCopy(BitConverter.GetBytes(files.Count), 0, all, 0, 4);
            for (int i = 0; i < files.Count; i++)
            {
                int at = 4 + i * one;
                Buffer.BlockCopy(BitConverter.GetBytes(0x4040u), 0, all, at, 4);   // tem tamanho; mostrar progresso
                Buffer.BlockCopy(BitConverter.GetBytes((uint)(files[i].s >> 32)), 0, all, at + 64, 4);
                Buffer.BlockCopy(BitConverter.GetBytes((uint)files[i].s), 0, all, at + 68, 4);
                var name = Cometa.Files.CleanName(files[i].n); if (name.Length > 259) name = name.Substring(name.Length - 259);
                var bytes = System.Text.Encoding.Unicode.GetBytes(name);
                Buffer.BlockCopy(bytes, 0, all, at + 72, bytes.Length);
            }
            Marshal.Copy(all, 0, p, all.Length);
            return p;
        }

        public int QueryGetData(ref FORMATETC f) { return f.cfFormat == Descriptor || f.cfFormat == Contents ? 0 : NoFormat; }
        public IEnumFORMATETC EnumFormatEtc(DATADIR direction)
        {
            if (direction != DATADIR.DATADIR_GET) throw new NotImplementedException();
            var list = new[] { Format(Descriptor, TYMED.TYMED_HGLOBAL), Format(Contents, TYMED.TYMED_ISTREAM) };
            IEnumFORMATETC e; SHCreateStdEnumFmtEtc((uint)list.Length, list, out e); return e;
        }
        public void GetDataHere(ref FORMATETC format, ref STGMEDIUM medium) { throw new COMException("", NoFormat); }
        public int GetCanonicalFormatEtc(ref FORMATETC input, out FORMATETC output) { output = input; return unchecked((int)0x80004001); }
        public void SetData(ref FORMATETC format, ref STGMEDIUM medium, bool release) { throw new NotImplementedException(); }
        public int DAdvise(ref FORMATETC f, ADVF advf, IAdviseSink sink, out int connection) { connection = 0; return unchecked((int)0x80040003); }
        public void DUnadvise(int connection) { throw new COMException("", unchecked((int)0x80040003)); }
        public int EnumDAdvise(out IEnumSTATDATA e) { e = null; return unchecked((int)0x80040003); }
    }
}
