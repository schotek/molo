using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Molo.Backups;

// RFC 7914. .NET has PBKDF2 and AES-GCM but no scrypt, which .molo backups use.
public static class Scrypt {
    public static byte[] Derive(byte[] password, byte[] salt, int n, int r, int p, int length) {
        var b = Rfc2898DeriveBytes.Pbkdf2(password, salt, 1, HashAlgorithmName.SHA256, p * 128 * r);
        var x = new uint[32 * r];
        var y = new uint[32 * r];
        var v = new uint[32 * r * n];
        for (int i = 0; i < p; i++)
            RoMix(b.AsSpan(i * 128 * r, 128 * r), r, n, v, x, y);
        return Rfc2898DeriveBytes.Pbkdf2(password, b, 1, HashAlgorithmName.SHA256, length);
    }

    static void RoMix(Span<byte> block, int r, int n, uint[] v, uint[] x, uint[] y) {
        int words = 32 * r;
        for (int k = 0; k < words; k++)
            x[k] = BinaryPrimitives.ReadUInt32LittleEndian(block[(k * 4)..]);
        for (int i = 0; i < n; i++) {
            Array.Copy(x, 0, v, i * words, words);
            BlockMix(x, y, r);
        }
        for (int i = 0; i < n; i++) {
            int j = (int)(x[(2 * r - 1) * 16] & (uint)(n - 1));
            for (int k = 0; k < words; k++)
                x[k] ^= v[j * words + k];
            BlockMix(x, y, r);
        }
        for (int k = 0; k < words; k++)
            BinaryPrimitives.WriteUInt32LittleEndian(block[(k * 4)..], x[k]);
    }

    static void BlockMix(uint[] b, uint[] y, int r) {
        Span<uint> t = stackalloc uint[16];
        b.AsSpan((2 * r - 1) * 16, 16).CopyTo(t);
        for (int i = 0; i < 2 * r; i++) {
            for (int k = 0; k < 16; k++)
                t[k] ^= b[i * 16 + k];
            Salsa208(t);
            t.CopyTo(y.AsSpan(i * 16, 16));
        }
        for (int i = 0; i < r; i++) {
            Array.Copy(y, 2 * i * 16, b, i * 16, 16);
            Array.Copy(y, (2 * i + 1) * 16, b, (r + i) * 16, 16);
        }
    }

    static uint R(uint a, int b) => (a << b) | (a >> (32 - b));

    static void Salsa208(Span<uint> b) {
        Span<uint> x = stackalloc uint[16];
        b.CopyTo(x);
        for (int i = 0; i < 8; i += 2) {
            x[4] ^= R(x[0] + x[12], 7); x[8] ^= R(x[4] + x[0], 9); x[12] ^= R(x[8] + x[4], 13); x[0] ^= R(x[12] + x[8], 18);
            x[9] ^= R(x[5] + x[1], 7); x[13] ^= R(x[9] + x[5], 9); x[1] ^= R(x[13] + x[9], 13); x[5] ^= R(x[1] + x[13], 18);
            x[14] ^= R(x[10] + x[6], 7); x[2] ^= R(x[14] + x[10], 9); x[6] ^= R(x[2] + x[14], 13); x[10] ^= R(x[6] + x[2], 18);
            x[3] ^= R(x[15] + x[11], 7); x[7] ^= R(x[3] + x[15], 9); x[11] ^= R(x[7] + x[3], 13); x[15] ^= R(x[11] + x[7], 18);
            x[1] ^= R(x[0] + x[3], 7); x[2] ^= R(x[1] + x[0], 9); x[3] ^= R(x[2] + x[1], 13); x[0] ^= R(x[3] + x[2], 18);
            x[6] ^= R(x[5] + x[4], 7); x[7] ^= R(x[6] + x[5], 9); x[4] ^= R(x[7] + x[6], 13); x[5] ^= R(x[4] + x[7], 18);
            x[11] ^= R(x[10] + x[9], 7); x[8] ^= R(x[11] + x[10], 9); x[9] ^= R(x[8] + x[11], 13); x[10] ^= R(x[9] + x[8], 18);
            x[12] ^= R(x[15] + x[14], 7); x[13] ^= R(x[12] + x[15], 9); x[14] ^= R(x[13] + x[12], 13); x[15] ^= R(x[14] + x[13], 18);
        }
        for (int i = 0; i < 16; i++)
            b[i] += x[i];
    }
}
