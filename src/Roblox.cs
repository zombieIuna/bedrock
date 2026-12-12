// Which Roblox game is being played, from the Roblox client's own log: "placeid:1234567890, ... universeid:987654321"
// and the user id from the join line. Only those numbers are read - the join line also holds a login ticket,
// which is never stored. Game name/icon and the username come from Roblox's public (no-login) web API.
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Bedrock;

public static class Roblox {
    static readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(10) };
    static readonly string ThumbDir = Path.Combine(Store.Dir, "thumbs");
    static readonly Regex Join = new(@"placeid:(\d+),.*?universeid:(\d+)", RegexOptions.Compiled);
    static readonly Regex User = new(@"""UserId""(?:%3a|:)(\d+)", RegexOptions.Compiled);
    static JsonObject last; static DateTime lastAt;
    static readonly Regex Udmux = new(@"UDMUX Address = ([0-9.]+)", RegexOptions.Compiled);

    static JsonObject Cache => (Store.Settings["roblox"] as JsonObject) ?? (JsonObject)(Store.Settings["roblox"] = new JsonObject { ["games"] = new JsonObject(), ["users"] = new JsonObject() });

    public static bool IsRunning() { var p = Process.GetProcessesByName("RobloxPlayerBeta"); foreach (var x in p) x.Dispose(); return p.Length > 0; }

    // ---- the log, read incrementally (only new lines), so this is cheap to call every couple of seconds ----
    public sealed record Ev(DateTime At, string Kind, long? Place); // Kind: join | leave
    static readonly object scanLock = new();
    static string logPath; static long logPos;
    static long? place, universe, user;
    static string server; static bool connected; // the server address is only used for the ping meter, never stored
    static readonly List<Ev> events = new();

    static string NewestLog() {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox", "logs");
        return Directory.Exists(dir) ? new DirectoryInfo(dir).EnumerateFiles("*_Player_*_last.log").Where(f => !f.Name.Contains("CrashHandler")).OrderByDescending(f => f.LastWriteTime).FirstOrDefault()?.FullName : null;
    }
    static void Scan() {
        lock (scanLock) {
            try {
                var newest = NewestLog();
                if (newest == null) return;
                if (newest != logPath) {
                    if (logPath != null) ReadNew(); // finish the old log first (Roblox restarted)
                    bool first = logPath == null;
                    logPath = newest; connected = false; server = null;
                    var len = new FileInfo(newest).Length;
                    logPos = first ? Math.Max(0, len - (4 << 20)) : 0;
                }
                ReadNew();
            } catch (Exception e) { Store.Log("roblox log: " + e.Message); }
        }
    }
    static void ReadNew() {
        using var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (fs.Length < logPos) logPos = 0;
        if (fs.Length == logPos) return;
        fs.Seek(logPos, SeekOrigin.Begin);
        var buf = new byte[Math.Min(fs.Length - logPos, 16 << 20)];
        int n = 0; while (n < buf.Length) { int r = fs.Read(buf, n, buf.Length - n); if (r <= 0) break; n += r; }
        int end = Array.LastIndexOf(buf, (byte)'\n', n - 1); if (end < 0) return; // only whole lines
        logPos += end + 1;
        foreach (var line in Encoding.UTF8.GetString(buf, 0, end).Split('\n')) Line(line);
    }
    static DateTime When(string line) =>
        line.Length > 24 && DateTime.TryParse(line[..24], null, System.Globalization.DateTimeStyles.RoundtripKind, out var t) ? t.ToLocalTime() : DateTime.Now;
    static void Line(string line) {
        // only these numbers are taken; the join line also carries a login ticket, which is never kept
        if (line.Contains("GameJoinLoadTime")) {
            var m = Join.Match(line); if (!m.Success) return;
            place = long.Parse(m.Groups[1].Value); universe = long.Parse(m.Groups[2].Value);
            if (!connected) { connected = true; Add(new Ev(When(line), "join", place)); }
        } else if (line.Contains("UDMUX Address")) {
            var m = Udmux.Match(line); if (m.Success) server = m.Groups[1].Value;
            if (!connected) { connected = true; Add(new Ev(When(line), "join", place)); }
        } else if (line.Contains("Client:Disconnect")) {
            if (connected) Add(new Ev(When(line), "leave", place));
            connected = false; server = null;
        } else if (line.Contains("\"UserId\"")) {
            var m = User.Match(line); if (m.Success) user = long.Parse(m.Groups[1].Value);
        }
    }
    static void Add(Ev e) { events.Add(e); if (events.Count > 500) events.RemoveRange(0, 100); }

    /// the game server you're on right now, or null between servers / when Roblox isn't running
    public static string Server() { Scan(); lock (scanLock) return connected ? server : null; }
    /// Roblox was closed (it doesn't always log a disconnect when it exits)
    public static void Closed() { lock (scanLock) { if (connected) Add(new Ev(DateTime.Now, "leave", place)); connected = false; server = null; } }
    /// joins and leaves between two times
    public static List<Ev> Events(DateTime from, DateTime to) { Scan(); lock (scanLock) return events.Where(e => e.At >= from && e.At <= to).ToList(); }

    /// what's being played right now (or was last), cheap to call often
    public static JsonObject Current() {
        if (last != null && (DateTime.Now - lastAt).TotalSeconds < 3) return (JsonObject)last.DeepClone();
        Scan();
        var o = new JsonObject { ["running"] = IsRunning() };
        lock (scanLock) {
            if (place != null) { o["placeId"] = place; o["universeId"] = universe; }
            if (user != null) o["userId"] = user;
            o["inServer"] = connected;
        }
        if (o["universeId"] != null) { var g = GameInfo((long)o["universeId"], (long?)o["placeId"]); if (g != null) foreach (var (k, v) in g) o[k] ??= v?.DeepClone(); }
        if (o["userId"] != null) { var n = UserName((long)o["userId"]); if (n != null) o["username"] = n; }
        last = o; lastAt = DateTime.Now;
        return (JsonObject)o.DeepClone();
    }

    /// by place id (what people usually have), e.g. 1234567890 -> "Sky Tower Obby"
    public static JsonObject ByPlace(long placeId) {
        var u = http.GetFromJsonAsync<JsonObject>($"https://apis.roblox.com/universes/v1/places/{placeId}/universe").GetAwaiter().GetResult();
        var uni = (long?)u?["universeId"] ?? throw new BedrockError("Roblox doesn't know that place id.");
        var g = GameInfo(uni, placeId) ?? throw new BedrockError("Couldn't load that game from Roblox.");
        g["placeId"] = placeId; g["universeId"] = uni;
        return g;
    }

    static readonly Dictionary<long, DateTime> gameFailed = new();
    public static JsonObject GameInfo(long universe, long? place) {
        var games = (JsonObject)Cache["games"];
        if (games[universe.ToString()] is JsonObject hit && File.Exists((string)hit["icon"] ?? "")) { var c = (JsonObject)hit.DeepClone(); if (place != null) c["placeId"] = place; return c; }
        lock (gameFailed) if (gameFailed.TryGetValue(universe, out var when) && DateTime.Now - when < TimeSpan.FromMinutes(5)) return null; // don't ask Roblox again every few seconds
        try {
            var d = http.GetFromJsonAsync<JsonObject>($"https://games.roblox.com/v1/games?universeIds={universe}").GetAwaiter().GetResult()?["data"]?[0];
            if (d == null) return null;
            var full = (string)d["name"] ?? "Roblox";
            var o = new JsonObject {
                ["platform"] = "Roblox", ["fullName"] = full, ["name"] = Clean(full), ["universeId"] = universe, ["rootPlaceId"] = (long?)d["rootPlaceId"],
                ["creator"] = (string)d["creator"]?["name"],
            };
            var t = http.GetFromJsonAsync<JsonObject>($"https://thumbnails.roblox.com/v1/games/icons?universeIds={universe}&returnPolicy=PlaceHolder&size=512x512&format=Png&isCircular=false").GetAwaiter().GetResult();
            var url = (string)t?["data"]?[0]?["imageUrl"];
            if (url != null) {
                Directory.CreateDirectory(ThumbDir);
                var file = Path.Combine(ThumbDir, $"roblox-{universe}.png");
                try { Store.AtomicWrite(file, http.GetByteArrayAsync(url).GetAwaiter().GetResult()); }
                catch (IOException) when (File.Exists(file)) { } // in use: the one we have will do
                o["icon"] = file; o["iconUrl"] = url;
            }
            games[universe.ToString()] = o.DeepClone(); Store.SaveSettings();
            if (place != null) o["placeId"] = place;
            return o;
        } catch (Exception e) { lock (gameFailed) gameFailed[universe] = DateTime.Now; Store.Log("roblox api: " + e.Message); return null; }
    }

    public static string UserName(long id) {
        var users = (JsonObject)Cache["users"];
        if (users[id.ToString()] is JsonNode n) return (string)n;
        try {
            var u = http.GetFromJsonAsync<JsonObject>($"https://users.roblox.com/v1/users/{id}").GetAwaiter().GetResult();
            var name = (string)u?["name"]; if (name == null) return null;
            users[id.ToString()] = name; Store.SaveSettings();
            return name;
        } catch { return null; }
    }

    /// "⭐ [UPDATE] Sky Tower Obby (BETA)" -> "Sky Tower Obby"
    public static string Clean(string s) {
        var t = Regex.Replace(s, @"\[[^\]]*\]|\([^)]*\)|【[^】]*】", " ");
        var sb = new StringBuilder();
        foreach (var r in t.EnumerateRunes()) if (Rune.IsLetterOrDigit(r) || r.Value is ' ' or '-' or '\'' or '!' or '.' or '&' or ':') sb.Append(r.ToString());
        var c = Regex.Replace(sb.ToString(), @"\s+", " ").Trim(' ', '-', ':');
        return c.Length > 0 ? c : s.Trim();
    }
}
