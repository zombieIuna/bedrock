// The .rock format and the chain ("recipe") that builds it.
//
//   "ROCK" | ver u8 | flags u8 (1 = detached chain) | saltLen u8 | salt
//   pubLen u32 | public JSON (embedded: KDF steps + what's needed to unlock; detached: "{}")
//   hdrIV 16 | encLen u32 | sealed header (Kuznyechik-CTR) | hdrTag 32 (HMAC-Streebog-512 over everything before it)
//   body: chunks of (ciphertext | tag 32); tag = HMAC(macKey, hdrTag | u64 index | u8 final | ciphertext)
//
// Every layer has its own key from HKDF-Streebog-512, so the cascade is at least as strong as its strongest
// layer. Nothing about the safety depends on the chain staying secret; the key (password/keyfiles/pepper) does.
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Macs;
using Org.BouncyCastle.Crypto.Parameters;

namespace Bedrock;

public sealed class KdfStep {
    public string Algo { get; set; } = "argon2id";     // argon2id | pbkdf2-streebog512 | pbkdf2-sha512 | scrypt
    public int MemoryMiB { get; set; } = 256;            // argon2id
    public int Iterations { get; set; } = 3;             // argon2id passes / pbkdf2 iterations
    public int Parallelism { get; set; } = 4;            // argon2id lanes
    public int LogN { get; set; } = 17;                  // scrypt N = 2^LogN
    public int R { get; set; } = 8;                      // scrypt r
}

public sealed class Recipe {
    public string Format { get; set; } = "bedrock-chain/1";
    public string Id { get; set; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
    public string Name { get; set; } = "Bedrock default";
    public string Notes { get; set; } = "";
    public List<KdfStep> Kdf { get; set; } = new() { new KdfStep() };
    public List<string> Layers { get; set; } = new() { "kuznyechik" };
    public string Mac { get; set; } = "hmac-streebog512";
    public int ChunkKiB { get; set; } = 1024;
    public int SaltBytes { get; set; } = 32;
    public string Padding { get; set; } = "padme";      // none | padme
    public bool Detached { get; set; }                   // KDF settings live only in the .chain file
    public string Pepper { get; set; }                   // base64 32-byte secret; set = the .chain file is needed to unlock
    public bool NeedPassword { get; set; } = true;
    public int NeedKeyfiles { get; set; }

    public static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static Recipe FromJson(string s) => JsonSerializer.Deserialize<Recipe>(s, Json);
    public Recipe Clone() => FromJson(ToJson());

    public void Validate() {
        if (Kdf == null || Kdf.Count == 0) throw new BedrockError("The chain needs at least one key-stretching step.");
        if (Kdf.Count > 6) throw new BedrockError("At most 6 key-stretching steps.");
        foreach (var k in Kdf) {
            switch (k.Algo) {
                case "argon2id":
                    if (k.MemoryMiB < 8 || k.MemoryMiB > 4096) throw new BedrockError("Argon2id memory must be 8-4096 MiB.");
                    if (k.Iterations < 1 || k.Iterations > 64) throw new BedrockError("Argon2id passes must be 1-64.");
                    if (k.Parallelism < 1 || k.Parallelism > 16) throw new BedrockError("Argon2id lanes must be 1-16.");
                    break;
                case "pbkdf2-streebog512": case "pbkdf2-sha512":
                    if (k.Iterations < 1000 || k.Iterations > 50_000_000) throw new BedrockError("PBKDF2 iterations must be 1,000-50,000,000.");
                    break;
                case "scrypt":
                    if (k.LogN < 10 || k.LogN > 22) throw new BedrockError("scrypt N must be 2^10-2^22.");
                    if (k.R < 1 || k.R > 32) throw new BedrockError("scrypt r must be 1-32.");
                    break;
                default: throw new BedrockError("Unknown key-stretching step: " + k.Algo);
            }
        }
        if (Layers == null || Layers.Count == 0) throw new BedrockError("The chain needs at least one cipher layer.");
        if (Layers.Count > 8) throw new BedrockError("At most 8 cipher layers.");
        foreach (var l in Layers) if (!Ciphers.All.ContainsKey(l)) throw new BedrockError("Unknown cipher: " + l);
        if (!Macs.All.ContainsKey(Mac)) throw new BedrockError("Unknown MAC: " + Mac);
        if (ChunkKiB < 64 || ChunkKiB > 16384) throw new BedrockError("Chunk size must be 64 KiB - 16 MiB.");
        if (SaltBytes < 16 || SaltBytes > 64) throw new BedrockError("Salt must be 16-64 bytes.");
        if (Padding is not ("none" or "padme")) throw new BedrockError("Padding must be none or padme.");
        if (!NeedPassword && NeedKeyfiles == 0 && Pepper == null) throw new BedrockError("Pick at least one key: password, keyfile or a chain secret.");
    }
}

public sealed class BedrockError : Exception { public BedrockError(string m) : base(m) { } }

// ---------------- ciphers (all used in counter mode, 256-bit keys) ----------------
public sealed record CipherInfo(string Id, string Name, string Origin, int BlockBits, int IvBytes, string Note);

public abstract class Layer {
    public abstract void Xor(Span<byte> data, ulong chunk);
}

sealed class BlockCtr : Layer {
    readonly Func<byte[], IBlock> make; readonly byte[] key; readonly byte[] iv; readonly bool mesh; readonly IBlock shared;
    // shared = the block object holds only round keys (our GOST code), so threads can use one copy;
    // BouncyCastle engines keep working state in fields, so they get a fresh copy per chunk
    public BlockCtr(Func<byte[], IBlock> make, byte[] key, byte[] iv, bool mesh, bool threadSafe = true) { this.make = make; this.key = key; this.iv = iv; this.mesh = mesh; if (!mesh && threadSafe) shared = make(key); }
    public override void Xor(Span<byte> data, ulong chunk) {
        var b = shared ?? (mesh ? null : make(key));
        if (mesh) {
            // key meshing for 64-bit blocks: a fresh key per chunk (like GOST's ACPKM), so no key ever sees
            // enough blocks for the 64-bit birthday bound to matter
            var h = new HMac(new Gost3411_2012_256Digest()); h.Init(new KeyParameter(key));
            Span<byte> ix = stackalloc byte[8]; BinaryPrimitives.WriteUInt64BigEndian(ix, chunk);
            h.BlockUpdate("magma-mesh"u8); h.BlockUpdate(ix);
            var k = new byte[32]; h.DoFinal(k, 0); b = make(k); CryptographicOperations.ZeroMemory(k);
        }
        if (b is Kuznyechik kz) { kz.Ctr(data, iv, chunk); return; }
        if (b is Magma mg) { mg.Ctr(data, iv, (uint)chunk); return; }
        int n = b.Size;
        Span<byte> ctr = stackalloc byte[16], ks = stackalloc byte[16];
        ulong blk = 0;
        for (int off = 0; off < data.Length; off += n, blk++) {
            iv.CopyTo(ctr);
            if (n == 16) { Xor64(ctr, 0, chunk); Xor64(ctr, 8, blk); }
            else { Xor32(ctr, 0, (uint)chunk); Xor32(ctr, 4, (uint)blk); }
            b.Encrypt(ctr[..n], ks);
            int m = Math.Min(n, data.Length - off);
            for (int i = 0; i < m; i++) data[off + i] ^= ks[i];
        }
    }
    static void Xor64(Span<byte> s, int o, ulong v) { BinaryPrimitives.WriteUInt64BigEndian(s[o..], BinaryPrimitives.ReadUInt64BigEndian(s[o..]) ^ v); }
    static void Xor32(Span<byte> s, int o, uint v) { BinaryPrimitives.WriteUInt32BigEndian(s[o..], BinaryPrimitives.ReadUInt32BigEndian(s[o..]) ^ v); }
}

// AES through .NET (AES-NI): build the counter blocks, encrypt them in one ECB call, XOR
sealed class AesCtr : Layer {
    readonly ThreadLocal<Aes> aesT; readonly byte[] iv;
    public AesCtr(byte[] key, byte[] iv) { var k = (byte[])key.Clone(); aesT = new ThreadLocal<Aes>(() => { var a = Aes.Create(); a.Key = k; return a; }); this.iv = iv; }
    public override void Xor(Span<byte> data, ulong chunk) {
        var aes = aesT.Value;
        int blocks = (data.Length + 15) / 16;
        var buf = System.Buffers.ArrayPool<byte>.Shared.Rent(blocks * 16);
        try {
            var c = buf.AsSpan(0, blocks * 16);
            for (int i = 0; i < blocks; i++) {
                var s = c.Slice(i * 16, 16); iv.CopyTo(s);
                BinaryPrimitives.WriteUInt64BigEndian(s, BinaryPrimitives.ReadUInt64BigEndian(s) ^ chunk);
                BinaryPrimitives.WriteUInt64BigEndian(s[8..], BinaryPrimitives.ReadUInt64BigEndian(s[8..]) ^ (ulong)i);
            }
            aes.EncryptEcb(c, c, PaddingMode.None);
            for (int i = 0; i < data.Length; i++) data[i] ^= c[i];
        } finally { System.Buffers.ArrayPool<byte>.Shared.Return(buf); }
    }
}

sealed class ChaChaLayer : Layer {
    readonly byte[] key, iv;
    public ChaChaLayer(byte[] key, byte[] iv) { this.key = key; this.iv = iv; }
    public override void Xor(Span<byte> data, ulong chunk) {
        var nonce = (byte[])iv.Clone();
        BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4), BinaryPrimitives.ReadUInt64BigEndian(nonce.AsSpan(4)) ^ chunk);
        var e = new ChaCha7539Engine(); e.Init(true, new ParametersWithIV(new KeyParameter(key), nonce));
        var tmp = System.Buffers.ArrayPool<byte>.Shared.Rent(data.Length);
        try { data.CopyTo(tmp); e.ProcessBytes(tmp, 0, data.Length, tmp, 0); tmp.AsSpan(0, data.Length).CopyTo(data); }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(tmp); }
    }
}

public static class Ciphers {
    public static readonly Dictionary<string, CipherInfo> All = new() {
        ["kuznyechik"] = new("kuznyechik", "Kuznyechik", "Russia · GOST R 34.12-2015", 128, 16, "Current Russian standard. No practical attacks; its S-box has a hidden structure the designers never explained, so some cryptographers pair it with another cipher."),
        ["magma"] = new("magma", "Magma", "Russia · GOST R 34.12-2015 (ex GOST 28147-89)", 64, 8, "Older Russian standard with a 64-bit block. Bedrock re-keys it every chunk (key meshing), which removes the large-file problem; still the weakest choice here."),
        ["aes256"] = new("aes256", "AES-256", "USA · FIPS 197", 128, 16, "The world standard, hardware accelerated on this CPU (AES-NI) - by far the fastest layer."),
        ["serpent"] = new("serpent", "Serpent-256", "UK/Israel/Norway · AES finalist", 128, 16, "Very large safety margin; slower. A classic VeraCrypt cascade partner."),
        ["twofish"] = new("twofish", "Twofish-256", "USA · AES finalist", 128, 16, "Bruce Schneier's AES finalist; no practical attacks."),
        ["camellia"] = new("camellia", "Camellia-256", "Japan · ISO/IEC 18033-3", 128, 16, "Japanese/EU standard, AES-like security."),
        ["chacha20"] = new("chacha20", "ChaCha20", "D. J. Bernstein · RFC 8439", 0, 12, "Stream cipher, a different design family from all the block ciphers - a good hedge in a cascade."),
    };
    public static Layer Make(string id, byte[] key, byte[] iv) => id switch {
        "kuznyechik" => new BlockCtr(k => new Kuznyechik(k), key, iv, false),
        "magma" => new BlockCtr(k => new Magma(k), key, iv, true),
        "aes256" => new AesCtr(key, iv),
        "serpent" => new BlockCtr(k => new BcBlock(new SerpentEngine(), k), key, iv, false, false),
        "twofish" => new BlockCtr(k => new BcBlock(new TwofishEngine(), k), key, iv, false, false),
        "camellia" => new BlockCtr(k => new BcBlock(new CamelliaEngine(), k), key, iv, false, false),
        "chacha20" => new ChaChaLayer(key, iv),
        _ => throw new BedrockError("Unknown cipher " + id)
    };
}

public static class Macs {
    public static readonly Dictionary<string, string> All = new() {
        ["hmac-streebog512"] = "HMAC-Streebog-512 (GOST R 34.11-2012, Russia)",
        ["hmac-streebog256"] = "HMAC-Streebog-256 (GOST R 34.11-2012, Russia)",
        ["hmac-sha512"] = "HMAC-SHA-512",
        ["hmac-sha3-512"] = "HMAC-SHA3-512",
    };
    public static IMac Make(string id, byte[] key) {
        IDigest d = id switch {
            "hmac-streebog512" => new Gost3411_2012_512Digest(),
            "hmac-streebog256" => new Gost3411_2012_256Digest(),
            "hmac-sha512" => new Sha512Digest(),
            "hmac-sha3-512" => new Sha3Digest(512),
            _ => throw new BedrockError("Unknown MAC " + id)
        };
        var m = new HMac(d); m.Init(new KeyParameter(key)); return m;
    }
}

// ---------------- keys ----------------
public sealed class KeyMaterial {
    public string Password = "";
    public List<string> Keyfiles = new();

    public static byte[] HashKeyfile(string path) {
        var fi = new FileInfo(path);
        if (!fi.Exists) throw new BedrockError("Keyfile not found: " + path);
        if (fi.Length == 0) throw new BedrockError("Keyfile is empty: " + fi.Name);
        if (fi.Length > 64L << 20) throw new BedrockError("Keyfiles must be under 64 MiB: " + fi.Name);
        var d = new Gost3411_2012_512Digest();
        using var s = File.OpenRead(path);
        var buf = new byte[1 << 16]; int n;
        while ((n = s.Read(buf, 0, buf.Length)) > 0) d.BlockUpdate(buf, 0, n);
        var o = new byte[64]; d.DoFinal(o, 0); return o;
    }

    // password + keyfiles (order doesn't matter) + the chain's pepper -> one 64-byte input for the KDF chain
    public byte[] Ikm(Recipe r) {
        if (r.NeedPassword && string.IsNullOrEmpty(Password)) throw new BedrockError("This chain needs a password.");
        if (Keyfiles.Count < r.NeedKeyfiles) throw new BedrockError($"This chain needs {r.NeedKeyfiles} keyfile(s).");
        var d = new Gost3411_2012_512Digest();
        d.BlockUpdate("bedrock/ikm/v1"u8);
        var pw = Encoding.UTF8.GetBytes((Password ?? "").Normalize(NormalizationForm.FormKC));
        Span<byte> n = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(n, (uint)pw.Length); d.BlockUpdate(n); d.BlockUpdate(pw);
        CryptographicOperations.ZeroMemory(pw);
        var hs = Keyfiles.Select(HashKeyfile).OrderBy(h => Convert.ToHexString(h)).ToList();
        BinaryPrimitives.WriteUInt32BigEndian(n, (uint)hs.Count); d.BlockUpdate(n);
        foreach (var h in hs) { d.BlockUpdate(h); CryptographicOperations.ZeroMemory(h); }
        var pep = r.Pepper != null ? Convert.FromBase64String(r.Pepper) : Array.Empty<byte>();
        BinaryPrimitives.WriteUInt32BigEndian(n, (uint)pep.Length); d.BlockUpdate(n); d.BlockUpdate(pep);
        var o = new byte[64]; d.DoFinal(o, 0); return o;
    }
}

public static class Kdf {
    public static byte[] Run(Recipe r, byte[] ikm, byte[] fileSalt, Action<int, int> step = null) {
        var x = (byte[])ikm.Clone();
        for (int i = 0; i < r.Kdf.Count; i++) {
            step?.Invoke(i, r.Kdf.Count);
            var salt = Sub(fileSalt, "bedrock/kdf/" + i, 32);
            var k = r.Kdf[i];
            byte[] y;
            switch (k.Algo) {
                case "argon2id": {
                    var p = new Argon2Parameters.Builder(Argon2Parameters.Argon2id).WithVersion(Argon2Parameters.Version13)
                        .WithSalt(salt).WithIterations(k.Iterations).WithMemoryAsKB(k.MemoryMiB * 1024).WithParallelism(k.Parallelism).Build();
                    var g = new Argon2BytesGenerator(); g.Init(p); y = new byte[64]; g.GenerateBytes(x, y);
                    break;
                }
                case "pbkdf2-streebog512": case "pbkdf2-sha512": {
                    IDigest d = k.Algo == "pbkdf2-sha512" ? new Sha512Digest() : new Gost3411_2012_512Digest();
                    var g = new Pkcs5S2ParametersGenerator(d); g.Init(x, salt, k.Iterations);
                    y = ((KeyParameter)g.GenerateDerivedMacParameters(512)).GetKey();
                    break;
                }
                case "scrypt": y = SCrypt.Generate(x, salt, 1 << k.LogN, k.R, 1, 64); break;
                default: throw new BedrockError("Unknown step " + k.Algo);
            }
            CryptographicOperations.ZeroMemory(x); x = y;
        }
        return x;
    }

    public static byte[] Sub(byte[] key, string label, int len) {
        var h = new HMac(new Gost3411_2012_512Digest()); h.Init(new KeyParameter(key));
        var b = Encoding.UTF8.GetBytes(label); h.BlockUpdate(b, 0, b.Length);
        var o = new byte[64]; h.DoFinal(o, 0); return o[..len];
    }

    public static byte[] Hkdf(byte[] master, byte[] salt, string info, int len) {
        var g = new HkdfBytesGenerator(new Gost3411_2012_512Digest());
        g.Init(new HkdfParameters(master, salt, Encoding.UTF8.GetBytes(info)));
        var o = new byte[len]; g.GenerateBytes(o, 0, len); return o;
    }
}

// ---------------- entropy: OS CSPRNG always, mouse/keyboard noise mixed on top ----------------
public static class Entropy {
    static readonly object gate = new();
    static Gost3411_2012_512Digest pool = new();
    public static long Events { get; private set; }
    public static void Add(ReadOnlySpan<byte> data) {
        Span<byte> t = stackalloc byte[8];
        lock (gate) { BinaryPrimitives.WriteInt64LittleEndian(t, System.Diagnostics.Stopwatch.GetTimestamp()); pool.BlockUpdate(t); pool.BlockUpdate(data); Events++; }
    }
    public static byte[] Get(int n) {
        byte[] snap = new byte[64];
        lock (gate) { var c = (Gost3411_2012_512Digest)pool.Copy(); c.DoFinal(snap, 0); pool.BlockUpdate(snap); }
        var os = RandomNumberGenerator.GetBytes(64);
        var o = Kdf.Hkdf(os, snap, "bedrock/entropy", n);
        CryptographicOperations.ZeroMemory(os); CryptographicOperations.ZeroMemory(snap);
        return o;
    }
}

// ---------------- writing / reading ----------------
public sealed class RockResult {
    public string Sha256; public long RockSize; public long PlainSize;
}

public sealed class RockPeek {
    public int Version; public bool Detached; public byte[] Salt; public JsonObject Public;
    public byte[] HdrIv; public byte[] Sealed; public byte[] Tag; public byte[] RawHead; // RawHead = bytes the tag covers
}

public static class Rock {
    public const int Version = 1;

    static long Padme(long l) {
        if (l < 2) return l;
        int e = 63 - System.Numerics.BitOperations.LeadingZeroCount((ulong)l);
        int s = 64 - System.Numerics.BitOperations.LeadingZeroCount((ulong)e);
        int last = e - s;
        if (last <= 0) return l;
        long mask = (1L << last) - 1;
        return (l + mask) & ~mask;
    }

    /// Encrypt `plain` (exactly `size` bytes) into `output`. Single pass, nothing written to disk except `output`.
    public static RockResult Encrypt(Stream plain, long size, Recipe r, KeyMaterial keys, JsonObject meta, Stream output,
                                     Action<string, long, long> progress = null, CancellationToken ct = default) {
        r.Validate();
        var salt = Entropy.Get(r.SaltBytes);
        progress?.Invoke("Stretching the key", 0, size);
        var master = Kdf.Run(r, keys.Ikm(r), salt, (i, n) => progress?.Invoke($"Stretching the key ({i + 1}/{n}: {r.Kdf[i].Algo})", 0, size));
        try {
            int chunk = r.ChunkKiB * 1024;
            long padded = r.Padding == "padme" ? Padme(size) : size;
            var layers = r.Layers.Select((c, i) => new { c, iv = Entropy.Get(Ciphers.All[c].IvBytes), key = Kdf.Hkdf(master, salt, $"bedrock/v1/layer/{i}/{c}", 32) }).ToList();
            var priv = new JsonObject {
                ["layers"] = new JsonArray(layers.Select(l => (JsonNode)new JsonObject { ["c"] = l.c, ["iv"] = Convert.ToBase64String(l.iv) }).ToArray()),
                ["mac"] = r.Mac, ["chunk"] = chunk, ["size"] = size, ["padded"] = padded, ["meta"] = meta ?? new JsonObject(),
            };
            JsonObject pub = r.Detached ? new JsonObject() : new JsonObject {
                ["kdf"] = JsonSerializer.SerializeToNode(r.Kdf, Recipe.Json), ["needPassword"] = r.NeedPassword,
                ["needKeyfiles"] = r.NeedKeyfiles, ["needChain"] = r.Pepper != null,
            };
            // header
            var head = new MemoryStream();
            head.Write("ROCK"u8); head.WriteByte(Version); head.WriteByte((byte)(r.Detached ? 1 : 0));
            head.WriteByte((byte)salt.Length); head.Write(salt);
            var pubB = Encoding.UTF8.GetBytes(pub.ToJsonString()); WriteU32(head, pubB.Length); head.Write(pubB);
            var hdrIv = Entropy.Get(16); head.Write(hdrIv);
            var sealedB = Encoding.UTF8.GetBytes(priv.ToJsonString());
            new BlockCtr(k => new Kuznyechik(k), Kdf.Hkdf(master, salt, "bedrock/v1/header-key", 32), hdrIv, false).Xor(sealedB, 0);
            WriteU32(head, sealedB.Length); head.Write(sealedB);
            var hm = new HMac(new Gost3411_2012_512Digest()); hm.Init(new KeyParameter(Kdf.Hkdf(master, salt, "bedrock/v1/header-mac", 64)));
            var headB = head.ToArray(); hm.BlockUpdate(headB, 0, headB.Length);
            var full = new byte[64]; hm.DoFinal(full, 0); var tag = full[..32];

            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long written = 0;
            void Out(ReadOnlySpan<byte> b) { output.Write(b); sha.AppendData(b); written += b.Length; }
            Out(headB); Out(tag);

            var macKey = Kdf.Hkdf(master, salt, "bedrock/v1/body-mac", 64);
            var made = layers.Select(l => Ciphers.Make(l.c, l.key, l.iv)).ToArray();
            long chunks = Math.Max(1, (padded + chunk - 1) / chunk);
            int par = Math.Max(1, Math.Min(Environment.ProcessorCount, 8));
            var bufs = Enumerable.Range(0, par).Select(_ => new byte[chunk + 32]).ToArray();
            var lens = new int[par];
            long fed = 0, done = 0;
            for (long c0 = 0; c0 < chunks; c0 += par) {
                ct.ThrowIfCancellationRequested();
                int cnt = (int)Math.Min(par, chunks - c0);
                for (int j = 0; j < cnt; j++) {
                    long idx = c0 + j;
                    int len = (int)Math.Min(chunk, padded - idx * chunk);
                    int got = 0;
                    while (got < len && fed < size) {
                        int n = plain.Read(bufs[j], got, (int)Math.Min(len - got, size - fed));
                        if (n <= 0) throw new BedrockError("The source got shorter while it was being encrypted.");
                        got += n; fed += n;
                    }
                    if (got < len) Array.Clear(bufs[j], got, len - got); // padding
                    lens[j] = len;
                }
                Parallel.For(0, cnt, new ParallelOptions { MaxDegreeOfParallelism = par }, j => {
                    ulong idx = (ulong)(c0 + j);
                    var span = bufs[j].AsSpan(0, lens[j]);
                    // layers aren't shared between threads: each Xor call builds its own block state
                    foreach (var l in made) l.Xor(span, idx);
                    Tag(macKey, r.Mac, tag, idx, idx == (ulong)(chunks - 1), span, bufs[j].AsSpan(lens[j], 32));
                });
                for (int j = 0; j < cnt; j++) Out(bufs[j].AsSpan(0, lens[j] + 32));
                done = Math.Min(size, (c0 + cnt) * (long)chunk);
                progress?.Invoke("Encrypting", done, size);
            }
            output.Flush();
            return new RockResult { Sha256 = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant(), RockSize = written, PlainSize = size };
        } finally { CryptographicOperations.ZeroMemory(master); }
    }

    static void Tag(byte[] macKey, string mac, byte[] hdrTag, ulong idx, bool final, ReadOnlySpan<byte> ct, Span<byte> outTag) {
        var m = Macs.Make(mac, macKey);
        m.BlockUpdate(hdrTag);
        Span<byte> t = stackalloc byte[9]; BinaryPrimitives.WriteUInt64BigEndian(t, idx); t[8] = (byte)(final ? 1 : 0);
        m.BlockUpdate(t); m.BlockUpdate(ct);
        var o = new byte[m.GetMacSize()]; m.DoFinal(o, 0);
        o.AsSpan(0, 32).CopyTo(outTag);
    }

    static void WriteU32(Stream s, int v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, (uint)v); s.Write(b); }
    static void ReadExact(Stream s, Span<byte> b) {
        int got = 0;
        while (got < b.Length) { int n = s.Read(b[got..]); if (n <= 0) throw new BedrockError("The .rock file is cut short (truncated)."); got += n; }
    }

    /// Reads the plain part of the header (no key needed).
    public static RockPeek Peek(Stream s) {
        var head = new MemoryStream();
        Span<byte> b4 = stackalloc byte[4];
        ReadExact(s, b4); if (!b4.SequenceEqual("ROCK"u8)) throw new BedrockError("Not a Bedrock .rock file.");
        head.Write(b4);
        var p = new RockPeek();
        Span<byte> b3 = stackalloc byte[3]; ReadExact(s, b3); head.Write(b3);
        p.Version = b3[0]; p.Detached = (b3[1] & 1) != 0;
        if (p.Version != Version) throw new BedrockError($"This .rock is format v{p.Version}; this Bedrock reads v{Version}.");
        p.Salt = new byte[b3[2]]; ReadExact(s, p.Salt); head.Write(p.Salt);
        ReadExact(s, b4); head.Write(b4); int pl = (int)BinaryPrimitives.ReadUInt32BigEndian(b4);
        if (pl > 1 << 20) throw new BedrockError("Damaged header.");
        var pub = new byte[pl]; ReadExact(s, pub); head.Write(pub);
        p.Public = JsonNode.Parse(Encoding.UTF8.GetString(pub)) as JsonObject ?? new JsonObject();
        p.HdrIv = new byte[16]; ReadExact(s, p.HdrIv); head.Write(p.HdrIv);
        ReadExact(s, b4); head.Write(b4); int el = (int)BinaryPrimitives.ReadUInt32BigEndian(b4);
        if (el > 16 << 20) throw new BedrockError("Damaged header.");
        p.Sealed = new byte[el]; ReadExact(s, p.Sealed); head.Write(p.Sealed);
        p.Tag = new byte[32]; ReadExact(s, p.Tag);
        p.RawHead = head.ToArray();
        return p;
    }

    public sealed class Unlocked {
        public JsonObject Header; public JsonObject Meta => Header["meta"] as JsonObject;
        public long Size => (long)Header["size"]; public long Padded => (long)Header["padded"];
        internal byte[] MacKey; internal Layer[] Layers; internal string Mac; internal int Chunk; internal byte[] HdrTag;
    }

    /// Derives the key and checks it against the header tag. Wrong key / wrong chain / tampered header all fail here.
    public static Unlocked Unlock(RockPeek p, Recipe chain, KeyMaterial keys, Action<string> status = null) {
        Recipe r;
        if (p.Detached) {
            if (chain == null) throw new BedrockError("This .rock was made with a detached chain - pick its .chain file.");
            r = chain;
        } else {
            r = chain?.Clone() ?? new Recipe();
            r.Kdf = JsonSerializer.Deserialize<List<KdfStep>>(p.Public["kdf"].ToJsonString(), Recipe.Json);
            r.NeedPassword = (bool?)p.Public["needPassword"] ?? true;
            r.NeedKeyfiles = (int?)p.Public["needKeyfiles"] ?? 0;
            if ((bool?)p.Public["needChain"] == true && chain?.Pepper == null) throw new BedrockError("This .rock needs the .chain file it was made with (it holds a secret).");
            if ((bool?)p.Public["needChain"] != true) r.Pepper = null;
        }
        var master = Kdf.Run(r, keys.Ikm(r), p.Salt, (i, n) => status?.Invoke($"Stretching the key ({i + 1}/{n}: {r.Kdf[i].Algo})"));
        try {
            var hm = new HMac(new Gost3411_2012_512Digest()); hm.Init(new KeyParameter(Kdf.Hkdf(master, p.Salt, "bedrock/v1/header-mac", 64)));
            hm.BlockUpdate(p.RawHead, 0, p.RawHead.Length);
            var full = new byte[64]; hm.DoFinal(full, 0);
            if (!CryptographicOperations.FixedTimeEquals(full.AsSpan(0, 32), p.Tag))
                throw new BedrockError("Wrong password, keyfile or chain - or the file was changed.");
            var sealedB = (byte[])p.Sealed.Clone();
            new BlockCtr(k => new Kuznyechik(k), Kdf.Hkdf(master, p.Salt, "bedrock/v1/header-key", 32), p.HdrIv, false).Xor(sealedB, 0);
            var h = JsonNode.Parse(Encoding.UTF8.GetString(sealedB)) as JsonObject;
            var u = new Unlocked { Header = h, Mac = (string)h["mac"], Chunk = (int)h["chunk"], HdrTag = p.Tag, MacKey = Kdf.Hkdf(master, p.Salt, "bedrock/v1/body-mac", 64) };
            var ls = (JsonArray)h["layers"];
            u.Layers = ls.Select((l, i) => Ciphers.Make((string)l["c"], Kdf.Hkdf(master, p.Salt, $"bedrock/v1/layer/{i}/{(string)l["c"]}", 32), Convert.FromBase64String((string)l["iv"]))).ToArray();
            h["chainInfo"] = new JsonObject { ["layers"] = new JsonArray(ls.Select(l => (JsonNode)(string)l["c"]).ToArray()), ["kdf"] = JsonSerializer.SerializeToNode(r.Kdf, Recipe.Json), ["mac"] = u.Mac };
            return u;
        } finally { CryptographicOperations.ZeroMemory(master); }
    }

    // ---- random access (playing a .rock straight from a cloud) ----
    /// where the body starts in the file
    public static long BodyOffset(RockPeek p) => p.RawHead.Length + 32;
    public static long ChunkCount(Unlocked u) => Math.Max(1, (u.Padded + u.Chunk - 1) / u.Chunk);
    /// bytes of chunk idx in the file (ciphertext + its 32-byte tag)
    public static int StoredLen(Unlocked u, long idx) => (int)Math.Min(u.Chunk, u.Padded - idx * u.Chunk) + 32;
    public static long StoredPos(RockPeek p, Unlocked u, long idx) => BodyOffset(p) + idx * (long)(u.Chunk + 32);
    /// one chunk on its own: checked against its tag (index and "last" flag included, so chunks can't be swapped
    /// or cut off), then decrypted. Returns the plain bytes, padding dropped.
    public static byte[] OpenChunk(Unlocked u, long idx, ReadOnlySpan<byte> stored) {
        int len = stored.Length - 32;
        if (len < 0 || len != StoredLen(u, idx) - 32) throw new BedrockError("A piece of the file is the wrong size.");
        var buf = stored[..len].ToArray();
        Span<byte> t = stackalloc byte[32];
        Tag(u.MacKey, u.Mac, u.HdrTag, (ulong)idx, idx == ChunkCount(u) - 1, buf, t);
        if (!CryptographicOperations.FixedTimeEquals(t, stored.Slice(len, 32))) throw new BedrockError($"Piece {idx + 1} failed its check - the copy in the cloud is damaged or was changed.");
        foreach (var l in u.Layers) l.Xor(buf, (ulong)idx);
        long plainEnd = Math.Min(u.Size, (idx + 1) * (long)u.Chunk) - idx * (long)u.Chunk;
        return plainEnd >= len ? buf : buf[..(int)Math.Max(0, plainEnd)];
    }

    /// Streams the body: every chunk is checked before any of its bytes are written. Padding is dropped.
    public static void Decrypt(Stream s, Unlocked u, Stream output, Action<long, long> progress = null, CancellationToken ct = default) {
        long padded = u.Padded, size = u.Size; int chunk = u.Chunk;
        long chunks = Math.Max(1, (padded + chunk - 1) / chunk);
        int par = Math.Max(1, Math.Min(Environment.ProcessorCount, 8));
        var bufs = Enumerable.Range(0, par).Select(_ => new byte[chunk + 32]).ToArray();
        var lens = new int[par]; var bad = new bool[par];
        long outN = 0;
        for (long c0 = 0; c0 < chunks; c0 += par) {
            ct.ThrowIfCancellationRequested();
            int cnt = (int)Math.Min(par, chunks - c0);
            for (int j = 0; j < cnt; j++) {
                long idx = c0 + j;
                lens[j] = (int)Math.Min(chunk, padded - idx * chunk);
                ReadExact(s, bufs[j].AsSpan(0, lens[j] + 32));
            }
            Parallel.For(0, cnt, new ParallelOptions { MaxDegreeOfParallelism = par }, j => {
                ulong idx = (ulong)(c0 + j);
                var span = bufs[j].AsSpan(0, lens[j]);
                Span<byte> t = stackalloc byte[32];
                Tag(u.MacKey, u.Mac, u.HdrTag, idx, idx == (ulong)(chunks - 1), span, t);
                bad[j] = !CryptographicOperations.FixedTimeEquals(t, bufs[j].AsSpan(lens[j], 32));
                if (!bad[j]) foreach (var l in u.Layers) l.Xor(span, idx);
            });
            for (int j = 0; j < cnt; j++) {
                if (bad[j]) throw new BedrockError($"Chunk {c0 + j + 1} of {chunks} failed its check - the file is damaged or was tampered with. Nothing past it was written.");
                int w = (int)Math.Max(0, Math.Min(lens[j], size - outN));
                if (w > 0) output.Write(bufs[j], 0, w);
                outN += w;
            }
            progress?.Invoke(outN, size);
        }
        if (s.ReadByte() != -1) throw new BedrockError("Extra bytes after the end of the .rock - it was changed.");
        output.Flush();
    }
}
