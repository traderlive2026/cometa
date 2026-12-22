using System;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;

namespace Cometa
{
    /// Só conferência de assinatura Ed25519 (RFC 8032), para as atualizações. Não lida com segredos.
    static class Ed25519
    {
        static readonly BigInteger P = BigInteger.Pow(2, 255) - 19;
        static readonly BigInteger L = BigInteger.Pow(2, 252) + BigInteger.Parse("27742317777372353535851937790883648493");
        static readonly BigInteger D = Mod(-121665 * Inv(121666));
        static readonly BigInteger I = BigInteger.ModPow(2, (P - 1) / 4, P);

        struct Pt { public BigInteger X, Y, Z, T; }

        static BigInteger Mod(BigInteger a) { var r = a % P; return r.Sign < 0 ? r + P : r; }
        static BigInteger Inv(BigInteger a) { return BigInteger.ModPow(a, P - 2, P); }
        static BigInteger Le(byte[] b) { return new BigInteger(b.Concat(new byte[] { 0 }).ToArray()); }

        static Pt Add(Pt a, Pt b)
        {
            var A = Mod((a.Y - a.X) * (b.Y - b.X)); var B_ = Mod((a.Y + a.X) * (b.Y + b.X));
            var C = Mod(2 * D * a.T * b.T); var DD = Mod(2 * a.Z * b.Z);
            var E = B_ - A; var F = DD - C; var G = DD + C; var H = B_ + A;
            return new Pt { X = Mod(E * F), Y = Mod(G * H), Z = Mod(F * G), T = Mod(E * H) };
        }
        static Pt Mul(BigInteger k, Pt p)
        {
            var r = new Pt { X = 0, Y = 1, Z = 1, T = 0 };
            while (k > 0) { if (!k.IsEven) r = Add(r, p); p = Add(p, p); k >>= 1; }
            return r;
        }
        static Pt Decode(byte[] s)
        {
            var copy = (byte[])s.Clone(); int sign = copy[31] >> 7; copy[31] &= 0x7F;
            var y = Le(copy);
            if (y >= P) throw new CryptographicException();
            var xx = Mod((y * y - 1) * Inv(Mod(D * y * y + 1)));
            var x = BigInteger.ModPow(xx, (P + 3) / 8, P);
            if (Mod(x * x - xx) != 0) x = Mod(x * I);
            if (Mod(x * x - xx) != 0 || (x == 0 && sign == 1)) throw new CryptographicException();
            if ((int)(x % 2) != sign) x = P - x;
            return new Pt { X = x, Y = y, Z = 1, T = Mod(x * y) };
        }

        public static bool Verify(byte[] key, byte[] message, byte[] signature)
        {
            if (key.Length != 32 || signature.Length != 64) return false;
            try
            {
                var r = signature.Take(32).ToArray(); var s = Le(signature.Skip(32).ToArray());
                if (s >= L) return false;
                byte[] h; using (var sha = SHA512.Create()) h = sha.ComputeHash(B.Join(r, key, message));
                var basePoint = new byte[32]; for (int i = 0; i < 32; i++) basePoint[i] = 0x66; basePoint[0] = 0x58;
                var a = Mul(s, Decode(basePoint));
                var b = Add(Decode(r), Mul(Le(h) % L, Decode(key)));
                return Mod(a.X * b.Z - b.X * a.Z) == 0 && Mod(a.Y * b.Z - b.Y * a.Z) == 0;
            }
            catch (CryptographicException) { return false; }
        }
    }
}
