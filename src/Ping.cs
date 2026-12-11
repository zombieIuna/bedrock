// Connection quality during recordings: every 2 s while the capture runs. In Roblox it times a TCP handshake to
// the game server you're on (Roblox servers don't answer normal pings; one handshake = one round trip); otherwise
// it pings 1.1.1.1. Only the numbers are kept - never the server address.
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace Bedrock;

public static class PingMeter {
    sealed record Sample(DateTime At, double? Ms, bool Game);
    static readonly List<Sample> samples = new();
    static Thread thread; static volatile bool run; static volatile int gen;

    public static void Start() {
        if (run) return;
        run = true;
        int g = ++gen;
        thread = new Thread(() => Loop(g)) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "ping" };
        thread.Start();
    }
    public static void Stop() { run = false; }

    static void Loop(int g) {
        using var icmp = new Ping();
        string server = null; DateTime serverAt = default;
        while (run && g == gen) {
            var t0 = DateTime.Now;
            try {
                if ((t0 - serverAt).TotalSeconds > 15) { server = Roblox.IsRunning() ? Roblox.Server() : null; serverAt = t0; }
                double? ms = null;
                if (server != null) {
                    using var c = new TcpClient { NoDelay = true };
                    var sw = Stopwatch.StartNew();
                    // ~1 s or more = the first packet was lost and resent: count it as lost, not as a 1-second ping
                    if (c.ConnectAsync(server, 443).Wait(900)) ms = sw.Elapsed.TotalMilliseconds;
                } else {
                    var r = icmp.Send("1.1.1.1", 900);
                    if (r.Status == IPStatus.Success) ms = r.RoundtripTime;
                }
                lock (samples) {
                    samples.Add(new Sample(t0, ms, server != null));
                    samples.RemoveAll(s => (t0 - s.At).TotalHours > 6);
                }
            } catch { lock (samples) samples.Add(new Sample(t0, null, server != null)); }
            var wait = 2000 - (int)(DateTime.Now - t0).TotalMilliseconds;
            if (wait > 0) Thread.Sleep(wait);
        }
    }

    /// stats for one recording's time span; null if there's nothing to say
    public static JsonObject For(DateTime from, DateTime to) {
        List<Sample> s; lock (samples) s = samples.Where(x => x.At >= from.AddSeconds(-1) && x.At <= to.AddSeconds(1)).ToList();
        if (s.Count < 3) return null;
        var ok = s.Where(x => x.Ms != null).Select(x => x.Ms.Value).ToList();
        var o = new JsonObject {
            ["target"] = s.Count(x => x.Game) * 2 >= s.Count ? "Roblox game server" : "Internet (1.1.1.1)",
            ["samples"] = s.Count, ["every"] = 2,
            ["loss"] = Math.Round(100.0 * (s.Count - ok.Count) / s.Count, 1),
        };
        if (ok.Count == 0) return o;
        var sorted = ok.OrderBy(x => x).ToList();
        double avg = ok.Average(), p95 = sorted[(int)Math.Min(sorted.Count - 1, Math.Ceiling(sorted.Count * 0.95) - 1)];
        o["avg"] = Math.Round(avg); o["min"] = Math.Round(sorted[0]); o["max"] = Math.Round(sorted[^1]); o["p95"] = Math.Round(p95);
        // a spike: clearly above normal (≥ 1.8× and ≥ +50 ms over the median) or a lost probe; neighbours merge into one
        double med = sorted[sorted.Count / 2], limit = Math.Max(med * 1.8, med + 50);
        var spikes = new JsonArray(); JsonObject cur = null;
        foreach (var x in s) {
            bool bad = x.Ms == null || x.Ms >= limit;
            if (!bad) { cur = null; continue; }
            if (cur == null) {
                cur = new JsonObject { ["t"] = Math.Max(0, Math.Round((x.At - from).TotalSeconds)), ["ms"] = Math.Round(x.Ms ?? 0), ["len"] = 2 };
                if (x.Ms == null) cur["lost"] = true;
                if (spikes.Count < 60) spikes.Add(cur);
            } else {
                cur["len"] = (double)cur["len"] + 2;
                if (x.Ms == null) cur["lost"] = true; else if (x.Ms > (double)cur["ms"]) cur["ms"] = Math.Round(x.Ms.Value);
            }
        }
        o["spikes"] = spikes;
        // a small series for the graph (≤ 240 points, each the average of its slice; -1 = all lost)
        int per = Math.Max(1, (int)Math.Ceiling(s.Count / 240.0));
        var series = new JsonArray();
        for (int i = 0; i < s.Count; i += per) {
            var b = s.Skip(i).Take(per).Where(x => x.Ms != null).Select(x => x.Ms.Value).ToList();
            series.Add(b.Count == 0 ? -1 : Math.Round(b.Average()));
        }
        o["series"] = series; o["seriesEvery"] = per * 2;
        return o;
    }
}
