// Local state. Everything below the vault is sealed (Vault.cs): settings, the index, chains, notes, paired
// phones, the phone link's certificate, and rclone's config (rclone encrypts it with a vault-derived password).
// Only boot.json (theme for the lock screen) and vault.json (the wrapped key) are not encrypted.
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Bedrock;

public static class Store {
    /// test builds only: BEDROCK_PROFILE=x runs a second, separate Bedrock (own data, key, window) to test PC-to-PC
#if DEBUG
    public static readonly string Profile = Environment.GetEnvironmentVariable("BEDROCK_PROFILE") is { Length: > 0 } pf ? "-" + new string(pf.Where(char.IsLetterOrDigit).ToArray()) : "";
#else
    public const string Profile = "";
#endif
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bedrock" + Profile);
    public static readonly string ChainsDir = Path.Combine(Dir, "chains");
    public static readonly string NotesDir = Path.Combine(Dir, "notes");
    static readonly string SettingsPath = Path.Combine(Dir, "settings.bin");
    static readonly string IndexPath = Path.Combine(Dir, "index.bin");
    static readonly string DevicesPath = Path.Combine(Dir, "devices.bin");
    static readonly string BootPath = Path.Combine(Dir, "boot.json");
    public static readonly string RcloneConf = Path.Combine(Dir, "rclone.conf");
    static readonly object gate = new();

    public static JsonObject Settings = new();
    public static List<JsonObject> Index = new();
    public static readonly ConcurrentDictionary<string, Recipe> ChainCache = new();
    public static readonly ConcurrentDictionary<string, JsonObject> Notes = new();
    public static List<JsonObject> Devices = new();
    public static bool Loaded;

    public static JsonObject Boot() {
        try { return JsonNode.Parse(File.ReadAllText(BootPath)) as JsonObject ?? new JsonObject(); } catch { return new JsonObject(); }
    }

    /// after the vault unlocks: read (and migrate) everything
    public static void Load() {
        Directory.CreateDirectory(Dir); Directory.CreateDirectory(ChainsDir); Directory.CreateDirectory(NotesDir);
        Settings = Vault.ReadJson(SettingsPath, "settings") as JsonObject;
        var oldSettings = Path.Combine(Dir, "settings.json");
        if (Settings == null && File.Exists(oldSettings)) { try { Settings = JsonNode.Parse(File.ReadAllText(oldSettings)) as JsonObject; } catch { } }
        Settings ??= new JsonObject();
        Def("theme", "dark");
        Def("tempDir", Path.Combine(Path.GetTempPath(), "Bedrock"));
        Def("replaceOld", false);
        Def("notarize", true);
        Def("tsaUrl", "http://timestamp.digicert.com");
        Def("defaultTargets", new JsonArray());
        Def("learnedPlaces", new JsonObject());
        Def("captureShield", true);
        Def("clearTempOnExit", true);
        Def("lockWithWindows", true);
        Def("autoLockMin", 15);
        Def("notes", new JsonObject());
        Def("sync", new JsonObject { ["enabled"] = false, ["port"] = 47615, ["host"] = "", ["extPort"] = 0 });

        Index = (Vault.ReadJson(IndexPath, "index") as JsonArray)?.Select(n => (JsonObject)n.DeepClone()).ToList() ?? new();
        var oldIndex = Path.Combine(Dir, "index.dat");
        if (File.Exists(oldIndex)) {
            try {
                var raw = ProtectedData.Unprotect(File.ReadAllBytes(oldIndex), Encoding.UTF8.GetBytes("Bedrock.index.v1"), DataProtectionScope.CurrentUser);
                foreach (var e in ((JsonArray)JsonNode.Parse(Encoding.UTF8.GetString(raw))).OfType<JsonObject>())
                    if (!Index.Any(x => (string)x["id"] == (string)e["id"])) Index.Add((JsonObject)e.DeepClone());
                CryptographicOperations.ZeroMemory(raw);
            } catch (Exception ex) { Log("old index unreadable: " + ex.Message); }
        }
        Devices = (Vault.ReadJson(DevicesPath, "devices") as JsonArray)?.Select(n => (JsonObject)n.DeepClone()).ToList() ?? new();

        ChainCache.Clear();
        foreach (var f in Directory.EnumerateFiles(ChainsDir, "*.bin")) {
            try { var r = Recipe.FromJson(Vault.ReadJson(f, "chain").ToJsonString()); ChainCache[r.Id] = r; } catch (Exception ex) { Log("chain unreadable: " + ex.Message); }
        }
        foreach (var f in Directory.EnumerateFiles(ChainsDir, "*.chain")) { // version 1 kept chains in the clear
            try { var r = Recipe.FromJson(File.ReadAllText(f)); SaveChain(r); Wipe(f); } catch (Exception ex) { Log("chain migrate: " + ex.Message); }
        }
        if (ChainCache.IsEmpty) SaveChain(DefaultChain());

        Notes.Clear();
        foreach (var f in Directory.EnumerateFiles(NotesDir, "*.bin")) {
            try { if (Vault.ReadJson(f, "note") is JsonObject n) Notes[(string)n["id"]] = n; } catch (Exception ex) { Log("note unreadable: " + ex.Message); }
        }

        SaveSettings(); SaveIndex();
        if (File.Exists(oldSettings)) Wipe(oldSettings);
        if (File.Exists(oldIndex)) Wipe(oldIndex);
        Loaded = true;
    }

    /// overwrite then delete (best effort on SSDs - wear levelling may keep old blocks; that's why we encrypt)
    public static void Wipe(string path) {
        try { var len = new FileInfo(path).Length; using (var f = new FileStream(path, FileMode.Open, FileAccess.Write)) { f.Write(RandomNumberGenerator.GetBytes((int)Math.Min(len, 1 << 20))); } } catch { }
        try { File.Delete(path); } catch { }
    }

    /// drop everything decrypted from memory
    public static void Unload() {
        Loaded = false;
        lock (gate) { Index = new(); Devices = new(); }
        ChainCache.Clear(); Notes.Clear(); Sessions.Unload(); Peers.Unload();
        var theme = (string)Settings["theme"];
        Settings = new JsonObject { ["theme"] = theme };
    }

    static void Def(string k, JsonNode v) { if (Settings[k] == null) Settings[k] = v; }

    public static void SaveSettings() {
        lock (gate) Vault.WriteJson(SettingsPath, Settings, "settings");
        try { AtomicWrite(BootPath, Encoding.UTF8.GetBytes(new JsonObject { ["theme"] = (string)Settings["theme"] }.ToJsonString())); } catch { }
    }
    public static void SaveIndex() { lock (gate) Vault.WriteJson(IndexPath, new JsonArray(Index.Select(e => (JsonNode)e.DeepClone()).ToArray()), "index"); }
    public static void SaveDevices() { lock (gate) Vault.WriteJson(DevicesPath, new JsonArray(Devices.Select(e => (JsonNode)e.DeepClone()).ToArray()), "devices"); }

    public static void AtomicWrite(string path, byte[] data) {
        File.WriteAllBytes(path + ".tmp", data);
        File.Move(path + ".tmp", path, true);
    }

    public static string TempDir { get { var d = (string)Settings["tempDir"] ?? Path.Combine(Path.GetTempPath(), "Bedrock"); Directory.CreateDirectory(d); return d; } }

    // ---------- chains ----------
    public static Recipe DefaultChain() => new() {
        Name = "Bedrock Russian (default)",
        Notes = "Argon2id stretches the password, then Kuznyechik (GOST R 34.12-2015) encrypts and HMAC-Streebog-512 (GOST R 34.11-2012) seals every chunk.",
        Kdf = new() { new KdfStep { Algo = "argon2id", MemoryMiB = 256, Iterations = 3, Parallelism = 4 } },
        Layers = new() { "kuznyechik" }, Mac = "hmac-streebog512",
    };

    public static IEnumerable<Recipe> Chains() => ChainCache.Values.OrderBy(c => c.Name).Select(c => c.Clone());
    public static Recipe Chain(string id) => ChainCache.TryGetValue(id ?? "", out var r) ? r.Clone() : throw new BedrockError("That chain no longer exists.");
    public static void SaveChain(Recipe r) {
        r.Validate();
        Vault.WriteJson(Path.Combine(ChainsDir, r.Id + ".bin"), JsonNode.Parse(r.ToJson()), "chain");
        ChainCache[r.Id] = r.Clone();
    }
    public static void DeleteChain(string id) { var p = Path.Combine(ChainsDir, id + ".bin"); if (File.Exists(p)) Wipe(p); ChainCache.TryRemove(id, out _); }

    // ---------- notes ----------
    public static JsonObject SaveNote(JsonObject n) {
        var id = (string)n["id"];
        if (string.IsNullOrEmpty(id) || id.Any(c => !char.IsLetterOrDigit(c) && c != '-')) throw new BedrockError("Bad note id.");
        n["updated"] ??= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Vault.WriteJson(Path.Combine(NotesDir, id + ".bin"), n, "note");
        Notes[id] = n;
        return n;
    }
    /// deleted notes keep a tombstone (no text) so a phone that synced it also deletes it
    public static void DeleteNote(string id) {
        var t = new JsonObject { ["id"] = id, ["deleted"] = true, ["updated"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        SaveNote(t);
    }

    // ---------- index ----------
    public static void Upsert(JsonObject e) {
        lock (gate) {
            Index.RemoveAll(x => (string)x["id"] == (string)e["id"]);
            Index.Insert(0, e);
        }
        SaveIndex();
    }
    public static JsonObject Entry(string id) { lock (gate) return Index.FirstOrDefault(x => (string)x["id"] == id); }

    public static void Log(string s) {
        try { File.AppendAllText(Path.Combine(Dir, "bedrock.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {s}\n"); } catch { }
    }

    // ---------- disks ----------
    public static JsonArray Disks() {
        var a = new JsonArray();
        foreach (var d in DriveInfo.GetDrives()) {
            try {
                if (!d.IsReady || d.DriveType is DriveType.CDRom) continue;
                a.Add(new JsonObject { ["name"] = d.Name, ["label"] = d.VolumeLabel, ["type"] = d.DriveType.ToString(), ["free"] = d.AvailableFreeSpace, ["total"] = d.TotalSize });
            } catch { }
        }
        return a;
    }
    public static long FreeOn(string path) {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))).AvailableFreeSpace; } catch { return long.MaxValue; }
    }
}

// ---------- folder packing (size known before writing, so no temp zip) ----------
public static class Pack {
    public sealed record Item(string Full, string Rel, bool Dir, long Size, long Mtime);

    public static List<Item> Collect(IEnumerable<string> sources) {
        var items = new List<Item>();
        foreach (var s in sources) {
            if (File.Exists(s)) { var fi = new FileInfo(s); items.Add(new(fi.FullName, fi.Name, false, fi.Length, new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds())); continue; }
            var root = new DirectoryInfo(s);
            if (!root.Exists) throw new BedrockError("Not found: " + s);
            items.Add(new(root.FullName, root.Name, true, 0, 0));
            foreach (var fs in root.EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })) {
                var rel = root.Name + "/" + Path.GetRelativePath(root.FullName, fs.FullName).Replace('\\', '/');
                if (fs is DirectoryInfo) items.Add(new(fs.FullName, rel, true, 0, 0));
                else if (fs is FileInfo f) items.Add(new(f.FullName, rel, false, f.Length, new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeMilliseconds()));
            }
        }
        return items;
    }

    public static long Size(List<Item> items) => 4 + items.Sum(i => 1 + 2 + Encoding.UTF8.GetByteCount(i.Rel) + (i.Dir ? 0 : 16 + i.Size)) + 1;

    public static void Write(List<Item> items, Stream o) {
        o.Write("BRPK"u8);
        var buf = new byte[1 << 20];
        foreach (var i in items) {
            var name = Encoding.UTF8.GetBytes(i.Rel);
            o.WriteByte((byte)(i.Dir ? 1 : 2));
            o.Write(BitConverter.GetBytes((ushort)name.Length)); o.Write(name);
            if (i.Dir) continue;
            o.Write(BitConverter.GetBytes(i.Size)); o.Write(BitConverter.GetBytes(i.Mtime));
            using var f = new FileStream(i.Full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, FileOptions.SequentialScan);
            long left = i.Size;
            while (left > 0) {
                int n = f.Read(buf, 0, (int)Math.Min(buf.Length, left));
                if (n <= 0) throw new BedrockError("A file shrank while packing: " + i.Rel);
                o.Write(buf, 0, n); left -= n;
            }
        }
        o.WriteByte(0);
    }

    /// Unpacks into dest. Paths are checked so a crafted pack can't write outside dest.
    public static List<string> Read(Stream s, string dest) {
        var made = new List<string>();
        var root = Path.GetFullPath(dest) + Path.DirectorySeparatorChar;
        Span<byte> b4 = stackalloc byte[4]; Fill(s, b4);
        if (!b4.SequenceEqual("BRPK"u8)) throw new BedrockError("Damaged folder pack.");
        var buf = new byte[1 << 20];
        while (true) {
            int t = s.ReadByte();
            if (t == 0) break;
            if (t is not (1 or 2)) throw new BedrockError("Damaged folder pack.");
            var lb = new byte[2]; Fill(s, lb);
            var nb = new byte[BitConverter.ToUInt16(lb)]; Fill(s, nb);
            var rel = Encoding.UTF8.GetString(nb);
            var full = Path.GetFullPath(Path.Combine(dest, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || rel.Contains(':')) throw new BedrockError("Refused an unsafe path in the pack: " + rel);
            if (t == 1) { Directory.CreateDirectory(full); continue; }
            var hb = new byte[16]; Fill(s, hb);
            long size = BitConverter.ToInt64(hb, 0), mt = BitConverter.ToInt64(hb, 8);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            using (var f = new FileStream(full, FileMode.CreateNew, FileAccess.Write)) {
                long left = size;
                while (left > 0) { int n = s.Read(buf, 0, (int)Math.Min(buf.Length, left)); if (n <= 0) throw new BedrockError("Folder pack cut short."); f.Write(buf, 0, n); left -= n; }
            }
            try { File.SetLastWriteTimeUtc(full, DateTimeOffset.FromUnixTimeMilliseconds(mt).UtcDateTime); } catch { }
            made.Add(full);
        }
        return made;
    }
    static void Fill(Stream s, Span<byte> b) { int g = 0; while (g < b.Length) { int n = s.Read(b[g..]); if (n <= 0) throw new BedrockError("Folder pack cut short."); g += n; } }
}

// ---------- streams ----------
/// One encryption pass written to many places at once (local file + several clouds). A target that fails is
/// dropped and reported; the others carry on.
public sealed class FanOut : Stream {
    public sealed class Target { public string Name; public Stream S; public string Error; }
    public readonly List<Target> Targets = new();
    public override void Write(byte[] b, int o, int n) => Write(b.AsSpan(o, n));
    public override void Write(ReadOnlySpan<byte> b) {
        foreach (var t in Targets) {
            if (t.Error != null) continue;
            try { t.S.Write(b); } catch (Exception e) { t.Error = e.Message; }
        }
        if (Targets.All(t => t.Error != null)) throw new BedrockError("Every destination failed: " + string.Join("; ", Targets.Select(t => t.Name + ": " + t.Error)));
    }
    public override void Flush() { foreach (var t in Targets) if (t.Error == null) try { t.S.Flush(); } catch (Exception e) { t.Error = e.Message; } }
    public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException(); public override long Position { get => 0; set { } }
    public override int Read(byte[] b, int o, int n) => throw new NotSupportedException();
    public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
    public override void SetLength(long v) => throw new NotSupportedException();
}

/// Reads through and hashes (SHA-256) everything read - lets us confirm a downloaded .rock matches its id.
public sealed class HashingReader : Stream {
    readonly Stream inner; readonly IncrementalHash h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    public long Count;
    public HashingReader(Stream s) { inner = s; }
    public void Feed(byte[] already) { h.AppendData(already); Count += already.Length; }
    public override int Read(byte[] b, int o, int n) { int r = inner.Read(b, o, n); if (r > 0) { h.AppendData(b, o, r); Count += r; } return r; }
    public override int Read(Span<byte> b) { int r = inner.Read(b); if (r > 0) { h.AppendData(b[..r]); Count += r; } return r; }
    public string Hex() => Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant();
    public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException(); public override long Position { get => Count; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
    public override void SetLength(long v) => throw new NotSupportedException();
    public override void Write(byte[] b, int o, int n) => throw new NotSupportedException();
}

/// Bounded in-memory pipe: decryption writes, the folder unpacker reads on another thread.
public sealed class BlockingPipe : Stream {
    readonly BlockingCollection<byte[]> q = new(8);
    byte[] cur; int pos;
    public volatile bool Aborted; // reader died: stop the writer instead of blocking forever
    public override void Write(byte[] b, int o, int n) {
        if (n <= 0) return;
        var x = b.AsSpan(o, n).ToArray();
        while (!q.TryAdd(x, 200)) if (Aborted) throw new BedrockError("Unpacking stopped.");
    }
    public void Done() => q.CompleteAdding();
    public override int Read(byte[] b, int o, int n) {
        while (cur == null || pos >= cur.Length) {
            if (!q.TryTake(out cur, Timeout.Infinite)) return 0;
            pos = 0;
        }
        int k = Math.Min(n, cur.Length - pos);
        Buffer.BlockCopy(cur, pos, b, o, k); pos += k; return k;
    }
    public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException(); public override long Position { get => 0; set { } }
    public override void Flush() { }
    public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
    public override void SetLength(long v) => throw new NotSupportedException();
}
