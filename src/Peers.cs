// More computers: this PC links to another PC's Bedrock the same way a phone does (pairing link + pinned
// certificate + its own token), then keeps notes in step both ways and can list that PC's recordings.
// Videos stay where they were recorded; only their info and hashes travel.
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Bedrock;

public static class Peers {
    static readonly string P = Path.Combine(Store.Dir, "peers.bin");
    static List<JsonObject> list;
    static List<JsonObject> L => list ??= (Vault.ReadJson(P, "peers") as JsonArray)?.OfType<JsonObject>().Select(x => (JsonObject)x.DeepClone()).ToList() ?? new();
    static void Save() { lock (P) Vault.WriteJson(P, new JsonArray(L.Select(x => (JsonNode)x.DeepClone()).ToArray()), "peers"); }
    public static void Unload() { lock (P) list = null; clients.Clear(); }
    public static Action<JsonObject> Event;
    static readonly Dictionary<string, HttpClient> clients = new();
    static System.Threading.Timer timer;
    static readonly SemaphoreSlim busy = new(1, 1);

    /// only the PC whose certificate fingerprint came in the pairing link is accepted; no proxies
    static HttpClient Client(string fp) {
        lock (clients) {
            if (clients.TryGetValue(fp, out var c)) return c;
            var h = new SocketsHttpHandler { UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(6), PooledConnectionLifetime = TimeSpan.FromMinutes(2) };
            h.SslOptions.RemoteCertificateValidationCallback = (_, cert, _, _) => cert != null && Convert.ToHexString(SHA256.HashData(cert.GetRawCertData())).ToLowerInvariant() == fp;
            return clients[fp] = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(25) };
        }
    }

    public static JsonArray List() {
        lock (P) return new JsonArray(L.Select(p => (JsonNode)new JsonObject {
            ["id"] = (string)p["id"], ["name"] = (string)p["name"], ["paired"] = (string)p["paired"], ["lastSync"] = (string)p["lastSync"],
            ["error"] = (string)p["error"], ["via"] = (string)p["lastHost"],
        }).ToArray());
    }

    public static void Start() {
        timer ??= new System.Threading.Timer(_ => { _ = SyncAll(); }, null, TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(60));
    }
    static DateTime soonAt;
    /// a note changed here: send it within a few seconds
    public static void Soon() {
        if (!Vault.Unlocked || L.Count == 0) return;
        soonAt = DateTime.Now.AddSeconds(3);
        Task.Delay(3200).ContinueWith(_ => { if (DateTime.Now >= soonAt) _ = SyncAll(); });
    }

    // ---------- pairing ----------
    public static async Task<JsonObject> Pair(string link) {
        var d = System.Web.HttpUtility.ParseQueryString(new Uri(link.Trim()).Query)["d"] ?? throw new BedrockError("That isn't a Bedrock pairing link.");
        var b = d.Replace('-', '+').Replace('_', '/'); b += new string('=', (4 - b.Length % 4) % 4);
        var pl = JsonNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(b))) as JsonObject ?? throw new BedrockError("That pairing link is damaged.");
        var fp = ((string)pl["fp"] ?? "").ToLowerInvariant();
        if (fp == Sync.Fingerprint) throw new BedrockError("That's this PC's own link. Open Phone → Pair on the other computer and paste its link here.");
        var hosts = (pl["h"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Select(h => ((string)h["a"], (int)h["p"])).ToList();
        if (hosts.Count == 0) throw new BedrockError("That link has no addresses.");
        var body = new JsonObject { ["code"] = (string)pl["c"], ["device"] = Environment.MachineName, ["kind"] = "pc" };
        var (resp, host) = await Race(fp, hosts, "/api/pair", HttpMethod.Post, body, null) ?? throw new BedrockError($"Can't reach {(string)pl["n"]}. Is Bedrock open there with the pairing code on screen, and are both PCs on the same network (or is its internet route set up)?");
        var j = await resp.Content.ReadFromJsonAsync<JsonObject>();
        if (!resp.IsSuccessStatusCode) throw new BedrockError((string)j?["error"] ?? "The other PC refused the pairing - make a new code there.");
        var peer = new JsonObject {
            ["id"] = Guid.NewGuid().ToString("n")[..12], ["name"] = (string)j["pc"] ?? (string)pl["n"], ["fp"] = fp, ["token"] = (string)j["token"],
            ["hosts"] = new JsonArray(hosts.Select(h => (JsonNode)new JsonObject { ["a"] = h.Item1, ["p"] = h.Item2 }).ToArray()),
            ["lastHost"] = $"{host.Item1}:{host.Item2}", ["paired"] = DateTime.Now.ToString("s"), ["lastPull"] = 0L, ["lastPush"] = 0L,
        };
        lock (P) { L.RemoveAll(x => (string)x["fp"] == fp); L.Add(peer); }
        Save(); Start();
        _ = SyncAll();
        return peer;
    }

    public static async Task Remove(string id) {
        JsonObject p; lock (P) p = L.FirstOrDefault(x => (string)x["id"] == id);
        if (p == null) return;
        try { await Call(p, "/api/unpair", HttpMethod.Post, new JsonObject()); } catch { } // tell the other PC to forget us too
        lock (P) L.Remove(p);
        Save();
    }

    // ---------- network ----------
    /// every address at once; the first that answers through the pinned connection wins (like the phone)
    static async Task<(HttpResponseMessage, (string, int))?> Race(string fp, List<(string, int)> hosts, string path, HttpMethod m, JsonNode body, string token) {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var c = Client(fp);
        var tasks = hosts.Select(async (h, i) => {
            if (i > 0) await Task.Delay(120, cts.Token);
            var host = h.Item1.Contains(':') ? $"[{h.Item1}]" : h.Item1;
            var req = new HttpRequestMessage(m, $"https://{host}:{h.Item2}{path}");
            if (body != null) req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"); // fixed length: the link server doesn't take chunked bodies
            if (token != null) req.Headers.Authorization = new("Bearer", token);
            var r = await c.SendAsync(req, cts.Token);
            return (r, h);
        }).ToList();
        while (tasks.Count > 0) {
            var t = await Task.WhenAny(tasks); tasks.Remove(t);
            if (t.IsCompletedSuccessfully) { cts.Cancel(); return t.Result; }
        }
        return null;
    }
    static List<(string, int)> Hosts(JsonObject p) {
        var hs = (p["hosts"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Select(h => ((string)h["a"], (int)h["p"])).ToList();
        var last = (string)p["lastHost"];
        var i = hs.FindIndex(h => $"{h.Item1}:{h.Item2}" == last); if (i > 0) { var x = hs[i]; hs.RemoveAt(i); hs.Insert(0, x); }
        return hs;
    }
    static async Task<JsonNode> Call(JsonObject p, string path, HttpMethod m = null, JsonNode body = null) {
        var got = await Race((string)p["fp"], Hosts(p), path, m ?? HttpMethod.Get, body, (string)p["token"]) ?? throw new BedrockError($"Can't reach {p["name"]}.");
        var (r, h) = got;
        p["lastHost"] = $"{h.Item1}:{h.Item2}";
        var j = await r.Content.ReadFromJsonAsync<JsonNode>();
        if ((int)r.StatusCode == 423) throw new BedrockError($"Bedrock on {p["name"]} is locked.");
        if ((int)r.StatusCode == 401) throw new BedrockError($"{p["name"]} removed this PC. Link it again.");
        if (!r.IsSuccessStatusCode) throw new BedrockError((string)j?["error"] ?? $"{p["name"]} answered with error {(int)r.StatusCode}.");
        return j;
    }

    // ---------- keeping in step ----------
    public static async Task SyncAll() {
        if (!Vault.Unlocked || !Store.Loaded) return;
        List<JsonObject> ps; lock (P) ps = L.ToList();
        if (ps.Count == 0 || !await busy.WaitAsync(0)) return;
        try {
            foreach (var p in ps) {
                try { await SyncOne(p); p.Remove("error"); }
                catch (Exception e) { p["error"] = e is BedrockError ? e.Message : $"Can't reach {p["name"]}."; }
                p["lastTry"] = DateTime.Now.ToString("s");
            }
            if (Vault.Unlocked) Save();
            Event?.Invoke(new JsonObject { ["type"] = "peers" });
        } finally { busy.Release(); }
    }

    static async Task SyncOne(JsonObject p) {
        var st = await Call(p, "/api/status") as JsonObject;
        if ((string)st?["pc"] is string n) p["name"] = n;
        if (st?["routes"] is JsonArray routes && routes.Count > 0) {
            var hs = routes.OfType<JsonObject>().Select(x => (JsonNode)new JsonObject { ["a"] = (string)x["a"], ["p"] = (int)x["p"] }).ToList();
            var last = (string)p["lastHost"];
            if (last != null && !hs.Any(x => $"{x["a"]}:{x["p"]}" == last)) { var i = last.LastIndexOf(':'); hs.Add(new JsonObject { ["a"] = last[..i], ["p"] = int.Parse(last[(i + 1)..]) }); }
            p["hosts"] = new JsonArray(hs.ToArray());
        }
        // send what changed here
        long lastPush = (long?)p["lastPush"] ?? 0;
        var mine = Store.Notes.Values.Where(x => ((long?)x["updated"] ?? 0) > lastPush).Select(x => (JsonNode)x.DeepClone()).ToArray();
        if (mine.Length > 0) {
            await Call(p, "/api/notes", HttpMethod.Post, new JsonArray(mine));
            p["lastPush"] = mine.Max(x => (long?)x["updated"] ?? 0);
        }
        // take what changed there (newest edit wins)
        var got = await Call(p, $"/api/notes?since={(long?)p["lastPull"] ?? 0}") as JsonObject;
        var r = Sync.MergeNotes(got?["notes"] as JsonArray ?? new JsonArray());
        if (r.saved > 0) Event?.Invoke(new JsonObject { ["type"] = "notes", ["count"] = r.saved, ["from"] = (string)p["name"] });
        p["lastPull"] = (long?)got?["now"] ?? 0;
        p["lastSync"] = DateTime.Now.ToString("s");
    }

    /// recordings on the other computers: info, hashes and a small picture - the videos stay there
    public static async Task<JsonArray> Sessions() {
        List<JsonObject> ps; lock (P) ps = L.ToList();
        var outp = new JsonArray();
        foreach (var p in ps) {
            try {
                var list = await Call(p, "/api/sessions") as JsonArray ?? new JsonArray();
                foreach (var s in list.OfType<JsonObject>()) { var c = (JsonObject)s.DeepClone(); c["pc"] = (string)p["name"]; c["peer"] = (string)p["id"]; outp.Add(c); }
            } catch (Exception e) { outp.Add(new JsonObject { ["pc"] = (string)p["name"], ["error"] = e.Message }); }
        }
        return outp;
    }
    /// copies a recording from a linked PC to this one (streamed, resumable if it breaks off)
    public static async Task Download(string peer, string id, string dest, Action<long, long> progress, CancellationToken ct) {
        JsonObject p; lock (P) p = L.FirstOrDefault(x => (string)x["id"] == peer);
        if (p == null) throw new BedrockError("That computer isn't linked any more.");
        var part = dest + ".part"; Exception last = null;
        for (int attempt = 0; attempt < 4; attempt++) {
            foreach (var (a, port) in Hosts(p)) {
                try {
                    long have = File.Exists(part) ? new FileInfo(part).Length : 0;
                    var host = a.Contains(':') ? $"[{a}]" : a;
                    var req = new HttpRequestMessage(HttpMethod.Get, $"https://{host}:{port}/api/video?id={Uri.EscapeDataString(id)}");
                    req.Headers.Authorization = new("Bearer", (string)p["token"]);
                    if (have > 0) req.Headers.Range = new(have, null);
                    using var r = await Client((string)p["fp"]).SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                    if ((int)r.StatusCode is 410 or 401 or 423) throw new BedrockError((string)(await r.Content.ReadFromJsonAsync<JsonNode>(ct))?["error"] ?? $"{p["name"]} refused ({(int)r.StatusCode}).");
                    r.EnsureSuccessStatusCode();
                    if ((int)r.StatusCode == 200) have = 0; // didn't resume: start over
                    long total = have + (r.Content.Headers.ContentLength ?? 0);
                    using (var src = await r.Content.ReadAsStreamAsync(ct))
                    using (var f = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20)) {
                        var buf = new byte[1 << 20]; int n;
                        while ((n = await src.ReadAsync(buf, ct)) > 0) { await f.WriteAsync(buf.AsMemory(0, n), ct); have += n; progress(have, total); }
                    }
                    if (have < total) throw new IOException("The connection dropped.");
                    File.Move(part, dest, true); p["lastHost"] = $"{a}:{port}";
                    return;
                } catch (BedrockError) { try { File.Delete(part); } catch { } throw; }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { try { File.Delete(part); } catch { } throw; }
                catch (Exception e) { last = e; }
            }
            await Task.Delay(1500, ct);
        }
        try { File.Delete(part); } catch { }
        throw new BedrockError($"Couldn't download from {p["name"]}: {last?.Message}");
    }
    public static async Task<string> Thumb(string peer, string id) {
        JsonObject p; lock (P) p = L.FirstOrDefault(x => (string)x["id"] == peer);
        if (p == null) return null;
        var j = await Call(p, "/api/thumb?id=" + Uri.EscapeDataString(id)) as JsonObject;
        return (string)j?["jpg"] is string b ? "data:image/jpeg;base64," + b : null;
    }
}
