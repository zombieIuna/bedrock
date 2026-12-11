// Game recordings: find recent OBS recordings, guess the game + version from what was running at the time,
// look for cuts/edits (ffprobe packet timing, editor tags, MP4 edit lists, file-time vs duration), hash the
// original, and optionally get an RFC 3161 timestamp so anyone can check the recording existed at that time.
// None of this is proof on its own - it's evidence, labelled as such.
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Bedrock;

public static class Game {
    static string ff;
    public static string FfProbe {
        get {
            if (ff != null && File.Exists(ff)) return ff;
            foreach (var p in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                try { var f = Path.Combine(p.Trim(), "ffprobe.exe"); if (File.Exists(f)) return ff = f; } catch { }
            var wg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(wg))
                foreach (var d in Directory.EnumerateDirectories(wg, "*FFmpeg*"))
                    foreach (var f in Directory.EnumerateFiles(d, "ffprobe.exe", SearchOption.AllDirectories)) return ff = f;
            return null;
        }
    }

    static readonly string[] VideoExt = { ".mkv", ".mp4", ".mov", ".flv", ".ts", ".webm", ".avi", ".m4v" };

    public static JsonArray Recent() {
        var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Environment.GetFolderPath(Environment.SpecialFolder.MyVideos) };
        var prof = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "obs-studio", "basic", "profiles");
        if (Directory.Exists(prof))
            foreach (var ini in Directory.EnumerateFiles(prof, "basic.ini", SearchOption.AllDirectories))
                foreach (var l in File.ReadLines(ini)) {
                    var m = Regex.Match(l, @"^(FilePath|RecFilePath)=(.+)$");
                    if (m.Success) dirs.Add(m.Groups[2].Value.Replace(@"\\", @"\"));
                }
        var files = new List<FileInfo>();
        foreach (var d in dirs.Where(Directory.Exists))
            try { files.AddRange(new DirectoryInfo(d).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true }).Where(f => VideoExt.Contains(f.Extension.ToLowerInvariant()))); } catch { }
        var a = new JsonArray();
        foreach (var f in files.GroupBy(f => f.FullName).Select(g => g.First()).OrderByDescending(f => f.LastWriteTime).Take(40))
            a.Add(new JsonObject { ["path"] = f.FullName, ["name"] = f.Name, ["size"] = f.Length, ["time"] = f.LastWriteTime.ToString("s"), ["folder"] = f.DirectoryName });
        return a;
    }

    // ---------------- analysis ----------------
    static readonly string[] Editors = { "premiere", "adobe", "davinci", "resolve", "capcut", "handbrake", "shotcut", "vegas", "filmora", "clipchamp", "imovie", "kdenlive", "openshot", "inshot", "movavi", "camtasia", "avidemux", "losslesscut", "final cut", "videopad", "powerdirector", "vn video", "kinemaster" };

    public static JsonObject Analyze(string path, Action<string> status, CancellationToken ct) {
        var fi = new FileInfo(path);
        if (!fi.Exists) throw new BedrockError("Recording not found.");
        var flags = new JsonArray(); var markers = new JsonArray();
        void Flag(string sev, string text) => flags.Add(new JsonObject { ["sev"] = sev, ["text"] = text });
        void Mark(double t, string sev, string text) => markers.Add(new JsonObject { ["t"] = Math.Round(t, 3), ["sev"] = sev, ["text"] = text });

        var o = new JsonObject { ["file"] = fi.Name, ["size"] = fi.Length };
        double duration = 0;
        if (FfProbe == null) {
            Flag("info", "ffprobe isn't installed, so cuts couldn't be checked (winget install Gyan.FFmpeg.Essentials).");
        } else {
            status("Reading the container");
            var info = JsonNode.Parse(Probe(new[] { "-v", "error", "-show_format", "-show_streams", "-of", "json", path }, ct)) as JsonObject;
            var fmt = info?["format"] as JsonObject;
            duration = double.TryParse((string)fmt?["duration"], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
            o["duration"] = Math.Round(duration, 2); o["container"] = (string)fmt?["format_long_name"];
            var streams = (info?["streams"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToList();
            var v = streams.FirstOrDefault(s => (string)s["codec_type"] == "video");
            if (v != null) {
                o["video"] = $"{(string)v["codec_name"]} {v["width"]}x{v["height"]} @ {Fps((string)v["avg_frame_rate"]):0.##} fps";
            }
            var aud = streams.Where(s => (string)s["codec_type"] == "audio").ToList();
            o["audio"] = aud.Count == 0 ? "none" : string.Join(", ", aud.Select(a => $"{(string)a["codec_name"]} {a["channels"]}ch"));
            // tags anywhere (format + streams)
            var tags = new List<string>();
            void Tags(JsonNode t) { if (t is JsonObject to) foreach (var (k, val) in to) tags.Add($"{k}={val}"); }
            Tags(fmt?["tags"]); foreach (var s in streams) Tags(s["tags"]);
            o["tags"] = new JsonArray(tags.Distinct().Take(40).Select(t => (JsonNode)t).ToArray());
            var rv = tags.FirstOrDefault(t => t.StartsWith("RobloxVersion=")); if (rv != null) o["robloxVersion"] = rv[14..];
            var all = string.Join(" ", tags).ToLowerInvariant();
            var ed = Editors.FirstOrDefault(e => all.Contains(e));
            if (ed != null) Flag("strong", $"Metadata mentions a video editor ({ed}). Exported from an editor, not straight from the recorder.");
            else if (all.Contains("robloxgameengine")) Flag("good", "Written by Roblox's built-in recorder.");
            else if (all.Contains("obs") || all.Contains("libobs")) Flag("good", "Metadata says it was written by OBS.");
            else if (all.Contains("lavf")) Flag("info", "Written by libavformat (OBS and FFmpeg both use it - can't tell which).");

            // packet timing: one pass over the file, demux only
            status("Checking every frame's timing");
            var vt = new List<double>(); var vk = new List<double>(); var at = new List<(double t, double d)>();
            int vStream = v != null ? (int)v["index"] : -1, aStream = aud.Count > 0 ? (int)aud[0]["index"] : -1;
            var psi = new ProcessStartInfo(FfProbe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (var x in new[] { "-v", "error", "-show_entries", "packet=stream_index,pts_time,duration_time,flags", "-of", "compact=p=0", path }) psi.ArgumentList.Add(x);
            using (var p = Process.Start(psi)) {
                p.StandardError.ReadToEndAsync();
                string line;
                while ((line = p.StandardOutput.ReadLine()) != null) {
                    if (ct.IsCancellationRequested) { try { p.Kill(); } catch { } ct.ThrowIfCancellationRequested(); }
                    int si = -1; double pt = double.NaN, du = 0; bool key = false;
                    foreach (var part in line.Split('|')) {
                        int eq = part.IndexOf('='); if (eq < 0) continue;
                        var k = part[..eq]; var val = part[(eq + 1)..];
                        if (k == "stream_index") int.TryParse(val, out si);
                        else if (k == "pts_time") double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out pt);
                        else if (k == "duration_time") double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out du);
                        else if (k == "flags") key = val.StartsWith("K");
                    }
                    if (double.IsNaN(pt)) continue;
                    if (si == vStream) { vt.Add(pt); if (key) vk.Add(pt); }
                    else if (si == aStream) at.Add((pt, du));
                }
                p.WaitForExit();
            }
            o["frames"] = vt.Count;
            var vGaps = new List<(double t, double g)>(); var aHoles = new List<(double t, double g)>();
            // video gaps
            if (vt.Count > 10) {
                vt.Sort();
                var deltas = new List<double>();
                for (int i = 1; i < vt.Count; i++) deltas.Add(vt[i] - vt[i - 1]);
                var sorted = deltas.OrderBy(x => x).ToList();
                double med = sorted[sorted.Count / 2];
                int drops = 0; double dropTime = 0;
                for (int i = 0; i < deltas.Count; i++) {
                    double g = deltas[i];
                    if (g <= 0) continue;
                    if (g > Math.Max(med * 3, med + 0.25)) vGaps.Add((vt[i], g));
                    else if (g > med * 1.9) { drops++; dropTime += g - med; }
                }
                int dup = 0; for (int i = 1; i < vt.Count; i++) if (vt[i] == vt[i - 1]) dup++;
                if (dup > 0) Flag("warn", $"{dup} frames share a timestamp - timestamps were rewritten (re-mux or edit).");
                if (drops > 0) Flag(drops > vt.Count / 200 ? "warn" : "info", $"{drops} small hiccups ({dropTime:0.0} s total) - normal dropped/lagged frames, not cuts.");
                // keyframes: a recorder places them at a steady interval; an edit tends to leave an odd one at the cut
                if (vk.Count > 4) {
                    var ki = new List<double>(); for (int i = 1; i < vk.Count; i++) ki.Add(vk[i] - vk[i - 1]);
                    double mode = ki.GroupBy(x => Math.Round(x, 1)).OrderByDescending(g => g.Count()).First().Key;
                    o["keyframeEvery"] = Math.Round(mode, 2);
                    int odd = 0;
                    for (int i = 0; i < ki.Count - 1; i++) // the last interval is normally short
                        if (mode > 0.4 && ki[i] < mode * 0.5) { odd++; if (odd <= 20) Mark(vk[i + 1], "weak", $"Unscheduled keyframe ({ki[i]:0.00} s after the last, usually {mode:0.0} s) - can be a cut point, or just a scene change"); }
                    if (odd > 0) Flag("info", $"{odd} unscheduled keyframe(s). On their own these are weak evidence (some encoders add them on scene changes).");
                }
                if (vt[0] > 0.5) Flag("warn", $"Video starts at {vt[0]:0.00} s instead of 0 - the start may have been trimmed.");
            }
            // audio gaps: game audio from a recorder is continuous, so a hole is a strong cut signal
            if (at.Count > 10) {
                at.Sort((x, y) => x.t.CompareTo(y.t));
                int holes = 0;
                for (int i = 1; i < at.Count; i++) {
                    double exp = at[i - 1].d > 0 ? at[i - 1].d : 0.021;
                    double g = at[i].t - at[i - 1].t - exp;
                    if (g > 0.1) { holes++; aHoles.Add((at[i - 1].t + exp, g)); }
                    else if (g < -0.05) { holes++; if (holes <= 30) Mark(at[i].t, "strong", $"Audio overlaps itself by {-g:0.00} s - two pieces were joined"); }
                }
                if (vt.Count > 10) {
                    double vEnd = vt[^1], aEnd = at[^1].t + at[^1].d;
                    if (Math.Abs(vEnd - aEnd) > 1.0) Flag("warn", $"Audio and video end {Math.Abs(vEnd - aEnd):0.0} s apart.");
                }
            }
            // a cut removes time from BOTH tracks at the same moment; lag only stalls the video
            int cuts = 0, stalls = 0;
            foreach (var (t, g) in vGaps) {
                bool both = aHoles.Any(h => Math.Abs(h.t - t) < 0.6);
                if (both) { cuts++; if (cuts <= 30) Mark(t, "strong", $"Video and audio both jump {g:0.00} s here - looks like a cut"); }
                else if (g >= 2) { stalls++; if (stalls <= 30) Mark(t, "warn", $"Video skips {g:0.0} s while audio keeps going - a long freeze, or a cut in the picture only"); }
                else { stalls++; if (stalls <= 30) Mark(t, "weak", $"Video stalls {g:0.00} s (lag spike)"); }
            }
            foreach (var (t, g) in aHoles.Where(h => !vGaps.Any(v => Math.Abs(v.t - h.t) < 0.6)).Take(30))
                Mark(t, g >= 1 ? "warn" : "weak", $"Audio drops out for {g:0.00} s (the picture keeps going)");
            if (cuts > 0) Flag("strong", $"{cuts} place(s) where picture and sound jump together - the signature of a cut.");
            if (stalls > 0) Flag(vGaps.Any(v => v.g >= 2 && !aHoles.Any(h => Math.Abs(h.t - v.t) < 0.6)) ? "warn" : "info", $"{stalls} video stall(s) where the sound kept playing - usually lag, worth a look on the timeline.");
        }
        // MP4/MOV edit lists
        if (fi.Extension.ToLowerInvariant() is ".mp4" or ".mov" or ".m4v") {
            status("Reading the MP4 edit list");
            try {
                int segs = Mp4EditSegments(path);
                if (segs > 1) Flag("strong", $"The MP4 has an edit list with {segs} segments: parts were cut out in an editor without re-encoding.");
            } catch { }
        }
        // file times: a live recording is created when it starts and last written when it stops
        var span = (fi.LastWriteTimeUtc - fi.CreationTimeUtc).TotalSeconds;
        o["started"] = fi.CreationTime.ToString("s"); o["ended"] = fi.LastWriteTime.ToString("s");
        if (duration > 0) {
            if (Math.Abs(span - duration) < Math.Max(15, duration * 0.02)) Flag("good", $"File times match a live recording ({duration / 60:0.0} min recorded over {span / 60:0.0} min).");
            else if (span < duration * 0.5) Flag("info", "File times don't match a live recording - it was copied, downloaded or re-saved (normal for files that moved). Not evidence of editing by itself.");
            else Flag("warn", $"The file was open {span / 60:0.0} min for {duration / 60:0.0} min of video - paused, or written by something other than a recorder.");
        }
        int strong = flags.Count(f => (string)f["sev"] == "strong") + markers.Count(m => (string)m["sev"] == "strong");
        int warn = flags.Count(f => (string)f["sev"] == "warn");
        o["verdict"] = strong > 0 ? "edited" : warn > 0 ? "check" : "clean";
        o["verdictText"] = strong > 0 ? "Cuts or edits found" : warn > 0 ? "Mostly clean - check the notes" : "No cuts or edits found";
        o["flags"] = flags; o["markers"] = markers;
        return o;
    }

    static double Fps(string r) {
        var p = (r ?? "0/1").Split('/');
        return p.Length == 2 && double.TryParse(p[0], out var a) && double.TryParse(p[1], out var b) && b != 0 ? a / b : 0;
    }

    static string Probe(string[] args, CancellationToken ct) {
        var psi = new ProcessStartInfo(FfProbe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
        var o = p.StandardOutput.ReadToEndAsync(); p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        return o.Result;
    }

    static int Mp4EditSegments(string path) {
        using var s = File.OpenRead(path);
        int max = 0;
        void Walk(long start, long end, int depth) {
            long pos = start;
            var h = new byte[16];
            while (pos + 8 <= end && depth < 8) {
                s.Position = pos; if (s.Read(h, 0, 8) < 8) return;
                long size = (uint)(h[0] << 24 | h[1] << 16 | h[2] << 8 | h[3]);
                string type = Encoding.ASCII.GetString(h, 4, 4);
                int hdr = 8;
                if (size == 1) { s.Read(h, 8, 8); size = 0; for (int i = 8; i < 16; i++) size = size << 8 | h[i]; hdr = 16; }
                else if (size == 0) size = end - pos;
                if (size < hdr) return;
                if (type is "moov" or "trak" or "edts") Walk(pos + hdr, pos + size, depth + 1);
                else if (type == "elst") {
                    var b = new byte[8]; s.Position = pos + hdr; s.Read(b, 0, 8);
                    int version = b[0]; int count = b[4] << 24 | b[5] << 16 | b[6] << 8 | b[7];
                    int real = 0; var e = new byte[version == 1 ? 20 : 12];
                    for (int i = 0; i < Math.Min(count, 1000); i++) {
                        s.Read(e, 0, e.Length);
                        long mediaTime = version == 1 ? BitConverter.ToInt64(e.AsSpan(8, 8).ToArray().Reverse().ToArray()) : (int)(e[4] << 24 | e[5] << 16 | e[6] << 8 | e[7]);
                        if (mediaTime != -1) real++; // -1 = empty edit (a start delay), not a cut
                    }
                    max = Math.Max(max, real);
                }
                pos += size;
            }
        }
        Walk(0, s.Length, 0);
        return max;
    }

    // ---------------- which game was it ----------------
    public static JsonObject Detect(string path) {
        var fi = new FileInfo(path);
        DateTime start = fi.CreationTime, end = fi.LastWriteTime;
        if (end < start) start = end.AddHours(-1);
        var found = new JsonArray();

        // Minecraft through Prism / MultiMC instances (logs cover the play session)
        var appdata = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        foreach (var root in new[] { Path.Combine(appdata, "PrismLauncher", "instances"), Path.Combine(appdata, "MultiMC", "instances") }) {
            if (!Directory.Exists(root)) continue;
            foreach (var inst in Directory.EnumerateDirectories(root)) {
                var logs = new[] { Path.Combine(inst, "minecraft", "logs"), Path.Combine(inst, ".minecraft", "logs") }.FirstOrDefault(Directory.Exists);
                if (logs == null) continue;
                bool hit = Directory.EnumerateFiles(logs).Select(f => new FileInfo(f)).Any(l => l.LastWriteTime >= start.AddMinutes(-2) && LogStart(l) <= end.AddMinutes(2));
                if (!hit) continue;
                string ver = null, loader = null;
                try {
                    var pack = JsonNode.Parse(File.ReadAllText(Path.Combine(inst, "mmc-pack.json")));
                    foreach (var c in pack["components"].AsArray()) {
                        var uid = (string)c["uid"];
                        if (uid == "net.minecraft") ver = (string)c["version"];
                        if (uid is "net.fabricmc.fabric-loader" or "org.quiltmc.quilt-loader" or "net.minecraftforge" or "net.neoforged") loader = $"{(string)c["cachedName"] ?? uid} {(string)c["version"]}";
                    }
                } catch { }
                var mods = new JsonArray();
                var md = new[] { Path.Combine(inst, "minecraft", "mods"), Path.Combine(inst, ".minecraft", "mods") }.FirstOrDefault(Directory.Exists);
                if (md != null) foreach (var m in Directory.EnumerateFiles(md, "*.jar").Select(Path.GetFileNameWithoutExtension).OrderBy(x => x).Take(80)) mods.Add(m);
                string name = Path.GetFileName(inst);
                try { var cfg = File.ReadAllLines(Path.Combine(inst, "instance.cfg")).FirstOrDefault(l => l.StartsWith("name=")); if (cfg != null) name = cfg[5..]; } catch { }
                found.Add(new JsonObject { ["game"] = "Minecraft", ["version"] = ver, ["loader"] = loader, ["source"] = "Prism instance \"" + name + "\" was running", ["mods"] = mods });
            }
        }
        // Minecraft official launcher
        var mc = Path.Combine(appdata, ".minecraft", "logs");
        if (Directory.Exists(mc) && Directory.EnumerateFiles(mc).Select(f => new FileInfo(f)).Any(l => l.LastWriteTime >= start.AddMinutes(-2) && LogStart(l) <= end.AddMinutes(2))) {
            string ver = null;
            try { var head = ReadLogHead(Path.Combine(mc, "latest.log")); var m = Regex.Match(head, @"(?:Minecraft|minecraft) (?:Version:? )?(\d+\.\d+(?:\.\d+)?)"); if (m.Success) ver = m.Groups[1].Value; } catch { }
            found.Add(new JsonObject { ["game"] = "Minecraft", ["version"] = ver, ["source"] = "Minecraft launcher logs" });
        }
        // Roblox: log names start with the client version; the log says which place was joined
        var rl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox", "logs");
        if (Directory.Exists(rl)) {
            foreach (var l in new DirectoryInfo(rl).EnumerateFiles("*.log").Where(l => !l.Name.Contains("Studio") && l.LastWriteTime >= start.AddMinutes(-2) && l.CreationTime <= end.AddMinutes(2)).OrderByDescending(l => l.LastWriteTime).Take(3)) {
                var ver = Regex.Match(l.Name, @"^(\d+\.\d+\.\d+\.\d+)").Groups[1].Value;
                string place = null;
                try {
                    using var fs = new FileStream(l.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var sr = new StreamReader(fs);
                    string line; int n = 0;
                    while ((line = sr.ReadLine()) != null && n++ < 200000) { var m = Regex.Match(line, @"[Pp]lace(?:[Ii]d)?[ :=]+(\d{5,})"); if (m.Success) { place = m.Groups[1].Value; } }
                } catch { }
                string game = "Roblox";
                var learned = Store.Settings["learnedPlaces"] as JsonObject;
                if (place != null && learned?[place] != null) game = (string)learned[place];
                else if (place is "6872265039" or "6872274481") game = "BedWars";
                found.Add(new JsonObject { ["game"] = game, ["platform"] = "Roblox", ["version"] = ver, ["placeId"] = place, ["source"] = "Roblox client log " + l.Name });
            }
        }
        // what's running right now (if it's still being recorded / just finished)
        foreach (var p in Process.GetProcesses()) {
            try {
                if ((p.ProcessName is "javaw" or "java") && p.MainWindowTitle.StartsWith("Minecraft")) {
                    var m = Regex.Match(p.MainWindowTitle, @"(\d+\.\d+(?:\.\d+)?)");
                    if (!found.Any(f => (string)f["game"] == "Minecraft")) found.Add(new JsonObject { ["game"] = "Minecraft", ["version"] = m.Success ? m.Groups[1].Value : null, ["source"] = "Running now: " + p.MainWindowTitle });
                }
            } catch { } finally { p.Dispose(); }
        }
        return new JsonObject { ["start"] = start.ToString("s"), ["end"] = end.ToString("s"), ["found"] = found };
    }

    static DateTime LogStart(FileInfo l) {
        var m = Regex.Match(l.Name, @"^(\d{4}-\d\d-\d\d)");
        if (m.Success && DateTime.TryParse(m.Groups[1].Value, out var d)) return d; // dated .log.gz: that day
        return l.CreationTime;
    }
    static string ReadLogHead(string p) {
        using var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var b = new byte[8192]; int n = fs.Read(b, 0, b.Length);
        return Encoding.UTF8.GetString(b, 0, n);
    }

    public static string Sha256File(string path, Action<long, long> progress, CancellationToken ct) {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, FileOptions.SequentialScan);
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[1 << 20]; long done = 0; int n;
        while ((n = s.Read(buf, 0, buf.Length)) > 0) { ct.ThrowIfCancellationRequested(); h.AppendData(buf, 0, n); done += n; progress?.Invoke(done, s.Length); }
        return Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant();
    }

    /// RFC 3161 trusted timestamp of a SHA-256. Only the hash is sent.
    public static JsonObject Notarize(string sha256Hex, string tsaUrl) {
        var hash = Convert.FromHexString(sha256Hex);
        var gen = new Org.BouncyCastle.Tsp.TimeStampRequestGenerator(); gen.SetCertReq(true);
        var nonce = new Org.BouncyCastle.Math.BigInteger(1, RandomNumberGenerator.GetBytes(8));
        var req = gen.Generate(Org.BouncyCastle.Tsp.TspAlgorithms.Sha256, hash, nonce);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var content = new ByteArrayContent(req.GetEncoded());
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/timestamp-query");
        var resp = http.PostAsync(tsaUrl, content).GetAwaiter().GetResult();
        resp.EnsureSuccessStatusCode();
        var bytes = resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
        var tr = new Org.BouncyCastle.Tsp.TimeStampResponse(bytes);
        tr.Validate(req);
        if (tr.TimeStampToken == null) throw new BedrockError("The timestamp server refused: " + tr.GetStatusString());
        var tok = tr.TimeStampToken;
        return new JsonObject {
            ["time"] = tok.TimeStampInfo.GenTime.ToUniversalTime().ToString("u"), ["tsa"] = tsaUrl,
            ["serial"] = tok.TimeStampInfo.SerialNumber.ToString(16), ["token"] = Convert.ToBase64String(tok.GetEncoded()),
            ["hash"] = sha256Hex,
        };
    }
}
