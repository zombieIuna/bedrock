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
    static string server; // the game server you're connected to (only for the ping meter; never stored)
    public static string Server() { Current(); return server; }

    static JsonObject Cache => (Store.Settings["roblox"] as JsonObject) ?? (JsonObject)(Store.Settings["roblox"] = new JsonObject { ["games"] = new JsonObject(), ["users"] = new JsonObject() });

    public static bool IsRunning() { var p = Process.GetProcessesByName("RobloxPlayerBeta"); foreach (var x in p) x.Dispose(); return p.Length > 0; }

    /// what's being played right now (or was last), cheap to call often
    public static JsonObject Current() {
        if (last != null && (DateTime.Now - lastAt).TotalSeconds < 3) return (JsonObject)last.DeepClone();
        var o = new JsonObject { ["running"] = IsRunning() };
        try {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox", "logs");
            var log = Directory.Exists(dir) ? new DirectoryInfo(dir).EnumerateFiles("*_Player_*_last.log").Where(f => !f.Name.Contains("CrashHandler")).OrderByDescending(f => f.LastWriteTime).FirstOrDefault() : null;
            if (log != null) {
                using var fs = new FileStream(log.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length > 4 << 20) fs.Seek(-(4 << 20), SeekOrigin.End);
                var text = new StreamReader(fs).ReadToEnd();
                var m = Join.Matches(text); if (m.Count > 0) { o["placeId"] = long.Parse(m[^1].Groups[1].Value); o["universeId"] = long.Parse(m[^1].Groups[2].Value); }
                var u = User.Matches(text); if (u.Count > 0) o["userId"] = long.Parse(u[^1].Groups[1].Value);
                var sv = Udmux.Matches(text); server = sv.Count > 0 ? sv[^1].Groups[1].Value : null;
                o["logTime"] = log.LastWriteTime.ToString("o");
            }
        } catch (Exception e) { Store.Log("roblox log: " + e.Message); }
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

    public static JsonObject GameInfo(long universe, long? place) {
        var games = (JsonObject)Cache["games"];
        if (games[universe.ToString()] is JsonObject hit && File.Exists((string)hit["icon"] ?? "")) { var c = (JsonObject)hit.DeepClone(); if (place != null) c["placeId"] = place; return c; }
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
                File.WriteAllBytes(file, http.GetByteArrayAsync(url).GetAwaiter().GetResult());
                o["icon"] = file; o["iconUrl"] = url;
            }
            games[universe.ToString()] = o.DeepClone(); Store.SaveSettings();
            if (place != null) o["placeId"] = place;
            return o;
        } catch (Exception e) { Store.Log("roblox api: " + e.Message); return null; }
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
