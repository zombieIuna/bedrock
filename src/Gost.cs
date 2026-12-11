// GOST R 34.12-2015 block ciphers, written from RFC 7801 (Kuznyechik) and RFC 8891 (Magma) and checked
// against their test vectors in SelfTest. Table-driven: fast, but not constant-time (fine for files at rest
// on your own machine; don't reuse this for a network server where an attacker can time it).
using System.Buffers.Binary;

namespace Bedrock;

public interface IBlock {
    int Size { get; }
    void Encrypt(ReadOnlySpan<byte> input, Span<byte> output);
}

public sealed class Kuznyechik : IBlock {
    static readonly byte[] Pi = {
        252,238,221,17,207,110,49,22,251,196,250,218,35,197,4,77,233,119,240,219,147,46,153,186,23,54,241,187,20,205,95,193,
        249,24,101,90,226,92,239,33,129,28,60,66,139,1,142,79,5,132,2,174,227,106,143,160,6,11,237,152,127,212,211,31,
        235,52,44,81,234,200,72,171,242,42,104,162,253,58,206,204,181,112,14,86,8,12,118,18,191,114,19,71,156,183,93,135,
        21,161,150,41,16,123,154,199,243,145,120,111,157,158,178,177,50,117,25,61,255,53,138,126,109,84,198,128,195,189,13,87,
        223,245,36,169,62,168,67,201,215,121,214,246,124,34,185,3,224,15,236,222,122,148,176,188,220,232,40,80,78,51,10,74,
        167,151,96,115,30,0,98,68,26,184,56,130,100,159,38,65,173,69,70,146,39,94,85,47,140,163,165,125,105,213,149,59,
        7,88,179,64,134,172,29,247,48,55,107,228,136,217,231,137,225,27,131,73,76,63,248,254,141,83,170,144,202,216,133,97,
        32,113,103,164,45,43,9,91,203,155,37,208,190,229,108,82,89,166,116,210,230,244,180,192,209,102,175,194,57,75,99,182 };
    static readonly byte[] Coef = { 148, 32, 133, 16, 194, 192, 1, 251, 1, 192, 194, 16, 133, 32, 148, 1 };
    // LS tables: for byte position p and value v, the 128-bit result of L applied to Pi(v) placed at p
    static readonly ulong[] TLo = new ulong[16 * 256], THi = new ulong[16 * 256];
    static readonly ulong[] TT = new ulong[16 * 256 * 2]; // lo/hi interleaved: one cache line fetch per lookup

    static byte Mul(byte a, byte b) {
        int r = 0, x = a;
        while (b != 0) { if ((b & 1) != 0) r ^= x; x <<= 1; if ((x & 0x100) != 0) x ^= 0x1C3; b >>= 1; }
        return (byte)r;
    }
    // bytes are kept in written order: b[0] = a_15 (most significant)
    static void R(Span<byte> b) {
        byte l = 0;
        for (int i = 0; i < 16; i++) l ^= Mul(Coef[i], b[i]);
        for (int i = 15; i > 0; i--) b[i] = b[i - 1];
        b[0] = l;
    }
    static void L(Span<byte> b) { for (int i = 0; i < 16; i++) R(b); }

    static Kuznyechik() {
        Span<byte> t = stackalloc byte[16];
        for (int p = 0; p < 16; p++)
            for (int v = 0; v < 256; v++) {
                t.Clear(); t[p] = Pi[v]; L(t);
                TLo[p * 256 + v] = BinaryPrimitives.ReadUInt64LittleEndian(t);
                THi[p * 256 + v] = BinaryPrimitives.ReadUInt64LittleEndian(t[8..]);
                TT[(p * 256 + v) * 2] = TLo[p * 256 + v]; TT[(p * 256 + v) * 2 + 1] = THi[p * 256 + v];
            }
    }

    readonly ulong[] kLo = new ulong[10], kHi = new ulong[10];
    public int Size => 16;

    public Kuznyechik(ReadOnlySpan<byte> key) {
        if (key.Length != 32) throw new ArgumentException("Kuznyechik needs a 256-bit key");
        Span<byte> a1 = stackalloc byte[16], a0 = stackalloc byte[16], c = stackalloc byte[16], tmp = stackalloc byte[16];
        key[..16].CopyTo(a1); key[16..].CopyTo(a0);
        Set(0, a1); Set(1, a0);
        for (int j = 0; j < 4; j++) {
            for (int k = 1; k <= 8; k++) {
                c.Clear(); c[15] = (byte)(8 * j + k); L(c);
                for (int i = 0; i < 16; i++) tmp[i] = Pi[a1[i] ^ c[i]];
                L(tmp);
                for (int i = 0; i < 16; i++) tmp[i] ^= a0[i];
                a1.CopyTo(a0); tmp.CopyTo(a1);
            }
            Set(2 * j + 2, a1); Set(2 * j + 3, a0);
        }
        tmp.Clear(); c.Clear();
    }
    void Set(int i, ReadOnlySpan<byte> k) { kLo[i] = BinaryPrimitives.ReadUInt64LittleEndian(k); kHi[i] = BinaryPrimitives.ReadUInt64LittleEndian(k[8..]); }

    // counter mode straight into the data: counter = iv XOR (BE chunk || BE block)
    public unsafe void Ctr(Span<byte> data, ReadOnlySpan<byte> iv, ulong chunk) {
        ulong ivLo = BinaryPrimitives.ReadUInt64LittleEndian(iv) ^ BinaryPrimitives.ReverseEndianness(chunk);
        ulong ivHi = BinaryPrimitives.ReadUInt64LittleEndian(iv[8..]);
        int full = data.Length / 16;
        byte* ks = stackalloc byte[16];
        fixed (ulong* T = TT, KL = kLo, KH = kHi)
        fixed (byte* d0 = data) {
            for (int blk = 0; blk < full + 1; blk++) {
                int rem = data.Length - blk * 16;
                if (rem <= 0) break;
                ulong lo = ivLo, hi = ivHi ^ BinaryPrimitives.ReverseEndianness((ulong)blk);
                for (int r = 0; r < 9; r++) {
                    lo ^= KL[r]; hi ^= KH[r];
                    ulong* e;
                    ulong nl, nh;
                    e = T + ((0 * 256 + (int)(lo & 0xFF)) << 1); nl = e[0]; nh = e[1];
                    e = T + ((1 * 256 + (int)((lo >> 8) & 0xFF)) << 1); nl ^= e[0]; nh ^= e[1];
                    e = T + ((2 * 256 + (int)((lo >> 16) & 0xFF)) << 1); nl ^= e[0]; nh ^= e[1];
                    e = T + ((3 * 256 + (int)((lo >> 24) & 0xFF)) << 1); nl ^= e[0]; nh ^= e[1];
                    e = T + ((4 * 256 + (int)((lo >> 32) & 0xFF)) << 1); nl ^= e[0]; nh ^= e[1];
                    e = T + ((5 * 256 + (int)((lo >> 40) & 0xFF)) << 1); nl ^= e[0]; nh ^= e[1];
                    e = T + ((6 * 256 + (int)((lo >> 48) & 0xFF)) << 1); nl ^= e[0]; nh ^= e[1];
                    e = T + ((7 * 256 + (int)(lo >> 56)) << 1); nl ^= e[0]; nh ^= e[1];
                    e = T + ((8 * 256 + (int)(hi & 0xFF)) << 1); nl ^= e[0]; nh ^= e[1];
                    e = T + ((9 * 256 + (int)((hi >> 8) & 0xFF)) << 1); nl ^= e[0]; nh ^= e[1];
                    e = T + ((10 * 256 + (int)((hi >> 16) & 0xFF)) << 1); nl ^= e[0]; nh ^= e[1];
                    e = T + ((11 * 256 + (int)((hi >> 24) & 0xFF)) << 1); nl ^= e[0]; nh ^= e[1];
                    e = T + ((12 * 256 + (int)((hi >> 32) & 0xFF)) << 1); nl ^= e[0]; nh ^= e[1];
                    e = T + ((13 * 256 + (int)((hi >> 40) & 0xFF)) << 1); nl ^= e[0]; nh ^= e[1];
                    e = T + ((14 * 256 + (int)((hi >> 48) & 0xFF)) << 1); nl ^= e[0]; nh ^= e[1];
                    e = T + ((15 * 256 + (int)(hi >> 56)) << 1); nl ^= e[0]; nh ^= e[1];
                    lo = nl; hi = nh;
                }
                lo ^= KL[9]; hi ^= KH[9];
                byte* d = d0 + blk * 16;
                if (rem >= 16) { *(ulong*)d ^= lo; *(ulong*)(d + 8) ^= hi; }
                else {
                    *(ulong*)ks = lo; *(ulong*)(ks + 8) = hi;
                    for (int i = 0; i < rem; i++) d[i] ^= ks[i];
                }
            }
        }
    }

    public void Encrypt(ReadOnlySpan<byte> input, Span<byte> output) {
        ulong lo = BinaryPrimitives.ReadUInt64LittleEndian(input), hi = BinaryPrimitives.ReadUInt64LittleEndian(input[8..]);
        var TL = TLo; var TH = THi;
        for (int r = 0; r < 9; r++) {
            lo ^= kLo[r]; hi ^= kHi[r];
            ulong nl = 0, nh = 0;
            for (int p = 0; p < 8; p++) {
                int i = p * 256 + (int)((lo >> (8 * p)) & 0xFF);
                nl ^= TL[i]; nh ^= TH[i];
                int j = (p + 8) * 256 + (int)((hi >> (8 * p)) & 0xFF);
                nl ^= TL[j]; nh ^= TH[j];
            }
            lo = nl; hi = nh;
        }
        lo ^= kLo[9]; hi ^= kHi[9];
        BinaryPrimitives.WriteUInt64LittleEndian(output, lo);
        BinaryPrimitives.WriteUInt64LittleEndian(output[8..], hi);
    }
}

public sealed class Magma : IBlock {
    static readonly byte[][] Pi = {
        new byte[] { 12, 4, 6, 2, 10, 5, 11, 9, 14, 8, 13, 7, 0, 3, 15, 1 },
        new byte[] { 6, 8, 2, 3, 9, 10, 5, 12, 1, 14, 4, 7, 11, 13, 0, 15 },
        new byte[] { 11, 3, 5, 8, 2, 15, 10, 13, 14, 1, 7, 4, 12, 9, 6, 0 },
        new byte[] { 12, 8, 2, 1, 13, 4, 15, 6, 7, 0, 10, 5, 3, 14, 9, 11 },
        new byte[] { 7, 15, 5, 10, 8, 1, 6, 13, 0, 9, 3, 14, 11, 4, 2, 12 },
        new byte[] { 5, 13, 15, 6, 9, 2, 12, 10, 11, 7, 8, 1, 4, 3, 14, 0 },
        new byte[] { 8, 14, 2, 5, 6, 9, 1, 12, 15, 4, 11, 0, 13, 10, 3, 7 },
        new byte[] { 1, 7, 14, 13, 0, 5, 8, 3, 4, 15, 10, 6, 9, 12, 11, 2 } };
    // byte j of the 32-bit word -> both nibbles substituted, shifted into place and rotated left by 11
    static readonly uint[] T = new uint[4 * 256];
    static Magma() {
        for (int j = 0; j < 4; j++)
            for (int v = 0; v < 256; v++) {
                uint s = (uint)(Pi[2 * j + 1][v >> 4] << 4 | Pi[2 * j][v & 15]) << (8 * j);
                T[j * 256 + v] = (s << 11) | (s >> 21);
            }
    }
    readonly uint[] k = new uint[32];
    public int Size => 8;
    public Magma(ReadOnlySpan<byte> key) {
        if (key.Length != 32) throw new ArgumentException("Magma needs a 256-bit key");
        for (int i = 0; i < 8; i++) {
            uint w = BinaryPrimitives.ReadUInt32BigEndian(key[(4 * i)..]);
            k[i] = k[i + 8] = k[i + 16] = w; k[31 - i] = w;
        }
    }
    uint G(uint a, uint key) {
        uint x = a + key;
        return T[x & 0xFF] ^ T[256 + ((x >> 8) & 0xFF)] ^ T[512 + ((x >> 16) & 0xFF)] ^ T[768 + (x >> 24)];
    }
    // counter mode: counter = iv XOR (BE u32 chunk || BE u32 block)
    public unsafe void Ctr(Span<byte> data, ReadOnlySpan<byte> iv, uint chunk) {
        uint iv1 = BinaryPrimitives.ReadUInt32BigEndian(iv) ^ chunk, iv0 = BinaryPrimitives.ReadUInt32BigEndian(iv[4..]);
        byte* ks = stackalloc byte[8];
        fixed (uint* Tp = T, K = k)
        fixed (byte* d0 = data) {
            for (int blk = 0; blk * 8 < data.Length; blk++) {
                uint a1 = iv1, a0 = iv0 ^ (uint)blk;
                for (int r = 0; r < 31; r++) {
                    uint x = a0 + K[r];
                    uint t = Tp[x & 0xFF] ^ Tp[256 + ((x >> 8) & 0xFF)] ^ Tp[512 + ((x >> 16) & 0xFF)] ^ Tp[768 + (x >> 24)];
                    t ^= a1; a1 = a0; a0 = t;
                }
                uint y = a0 + K[31];
                uint left = (Tp[y & 0xFF] ^ Tp[256 + ((y >> 8) & 0xFF)] ^ Tp[512 + ((y >> 16) & 0xFF)] ^ Tp[768 + (y >> 24)]) ^ a1;
                byte* d = d0 + blk * 8; int rem = Math.Min(8, data.Length - blk * 8);
                BinaryPrimitives.WriteUInt32BigEndian(new Span<byte>(ks, 4), left);
                BinaryPrimitives.WriteUInt32BigEndian(new Span<byte>(ks + 4, 4), a0);
                if (rem == 8) *(ulong*)d ^= *(ulong*)ks; else for (int i = 0; i < rem; i++) d[i] ^= ks[i];
            }
        }
    }

    public void Encrypt(ReadOnlySpan<byte> input, Span<byte> output) {
        uint a1 = BinaryPrimitives.ReadUInt32BigEndian(input), a0 = BinaryPrimitives.ReadUInt32BigEndian(input[4..]);
        for (int r = 0; r < 31; r++) { uint t = G(a0, k[r]) ^ a1; a1 = a0; a0 = t; }
        uint left = G(a0, k[31]) ^ a1;
        BinaryPrimitives.WriteUInt32BigEndian(output, left);
        BinaryPrimitives.WriteUInt32BigEndian(output[4..], a0);
    }
}

// BouncyCastle engines (Serpent, Twofish, Camellia) behind the same interface
public sealed class BcBlock : IBlock {
    readonly Org.BouncyCastle.Crypto.IBlockCipher e;
    public BcBlock(Org.BouncyCastle.Crypto.IBlockCipher engine, byte[] key) { e = engine; e.Init(true, new Org.BouncyCastle.Crypto.Parameters.KeyParameter(key)); }
    public int Size => e.GetBlockSize();
    public void Encrypt(ReadOnlySpan<byte> input, Span<byte> output) => e.ProcessBlock(input, output);
}
