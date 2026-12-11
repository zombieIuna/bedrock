// Everything Bedrock keeps on disk is sealed with one random 256-bit vault key (AES-256-GCM).
// The vault key itself is wrapped by:
//   - Windows (DPAPI, your account): Bedrock opens without a prompt, or
//   - an app password (Argon2id): Bedrock asks on start; any other program running as you can't
//     just ask Windows for the key.
// While locked, the key and all decrypted data are dropped from memory.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;

namespace Bedrock;

public static class Vault {
    static readonly string KeyPath = Path.Combine(Store.Dir, "vault.json");
    static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("Bedrock.vault.v1");
    static byte[] key;
    static JsonObject file;
    public static bool Unlocked => key != null;
    public static bool HasPassword => file?["pw"] is JsonObject;
    public static bool HasWindows => file?["dpapi"] != null;
    public static event Action Locked;

    /// Opens the vault through Windows if allowed; creates a new vault on first run. Returns true if unlocked.
    public static bool Init() {
        Directory.CreateDirectory(Store.Dir);
        if (File.Exists(KeyPath)) file = JsonNode.Parse(File.ReadAllText(KeyPath)) as JsonObject;
        if (file == null) {
            key = RandomNumberGenerator.GetBytes(32);
            file = new JsonObject { ["v"] = 1, ["created"] = DateTime.Now.ToString("s") };
            WrapWindows();
            Save();
            return true;
        }
        if (HasWindows) {
            try { key = ProtectedData.Unprotect(Convert.FromBase64String((string)file["dpapi"]), DpapiEntropy, DataProtectionScope.CurrentUser); return true; }
            catch { key = null; }
        }
        return false;
    }

    static void Save() { Store.AtomicWrite(KeyPath, Encoding.UTF8.GetBytes(file.ToJsonString())); }
    static void WrapWindows() => file["dpapi"] = Convert.ToBase64String(ProtectedData.Protect(key, DpapiEntropy, DataProtectionScope.CurrentUser));

    static byte[] PwKey(string pw, byte[] salt, int mKiB, int t, int p) {
        var prm = new Argon2Parameters.Builder(Argon2Parameters.Argon2id).WithVersion(Argon2Parameters.Version13)
            .WithSalt(salt).WithIterations(t).WithMemoryAsKB(mKiB).WithParallelism(p).Build();
        var g = new Argon2BytesGenerator(); g.Init(prm);
        var o = new byte[32]; var pwb = Encoding.UTF8.GetBytes(pw.Normalize(NormalizationForm.FormKC));
        g.GenerateBytes(pwb, o); CryptographicOperations.ZeroMemory(pwb);
        return o;
    }

    public static bool TryUnlock(string pw) {
        if (Unlocked) return true;
        if (file?["pw"] is not JsonObject w) return false;
        var k = PwKey(pw, Convert.FromBase64String((string)w["salt"]), (int)w["m"], (int)w["t"], (int)w["p"]);
        try {
            var ct = Convert.FromBase64String((string)w["ct"]);
            var vk = new byte[32];
            using var g = new AesGcm(k, 16);
            g.Decrypt(Convert.FromBase64String((string)w["nonce"]), ct.AsSpan(0, 32), ct.AsSpan(32, 16), vk);
            key = vk; return true;
        } catch (CryptographicException) { return false; } finally { CryptographicOperations.ZeroMemory(k); }
    }

    /// pw = null removes the password (then Windows must unlock it). keepWindows: also allow Windows to open it.
    public static void SetPassword(string pw, bool keepWindows) {
        if (!Unlocked) throw new BedrockError("Unlock first.");
        if (pw != null) {
            if (pw.Length < 8) throw new BedrockError("Use at least 8 characters.");
            var salt = RandomNumberGenerator.GetBytes(16); int m = 131072, t = 2, p = 4;
            var k = PwKey(pw, salt, m, t, p);
            var nonce = RandomNumberGenerator.GetBytes(12); var ct = new byte[48];
            using (var g = new AesGcm(k, 16)) g.Encrypt(nonce, key, ct.AsSpan(0, 32), ct.AsSpan(32, 16));
            CryptographicOperations.ZeroMemory(k);
            file["pw"] = new JsonObject { ["salt"] = Convert.ToBase64String(salt), ["m"] = m, ["t"] = t, ["p"] = p, ["nonce"] = Convert.ToBase64String(nonce), ["ct"] = Convert.ToBase64String(ct) };
            if (keepWindows) WrapWindows(); else file.Remove("dpapi");
        } else {
            file.Remove("pw"); WrapWindows();
        }
        Save();
    }

    public static void Lock() {
        if (key == null) return;
        CryptographicOperations.ZeroMemory(key); key = null;
        Locked?.Invoke();
    }

    static byte[] K => key ?? throw new BedrockError("LOCKED:Bedrock is locked.");

    // ---------- sealing ----------
    // "BRV1" | nonce 12 | tag 16 | ciphertext ; the AAD names what the blob is, so blobs can't be swapped
    public static byte[] Seal(ReadOnlySpan<byte> plain, string kind) {
        var o = new byte[4 + 12 + 16 + plain.Length];
        "BRV1"u8.CopyTo(o);
        RandomNumberGenerator.Fill(o.AsSpan(4, 12));
        using var g = new AesGcm(K, 16);
        g.Encrypt(o.AsSpan(4, 12), plain, o.AsSpan(32), o.AsSpan(16, 16), Encoding.UTF8.GetBytes(kind));
        return o;
    }
    public static byte[] Open(byte[] blob, string kind) {
        if (blob.Length < 32 || !blob.AsSpan(0, 4).SequenceEqual("BRV1"u8)) throw new BedrockError("Not a Bedrock vault file.");
        var o = new byte[blob.Length - 32];
        using var g = new AesGcm(K, 16);
        g.Decrypt(blob.AsSpan(4, 12), blob.AsSpan(32), blob.AsSpan(16, 16), o, Encoding.UTF8.GetBytes(kind));
        return o;
    }
    public static void WriteJson(string path, JsonNode n, string kind) {
        var b = Encoding.UTF8.GetBytes(n.ToJsonString());
        Store.AtomicWrite(path, Seal(b, kind)); CryptographicOperations.ZeroMemory(b);
    }
    public static JsonNode ReadJson(string path, string kind) {
        if (!File.Exists(path)) return null;
        var b = Open(File.ReadAllBytes(path), kind);
        try { return JsonNode.Parse(Encoding.UTF8.GetString(b)); } finally { CryptographicOperations.ZeroMemory(b); }
    }

    /// password for rclone's own config encryption (derived, never stored)
    public static string RclonePass => Convert.ToHexString(Kdf.Hkdf(K, Encoding.UTF8.GetBytes("bedrock"), "bedrock/rclone-config", 24)).ToLowerInvariant();
}
