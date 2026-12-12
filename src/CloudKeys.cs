// Recovery keys for cloud accounts (MEGA gives you one as a .txt in Downloads). Kept in the vault, sealed like
// everything else, so the plain file can be wiped. rclone can't sign in with a recovery key - it's what lets you
// reset the account's password if you forget it, so Bedrock keeps it safe and shows it when you ask.
using System.Text.Json.Nodes;

namespace Bedrock;

public static class CloudKeys {
    static string PathOf => System.IO.Path.Combine(Store.Dir, "cloudkeys.bin");
    static readonly object gate = new();

    static JsonObject Read() => (Vault.ReadJson(PathOf, "cloudkeys") as JsonObject) ?? new JsonObject();
    static void Write(JsonObject o) => Vault.WriteJson(PathOf, o, "cloudkeys");

    /// which clouds have a key, never the keys themselves
    public static JsonArray List() {
        lock (gate) return new JsonArray(Read().Select(kv => (JsonNode)new JsonObject { ["remote"] = kv.Key, ["added"] = kv.Value?["added"]?.DeepClone(), ["kind"] = kv.Value?["kind"]?.DeepClone() }).ToArray());
    }

    /// recovery-key files in Downloads for this kind of cloud (names only; nothing is read until you pick one)
    public static JsonArray Find(string type) {
        var dl = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var pattern = type == "mega" ? "MEGA-RECOVERYKEY*" : type == "protondrive" ? "proton*recovery*" : "*recovery*key*";
        var arr = new JsonArray();
        try {
            foreach (var f in new DirectoryInfo(dl).EnumerateFiles(pattern).Where(f => f.Length < 4096).OrderByDescending(f => f.LastWriteTime).Take(5))
                arr.Add(new JsonObject { ["path"] = f.FullName, ["name"] = f.Name, ["when"] = f.LastWriteTime.ToString("o") });
        } catch { }
        return arr;
    }

    public static JsonArray Add(string remote, string path, string text, bool wipe) {
        if (string.IsNullOrWhiteSpace(remote)) throw new BedrockError("Pick which cloud it's for.");
        if (path != null) {
            var fi = new FileInfo(path);
            if (!fi.Exists) throw new BedrockError("That file is gone.");
            if (fi.Length > 4096) throw new BedrockError("That's too big to be a recovery key.");
            text = File.ReadAllText(path);
        }
        text = (text ?? "").Trim();
        if (text.Length < 8) throw new BedrockError("Paste the recovery key (or pick its file).");
        if (text.Length > 4000) throw new BedrockError("That's too long to be a recovery key.");
        lock (gate) {
            var o = Read();
            o[remote] = new JsonObject { ["key"] = text, ["added"] = DateTime.Now.ToString("o"), ["kind"] = path != null ? "file" : "pasted" };
            Write(o);
        }
        // only after it's safely sealed: overwrite the plain file, then delete it
        if (wipe && path != null) Store.Wipe(path);
        return List();
    }

    public static string Get(string remote) { lock (gate) return (string)Read()[remote]?["key"] ?? throw new BedrockError("No recovery key saved for " + remote + "."); }

    public static void Forget(string remote) {
        lock (gate) { var o = Read(); if (o.Remove(remote)) Write(o); }
    }
}
