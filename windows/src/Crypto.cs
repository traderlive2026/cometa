using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Cometa
{
    /// Criptografia do próprio Windows (CNG), acelerada pelo processador.
    static class Cng
    {
        [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)] static extern int BCryptOpenAlgorithmProvider(out IntPtr alg, string id, string impl, int flags);
        [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)] static extern int BCryptSetProperty(IntPtr h, string prop, byte[] val, int n, int flags);
        [DllImport("bcrypt.dll")] static extern int BCryptGenerateKeyPair(IntPtr alg, out IntPtr key, int bits, int flags);
        [DllImport("bcrypt.dll")] static extern int BCryptFinalizeKeyPair(IntPtr key, int flags);
        [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)] static extern int BCryptExportKey(IntPtr key, IntPtr wrap, string type, byte[] output, int n, out int done, int flags);
        [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)] static extern int BCryptImportKeyPair(IntPtr alg, IntPtr wrap, string type, out IntPtr key, byte[] input, int n, int flags);
        [DllImport("bcrypt.dll")] static extern int BCryptSecretAgreement(IntPtr priv, IntPtr pub, out IntPtr secret, int flags);
        [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)] static extern int BCryptDeriveKey(IntPtr secret, string kdf, IntPtr pars, byte[] output, int n, out int done, int flags);
        [DllImport("bcrypt.dll")] static extern int BCryptGenerateSymmetricKey(IntPtr alg, out IntPtr key, IntPtr obj, int objLen, byte[] secret, int n, int flags);
        [DllImport("bcrypt.dll")] public static extern int BCryptDestroyKey(IntPtr key);
        [DllImport("bcrypt.dll")] static extern int BCryptDestroySecret(IntPtr secret);
        [DllImport("bcrypt.dll")] static extern int BCryptEncrypt(IntPtr key, IntPtr input, int n, ref AuthInfo info, IntPtr iv, int ivLen, IntPtr output, int cap, out int done, int flags);
        [DllImport("bcrypt.dll")] static extern int BCryptDecrypt(IntPtr key, IntPtr input, int n, ref AuthInfo info, IntPtr iv, int ivLen, IntPtr output, int cap, out int done, int flags);

        [StructLayout(LayoutKind.Sequential)]
        struct AuthInfo
        {
            public int cbSize, version;
            public IntPtr nonce; public int nonceLen;
            public IntPtr auth; public int authLen;
            public IntPtr tag; public int tagLen;
            public IntPtr mac; public int macLen;
            public int aad; public long data; public int flags;
        }

        static void Ok(int status) { if (status != 0) throw new CryptographicException("CNG 0x" + status.ToString("X8")); }

        static IntPtr ecdh, gcm;
        static readonly object gate = new object();
        static IntPtr Ecdh() { lock (gate) { if (ecdh == IntPtr.Zero) Ok(BCryptOpenAlgorithmProvider(out ecdh, "ECDH_P256", null, 0)); return ecdh; } }
        static IntPtr Gcm()
        {
            lock (gate)
            {
                if (gcm == IntPtr.Zero)
                {
                    IntPtr a; Ok(BCryptOpenAlgorithmProvider(out a, "AES", null, 0));
                    var mode = System.Text.Encoding.Unicode.GetBytes("ChainingModeGCM\0");
                    Ok(BCryptSetProperty(a, "ChainingMode", mode, mode.Length, 0));
                    gcm = a;
                }
                return gcm;
            }
        }

        public sealed class Agreement : IDisposable
        {
            IntPtr key;
            /// Chave pública no formato 04 || X || Y.
            public readonly byte[] Public = new byte[65];
            public Agreement()
            {
                Ok(BCryptGenerateKeyPair(Ecdh(), out key, 256, 0)); Ok(BCryptFinalizeKeyPair(key, 0));
                var blob = new byte[72]; int n; Ok(BCryptExportKey(key, IntPtr.Zero, "ECCPUBLICBLOB", blob, blob.Length, out n, 0));
                Public[0] = 4; Buffer.BlockCopy(blob, 8, Public, 1, 64);
            }
            public byte[] With(byte[] other)
            {
                if (other.Length != 65 || other[0] != 4) throw new CryptographicException("chave");
                var blob = new byte[72];
                blob[0] = (byte)'E'; blob[1] = (byte)'C'; blob[2] = (byte)'K'; blob[3] = (byte)'1'; blob[4] = 32;
                Buffer.BlockCopy(other, 1, blob, 8, 64);
                IntPtr pub, secret; Ok(BCryptImportKeyPair(Ecdh(), IntPtr.Zero, "ECCPUBLICBLOB", out pub, blob, blob.Length, 0));
                try
                {
                    Ok(BCryptSecretAgreement(key, pub, out secret, 0));
                    try
                    {
                        var z = new byte[32]; int n; Ok(BCryptDeriveKey(secret, "TRUNCATE", IntPtr.Zero, z, 32, out n, 0));
                        Array.Reverse(z);   // o Windows entrega ao contrário
                        return z;
                    }
                    finally { BCryptDestroySecret(secret); }
                }
                finally { BCryptDestroyKey(pub); }
            }
            public void Dispose() { if (key != IntPtr.Zero) { BCryptDestroyKey(key); key = IntPtr.Zero; } }
        }

        /// AES-256-GCM de um sentido da conexão; o contador é o número do quadro.
        public sealed class Cipher
        {
            readonly IntPtr key;
            ulong n;
            public Cipher(byte[] secret) { Ok(BCryptGenerateSymmetricKey(Gcm(), out key, IntPtr.Zero, 0, secret, secret.Length, 0)); }
            ~Cipher() { if (key != IntPtr.Zero) BCryptDestroyKey(key); }

            /// Cifra ou decifra no mesmo lugar; a etiqueta de 16 bytes fica logo depois dos dados.
            public void Run(bool encrypt, byte[] buf, int offset, int len)
            {
                var nonce = new byte[12];
                for (int i = 0; i < 8; i++) nonce[4 + i] = (byte)(n >> (56 - 8 * i));
                var hb = GCHandle.Alloc(buf, GCHandleType.Pinned); var hn = GCHandle.Alloc(nonce, GCHandleType.Pinned);
                try
                {
                    var p = hb.AddrOfPinnedObject() + offset;
                    var info = new AuthInfo { cbSize = Marshal.SizeOf(typeof(AuthInfo)), version = 1, nonce = hn.AddrOfPinnedObject(), nonceLen = 12, tag = p + len, tagLen = 16 };
                    int done;
                    Ok(encrypt ? BCryptEncrypt(key, p, len, ref info, IntPtr.Zero, 0, p, len, out done, 0)
                               : BCryptDecrypt(key, p, len, ref info, IntPtr.Zero, 0, p, len, out done, 0));
                    n++;
                }
                finally { hb.Free(); hn.Free(); }
            }
        }
    }
}
