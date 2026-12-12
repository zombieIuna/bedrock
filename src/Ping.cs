// Connection quality during recordings: every 2 s while the capture runs. In Roblox it times a TCP handshake to
// the game server you're on (Roblox servers don't answer normal pings; one handshake = one round trip); otherwise
// it pings 1.1.1.1. Only the numbers are kept - never the server address.
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace Bedrock;

public static class PingMeter {
    // Kind: 'g' = game server probe, 'x' = in Roblox but between servers (a gap, not loss), 'n' = internet probe
    sealed record Sample(DateTime At, double? Ms, char Kind);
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
        bool wasRunning = false;
        while (run && g == gen) {
            var t0 = DateTime.Now;
            char kind = 'n';
            try {
                bool running = Roblox.IsRunning();
                if (wasRunning && !running) Roblox.Closed();
                wasRunning = running;
                var server = running ? Roblox.Server() : null; // follows leaves and rejoins (new server each time)
                double? ms = null;
                if (server != null) {
                    kind = 'g';
                    using var c = new TcpClient { NoDelay = true };
                    var sw = Stopwatch.StartNew();
                    // ~1 s or more = the first packet was lost and resent: count it as lost, not as a 1-second ping
                    if (c.ConnectAsync(server, 443).Wait(900)) ms = sw.Elapsed.TotalMilliseconds;
                } else if (running) {
                    kind = 'x';
                } else {
                    var r = icmp.Send("1.1.1.1", 900);
                    if (r.Status == IPStatus.Success) ms = r.RoundtripTime;
                }
                lock (samples) {
                    samples.Add(new Sample(t0, ms, kind));
                    samples.RemoveAll(x => (t0 - x.At).TotalHours > 6);
                }
            } catch { lock (samples) samples.Add(new Sample(t0, null, kind)); }
            var wait = 2000 - (int)(DateTime.Now - t0).TotalMilliseconds;
            if (wait > 0) Thread.Sleep(wait);
        }
    }

    /// stats for one recording's time span; null if there's nothing to say
    public static JsonObject For(DateTime from, DateTime to) {
        List<Sample> all; lock (samples) all = samples.Where(x => x.At >= from.AddSeconds(-1) && x.At <= to.AddSeconds(1)).ToList();
        // in Roblox only the game-server probes count; time out of a server (or before the game) is a gap, not loss
        char use = all.Any(x => x.Kind == 'g') ? 'g' : 'n';
        var s = all.Where(x => x.Kind == use).ToList();
        if (s.Count < 3) return null;
        var ok = s.Where(x => x.Ms != null).Select(x => x.Ms.Value).ToList();
        var o = new JsonObject {
            ["target"] = use == 'g' ? "Roblox game server" : "Internet (1.1.1.1)",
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
                cur = new JsonObject { ["t"] = Math.Max(0, Math.Round((x.At - from).TotalSeconds)), ["ms"] = Math.Round(x.Ms ?? 0), ["len"] = 2.0 };
                if (x.Ms == null) cur["lost"] = true;
                if (spikes.Count < 60) spikes.Add(cur);
            } else {
                cur["len"] = (double)cur["len"] + 2;
                if (x.Ms == null) cur["lost"] = true; else if (x.Ms > (double)cur["ms"]) cur["ms"] = Math.Round(x.Ms.Value);
            }
        }
        o["spikes"] = spikes;
        // a small series for the graph (≤ 240 points, each the average of its slice; -1 = all lost)
        int per = Math.Max(1, (int)Math.Ceiling(all.Count / 240.0));
        var series = new JsonArray();
        for (int i = 0; i < all.Count; i += per) {
            var slice = all.Skip(i).Take(per).ToList();
            var mine = slice.Where(x => x.Kind == use).ToList();
            var b = mine.Where(x => x.Ms != null).Select(x => x.Ms.Value).ToList();
            series.Add(mine.Count == 0 ? -2 : b.Count == 0 ? -1 : Math.Round(b.Average())); // -2 = not in a server, -1 = lost
        }
        o["series"] = series; o["seriesEvery"] = per * 2;
        return o;
    }
}
