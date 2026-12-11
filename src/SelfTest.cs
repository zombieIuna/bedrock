using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace Bedrock;

public static class SelfTest {
    static byte[] H(string s) => Convert.FromHexString(s);

    public static string Run(bool bench) {
        var o = new StringBuilder();
        void Check(string name, bool ok) { o.AppendLine((ok ? "PASS " : "FAIL ") + name); Console.Error.WriteLine((ok ? "PASS " : "FAIL ") + name); if (!ok) throw new Exception("self-test failed: " + name); }

        // RFC 7801 section 5.5 / RFC 8891 section A.4
        var kz = new Kuznyechik(H("8899aabbccddeeff0011223344556677fedcba98765432100123456789abcdef"));
        var b = new byte[16]; kz.Encrypt(H("1122334455667700ffeeddccbbaa9988"), b);
        Check("Kuznyechik RFC 7801 vector", Convert.ToHexString(b) == "7F679D90BEBC24305A468D42B9D4EDCD");
        var mg = new Magma(H("ffeeddccbbaa99887766554433221100f0f1f2f3f4f5f6f7f8f9fafbfcfdfeff"));
        var c = new byte[8]; mg.Encrypt(H("fedcba9876543210"), c);
        Check("Magma RFC 8891 vector", Convert.ToHexString(c) == "4EE901E5C2D8CA3D");
        // Streebog-512 of the empty string (GOST R 34.11-2012 known value)
        var sd = new Org.BouncyCastle.Crypto.Digests.Gost3411_2012_256Digest(); var sh = new byte[32];
        var m1 = Encoding.ASCII.GetBytes("012345678901234567890123456789012345678901234567890123456789012");
        sd.BlockUpdate(m1, 0, m1.Length); sd.DoFinal(sh, 0);
        Check("Streebog-256 GOST example 1", Convert.ToHexString(sh) == "9D151EEFD8590B89DAA6BA6CB74AF9275DD051026BB149A452FD84E5E57B5500");

        var rnd = new Random(7);
        foreach (var cipher in Ciphers.All.Keys) {
            foreach (var size in new long[] { 0, 1, 70_000, 300_001 }) {
                var r = new Recipe { Kdf = new() { new KdfStep { Algo = "pbkdf2-streebog512", Iterations = 1000 } }, Layers = new() { cipher }, ChunkKiB = 64, Padding = size % 2 == 0 ? "padme" : "none" };
                RoundTrip(r, size, rnd, o, Check);
            }
        }
        // a cascade with every KDF type, a keyfile, a pepper, a detached chain
        var kf = Path.Combine(Path.GetTempPath(), "bedrock-selftest.key"); File.WriteAllBytes(kf, Entropy.Get(64));
        var big = new Recipe {
            Kdf = new() { new KdfStep { Algo = "argon2id", MemoryMiB = 16, Iterations = 1, Parallelism = 2 }, new KdfStep { Algo = "scrypt", LogN = 10 }, new KdfStep { Algo = "pbkdf2-sha512", Iterations = 1000 } },
            Layers = new() { "kuznyechik", "serpent", "chacha20", "magma", "aes256", "twofish", "camellia" }, Mac = "hmac-sha3-512", ChunkKiB = 64,
            Pepper = Convert.ToBase64String(Entropy.Get(32)), Detached = true, NeedKeyfiles = 1,
        };
        RoundTrip(big, 1_000_003, rnd, o, Check, kf);
        File.Delete(kf);

        if (bench) o.Append(Bench());
        return o.ToString();
    }

    static void RoundTrip(Recipe r, long size, Random rnd, StringBuilder o, Action<string, bool> Check, string keyfile = null) {
        var data = new byte[size]; rnd.NextBytes(data);
        var keys = new KeyMaterial { Password = "correct horse battery staple ✓" };
        if (keyfile != null) keys.Keyfiles.Add(keyfile);
        var rock = new MemoryStream();
        var res = Rock.Encrypt(new MemoryStream(data), size, r, keys, new JsonObject { ["name"] = "t.bin" }, rock);
        var bytes = rock.ToArray();
        string what = $"{string.Join("+", r.Layers)} {size} B pad={r.Padding}";
        Check("rock size reported " + what, res.RockSize == bytes.Length);
        var s = new MemoryStream(bytes);
        var p = Rock.Peek(s);
        var u = Rock.Unlock(p, r.Detached || r.Pepper != null ? r : null, keys);
        var back = new MemoryStream(); Rock.Decrypt(s, u, back);
        Check("round trip " + what, back.ToArray().AsSpan().SequenceEqual(data));
        // wrong password
        try { Rock.Unlock(Rock.Peek(new MemoryStream(bytes)), r.Detached || r.Pepper != null ? r : null, new KeyMaterial { Password = "nope", Keyfiles = keys.Keyfiles }); Check("wrong password rejected " + what, false); }
        catch (BedrockError) { Check("wrong password rejected " + what, true); }
        // flip one bit in the body
        if (size > 0) {
            var t = (byte[])bytes.Clone(); t[^40] ^= 1;
            try { var ts = new MemoryStream(t); var tu = Rock.Unlock(Rock.Peek(ts), r.Detached || r.Pepper != null ? r : null, keys); Rock.Decrypt(ts, tu, new MemoryStream()); Check("tamper detected " + what, false); }
            catch (BedrockError) { Check("tamper detected " + what, true); }
            // cut the file short
            var cut = bytes[..^10]; var cs = new MemoryStream(cut); var cp = Rock.Peek(cs);
            try { Rock.Decrypt(cs, Rock.Unlock(cp, r.Detached || r.Pepper != null ? r : null, keys), new MemoryStream()); Check("truncation detected " + what, false); }
            catch (BedrockError) { Check("truncation detected " + what, true); }
        }
    }

    public static string Bench() {
        var o = new StringBuilder("\nspeed (one core, MB/s):\n");
        var buf = new byte[4 << 20]; new Random(1).NextBytes(buf);
        var key = Entropy.Get(32);
        foreach (var (id, info) in Ciphers.All) {
            var l = Ciphers.Make(id, key, Entropy.Get(info.IvBytes));
            l.Xor(buf.AsSpan(0, 65536), 0);
            var sw = Stopwatch.StartNew(); ulong i = 1; long n = 0;
            while (sw.ElapsedMilliseconds < 600) { l.Xor(buf, i++); n += buf.Length; }
            o.AppendLine($"  {id,-11} {n / 1e6 / sw.Elapsed.TotalSeconds,8:F0}");
        }
        foreach (var m in Macs.All.Keys) {
            var mac = Macs.Make(m, key); var sw = Stopwatch.StartNew(); long n = 0;
            while (sw.ElapsedMilliseconds < 400) { mac.BlockUpdate(buf, 0, buf.Length); n += buf.Length; }
            o.AppendLine($"  {m,-17} {n / 1e6 / sw.Elapsed.TotalSeconds,8:F0}");
        }
        var sw2 = Stopwatch.StartNew();
        Kdf.Run(new Recipe { Kdf = new() { new KdfStep { Algo = "argon2id", MemoryMiB = 64, Iterations = 1, Parallelism = 4 } } }, key, key);
        o.AppendLine($"  argon2id 64 MiB x1: {sw2.ElapsedMilliseconds} ms");
        sw2.Restart();
        Kdf.Run(new Recipe { Kdf = new() { new KdfStep { Algo = "pbkdf2-streebog512", Iterations = 10000 } } }, key, key);
        o.AppendLine($"  pbkdf2-streebog512 10k: {sw2.ElapsedMilliseconds} ms");
        sw2.Restart();
        Kdf.Run(new Recipe { Kdf = new() { new KdfStep { Algo = "scrypt", LogN = 15, R = 8 } } }, key, key);
        o.AppendLine($"  scrypt 2^15: {sw2.ElapsedMilliseconds} ms");
        return o.ToString();
    }
}
