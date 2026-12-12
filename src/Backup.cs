// Automatic, encrypted backups of recordings. Each finished recording is locked into a .rock with your chain
// and a random backup password kept in the vault, then sent where there is room: your clouds (via rclone) and/or
// a paired phone that reported more free space. A phone fetches its copies itself over the pinned link and only
// gets the .rock (still encrypted), never the video.
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Bedrock;

public static class Backup {
    public static JsonObject Cfg {
        get {
            var r = Recorder.Cfg;
            if (r["backup"] is not JsonObject c) { c = new JsonObject(); r["backup"] = c; }
            void D(string k, JsonNode v) { if (c[k] == null) c[k] = v; }
            D("on", false); D("copies", 1); D("phones", true); D("keepPc", false); D("remotes", null);
            return c;
        }
    }
    public static bool On => (bool?)Cfg["on"] == true;
    static string Outbox { get { var d = Path.Combine(Store.Dir, "outbox"); Directory.CreateDirectory(d); return d; } }

    /// the password every automatic backup uses (random, never typed; shown in Settings so you can keep a copy)
    public static string Key() {
        var c = Cfg; var k = (string)c["key"];
        if (k == null) { k = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('='); c["key"] = k; Store.SaveSettings(); }
        return k;
    }
    /// Bedrock fills in the password itself when you open one of its own backups
    public static string KeyFor(string rockId) {
        var e = Store.Index.FirstOrDefault(x => (string)x["id"] == rockId);
        return (bool?)e?["meta"]?["autoKey"] == true ? (string)Cfg["key"] : null;
    }

    // ---------- where to put it ----------
    static readonly Dictionary<string, (long? free, DateTime at)> cloudFree = new();
    public static long? CloudFree(string remote) {
        lock (cloudFree) if (cloudFree.TryGetValue(remote, out var v) && DateTime.Now - v.at < TimeSpan.FromMinutes(30)) return v.free;
        long? free = null;
        try { var a = Cloud.About(remote); free = (long?)a["free"] ?? ((long?)a["total"] is long t && (long?)a["used"] is long u ? t - u : null); } catch { }
        lock (cloudFree) cloudFree[remote] = (free, DateTime.Now);
        return free;
    }
    public record Spot(string Kind, string Name, string Id, long? Free);
    /// every place that could take a backup, with its free space (phones: what they last reported)
    public static List<Spot> Spots() {
        var c = Cfg; var only = (c["remotes"] as JsonArray)?.Select(x => (string)x).ToHashSet();
        var list = new List<Spot>();
        foreach (var r in Cloud.Remotes().OfType<JsonObject>()) {
            var n = (string)r["name"]; if (only != null && !only.Contains(n)) continue;
            list.Add(new Spot("remote", n, n, CloudFree(n)));
        }
        if ((bool?)c["phones"] == true)
            foreach (var d in Store.Devices.Where(d => (string)d["kind"] != "pc" && d["free"] != null)) {
                if (DateTime.TryParse((string)d["freeAt"], out var at) && DateTime.Now - at > TimeSpan.FromDays(14)) continue; // not seen in a while
                list.Add(new Spot("device", (string)d["name"], (string)d["id"], (long?)d["free"]));
            }
        return list;
    }
    /// Picks the places with the most room. Phones keep 3 GB for themselves, clouds 5%; places that don't say
    /// how much room they have come after the ones that do.
    public static List<Spot> Plan(long size) {
        int copies = Math.Max(1, (int?)Cfg["copies"] ?? 1);
        var need = size + size / 8 + 2_000_000;
        var ok = Spots().Where(s => s.Free == null || s.Free - (s.Kind == "device" ? 3L << 30 : s.Free / 20) > need)
            .OrderByDescending(s => s.Free.HasValue).ThenByDescending(s => s.Free ?? 0).ToList();
        return copies >= 9 ? ok : ok.Take(copies).ToList(); // 9 = everywhere
    }

    /// for moving a recording off this PC: the cloud with the most room (any connected cloud, not only the ones
    /// picked for automatic backups - it has to come back from somewhere you can always reach)
    public static List<Spot> CloudPlan(long size) {
        var need = size + size / 8 + 2_000_000;
        return Cloud.Remotes().OfType<JsonObject>().Where(r => (string)r["type"] != "alias").Select(r => new Spot("remote", (string)r["name"], (string)r["name"], CloudFree((string)r["name"])))
            .Where(s => s.Free == null || s.Free - s.Free / 20 > need).OrderByDescending(s => s.Free.HasValue).ThenByDescending(s => s.Free ?? 0).Take(1).ToList();
    }

    /// the Encrypt request for one recording, and which phones should fetch it afterwards
    public static (JsonObject req, List<Spot> phones) Request(JsonObject s, bool cloudOnly = false) {
        var file = (string)s["file"];
        if (file == null || !File.Exists(file)) throw new BedrockError("The video isn't there any more.");
        var plan = cloudOnly ? CloudPlan(new FileInfo(file).Length) : Plan(new FileInfo(file).Length);
        if (cloudOnly && plan.Count == 0) throw new BedrockError("No cloud has room for this recording.");
        if (plan.Count == 0) throw new BedrockError("No cloud or phone has room for this recording. Add a cloud, or free up space.");
        var targets = new JsonArray();
        foreach (var p in plan.Where(p => p.Kind == "remote")) targets.Add(new JsonObject { ["kind"] = "remote", ["remote"] = p.Id });
        var phones = plan.Where(p => p.Kind == "device").ToList();
        if (phones.Count > 0) targets.Add(new JsonObject { ["kind"] = "local", ["dir"] = Outbox }); // waits here until the phone has it
        var g = s["game"] as JsonObject;
        // the chain picked for recordings (Settings → Encryption), else the default chain
        var chain = (string)Cfg["chainId"] is string cid && Store.Chains().Any(c => c.Id == cid) ? cid
            : (string)Store.Settings["defaultChain"] is string dc && Store.Chains().Any(c => c.Id == dc) ? dc : Store.Chains().First().Id;
        var name = $"{g?["name"] ?? "Desktop"} {DateTime.Parse((string)s["started"] ?? (string)s["created"]):yyyy-MM-dd HH-mm} {(string)s["title"] ?? s["mode"]}";
        var req = new JsonObject {
            ["chainId"] = chain, ["password"] = Key(), ["sources"] = new JsonArray(file), ["name"] = name + ".mp4",
            ["collection"] = "recordings/" + ((string)g?["name"] ?? "Desktop"), ["targets"] = targets,
            ["meta"] = new JsonObject {
                ["description"] = (string)s["description"], ["plainSha256"] = (string)s["sha256"], ["autoKey"] = true, ["session"] = (string)s["id"],
                ["game"] = new JsonObject { ["title"] = (string)g?["name"] ?? "Desktop", ["mode"] = (string)s["mode"], ["placeId"] = g?["placeId"]?.DeepClone() },
            },
        };
        return (req, phones);
    }
    /// after the .rock is made: note which phones should pick it up
    public static void Assign(string rockId, List<Spot> phones) {
        var e = Store.Index.FirstOrDefault(x => (string)x["id"] == rockId); if (e == null || phones.Count == 0) return;
        var locs = e["locations"] as JsonArray ?? new JsonArray();
        var local = locs.OfType<JsonObject>().FirstOrDefault(l => (string)l["kind"] == "local" && ((string)l["path"] ?? "").StartsWith(Outbox, StringComparison.OrdinalIgnoreCase));
        if (local == null) return;
        foreach (var p in phones) locs.Add(new JsonObject { ["kind"] = "device", ["device"] = p.Id, ["name"] = p.Name, ["state"] = "waiting", ["since"] = DateTime.Now.ToString("s") });
        e["locations"] = locs; Store.Upsert(e);
    }

    // ---------- the phone's side ----------
    /// A phone checks in: how much room it has and which backups it holds. Answers what to fetch and what to
    /// delete (rocks forgotten here).
    public static JsonObject CheckIn(JsonObject dev, JsonObject body) {
        if ((long?)body?["free"] is long free) { dev["free"] = free; dev["freeAt"] = DateTime.Now.ToString("s"); Store.SaveDevices(); }
        var have = (body?["have"] as JsonArray)?.Select(x => (string)x).Where(x => x != null).ToHashSet() ?? new();
        var id = (string)dev["id"];
        var want = new JsonArray(); var known = new HashSet<string>();
        foreach (var e in Store.Index.ToList()) {
            var locs = e["locations"] as JsonArray; if (locs == null) continue;
            var mine = locs.OfType<JsonObject>().FirstOrDefault(l => (string)l["kind"] == "device" && (string)l["device"] == id);
            if (mine == null) continue;
            var rid = (string)e["id"]; known.Add(rid);
            if (have.Contains(rid)) {
                if ((string)mine["state"] != "stored") {
                    mine["state"] = "stored"; mine["stored"] = DateTime.Now.ToString("s");
                    // the phone has it (it checked the hash): the waiting copy on this PC can go, unless you keep one
                    if ((bool?)Cfg["keepPc"] != true) {
                        foreach (var l in locs.OfType<JsonObject>().Where(l => (string)l["kind"] == "local" && ((string)l["path"] ?? "").StartsWith(Outbox, StringComparison.OrdinalIgnoreCase)).ToList()) {
                            bool othersWaiting = locs.OfType<JsonObject>().Any(o => (string)o["kind"] == "device" && (string)o["state"] != "stored");
                            if (othersWaiting) break;
                            try { File.Delete((string)l["path"]); } catch { }
                            locs.Remove(l);
                        }
                    }
                    Store.Upsert(e);
                }
            } else if ((string)mine["state"] == "stored") { mine["state"] = "gone"; Store.Upsert(e); } // deleted on the phone
            else if (OutboxFile(e) != null) want.Add(new JsonObject { ["id"] = rid, ["name"] = (string)e["name"], ["size"] = (long?)e["rockSize"], ["collection"] = (string)e["collection"] });
        }
        return new JsonObject { ["want"] = want, ["drop"] = new JsonArray(have.Where(h => !known.Contains(h)).Select(h => (JsonNode)h).ToArray()) };
    }
    static string OutboxFile(JsonObject e) => (e["locations"] as JsonArray)?.OfType<JsonObject>()
        .Where(l => (string)l["kind"] == "local").Select(l => (string)l["path"])
        .FirstOrDefault(p => p != null && p.StartsWith(Outbox, StringComparison.OrdinalIgnoreCase) && File.Exists(p));
    /// the .rock file a phone may download: only ones assigned to that phone
    public static string FileFor(JsonObject dev, string rockId) {
        var e = Store.Index.FirstOrDefault(x => (string)x["id"] == rockId); if (e == null) return null;
        bool mine = (e["locations"] as JsonArray)?.OfType<JsonObject>().Any(l => (string)l["kind"] == "device" && (string)l["device"] == (string)dev["id"]) == true;
        return mine ? OutboxFile(e) : null;
    }

    public static JsonObject State() {
        var c = (JsonObject)Cfg.DeepClone(); c.Remove("key");
        long waiting = 0; int n = 0;
        try { foreach (var f in Directory.EnumerateFiles(Outbox, "*.rock")) { waiting += new FileInfo(f).Length; n++; } } catch { }
        c["outbox"] = new JsonObject { ["files"] = n, ["bytes"] = waiting };
        c["spots"] = new JsonArray(Spots().Select(s => (JsonNode)new JsonObject { ["kind"] = s.Kind, ["name"] = s.Name, ["id"] = s.Id, ["free"] = s.Free }).ToArray());
        c["phones"] = (bool?)c["phones"] ?? true;
        c["devices"] = new JsonArray(Store.Devices.Where(d => (string)d["kind"] != "pc").Select(d => (JsonNode)new JsonObject { ["name"] = (string)d["name"], ["free"] = d["free"]?.DeepClone(), ["freeAt"] = (string)d["freeAt"] }).ToArray());
        return c;
    }
}
