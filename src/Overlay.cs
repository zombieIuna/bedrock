// Things that appear on screen around recording: the verified-session panel (in the video on purpose), toasts
// (kept OUT of recordings), the tray icon, and global hotkeys.
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;

namespace Bedrock;

/// running programs as names + publishers only - no paths, process ids, memory or PC details
public static class Procs {
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint a, bool i, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int f, StringBuilder s, ref int n);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    public sealed record Info(string Name, string Publisher, bool Signed, bool Microsoft);
    static readonly Dictionary<string, Info> byPath = new(StringComparer.OrdinalIgnoreCase);

    static string PathOf(int pid) {
        var h = OpenProcess(0x1000, false, pid); if (h == IntPtr.Zero) return null;
        try { var sb = new StringBuilder(1024); int n = sb.Capacity; return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString() : null; } finally { CloseHandle(h); }
    }
    static readonly string Self = Environment.ProcessPath;
    static Info Describe(string name, string path) {
        if (path == null) return new Info(name, "Windows (protected)", true, true);
        if (string.Equals(path, Self, StringComparison.OrdinalIgnoreCase)) return new Info(name, "Bedrock (this recorder)", true, false);
        if (string.Equals(path, Recorder.FfMpeg, StringComparison.OrdinalIgnoreCase)) return new Info(name, "Bedrock's video encoder", true, false);
        lock (byPath) if (byPath.TryGetValue(path, out var c)) return c;
        string pub = null; bool signed = false;
        try { var cert = X509Certificate.CreateFromSignedFile(path); signed = true; pub = Field(cert.Subject, "O") ?? Field(cert.Subject, "CN"); } catch { }
        if (pub == null) try { pub = FileVersionInfo.GetVersionInfo(path).CompanyName; } catch { }
        if (string.IsNullOrWhiteSpace(pub)) pub = "unknown publisher";
        bool ms = pub.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) || path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase);
        var i = new Info(name, pub.Trim(), signed || ms, ms);
        lock (byPath) byPath[path] = i;
        return i;
    }
    static string Field(string subject, string key) { foreach (var part in subject.Split(',')) { var p = part.Trim(); if (p.StartsWith(key + "=")) return p[(key.Length + 1)..].Trim('"'); } return null; }

    /// pid -> info for everything running
    public static Dictionary<int, Info> Now() {
        var d = new Dictionary<int, Info>();
        foreach (var p in Process.GetProcesses()) {
            try { if (p.Id is 0 or 4) continue; d[p.Id] = Describe(p.ProcessName + ".exe", PathOf(p.Id)); } catch { } finally { p.Dispose(); }
        }
        return d;
    }
}

/// The panel shown during a verified pre-record. It is part of the video on purpose: the live clock makes any
/// cut visible as a jump, and the app list shows what was (and wasn't) running before the game started.
sealed class VerifiedPanel : Form {
    readonly JsonObject session; readonly string gameExe;
    readonly DateTime start = DateTime.Now;
    Dictionary<int, Procs.Info> known;
    readonly List<(Procs.Info info, bool started, TimeSpan at)> events = new();
    readonly List<Procs.Info> snapshot;
    public readonly string SnapshotSha;
    bool compact; DateTime? gameSince;
    readonly System.Windows.Forms.Timer tick = new() { Interval = 100 };
    readonly System.Threading.Timer poll;
    readonly Font fHead, fBig, fText, fSmall, fMono;
    readonly Image logo;

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);

    public VerifiedPanel(JsonObject session, string gameExe) {
        this.session = session; this.gameExe = gameExe;
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(18, 18, 20); DoubleBuffered = true; Opacity = 0.95;
        fHead = new Font("Inter", 9f, FontStyle.Bold); fBig = new Font("Inter", 15f, FontStyle.Bold); fText = new Font("Inter", 9.5f); fSmall = new Font("Inter", 8.25f); fMono = new Font("Consolas", 10f, FontStyle.Bold);
        try { logo = Image.FromFile(Path.Combine(AppContext.BaseDirectory, "pickaxe-64.png")); } catch { }
        known = Procs.Now();
        snapshot = known.Values.DistinctBy(x => x.Name.ToLowerInvariant()).OrderBy(x => x.Microsoft).ThenBy(x => x.Name).ToList();
        SnapshotSha = Recorder.Sha(string.Join("\n", snapshot.Select(x => $"{x.Name}|{x.Publisher}|{x.Signed}")));
        var wa = Screen.PrimaryScreen.WorkingArea;
        Bounds = new Rectangle(wa.Right - 440, wa.Top + 20, 420, wa.Height - 40);
        Region = Round(Size, 14);
        tick.Tick += (_, _) => { CheckCompact(); Invalidate(); };
        tick.Start();
        poll = new System.Threading.Timer(_ => Poll(), null, 1500, 1500);
    }
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x80000 | 0x20 | 0x80 | 0x8000000 | 0x8; return cp; } } // layered, click-through, tool, no-activate, topmost

    static Region Round(Size s, int r) { using var p = new GraphicsPath(); p.AddArc(0, 0, r * 2, r * 2, 180, 90); p.AddArc(s.Width - r * 2, 0, r * 2, r * 2, 270, 90); p.AddArc(s.Width - r * 2, s.Height - r * 2, r * 2, r * 2, 0, 90); p.AddArc(0, s.Height - r * 2, r * 2, r * 2, 90, 90); p.CloseFigure(); return new Region(p); }

    void Poll() {
        try {
            var now = Procs.Now();
            var at = DateTime.Now - start;
            lock (events) {
                foreach (var (pid, i) in now) if (!known.ContainsKey(pid)) events.Add((i, true, at));
                foreach (var (pid, i) in known) if (!now.ContainsKey(pid)) events.Add((i, false, at));
            }
            known = now;
        } catch { }
    }
    void CheckCompact() {
        if (compact) return;
        bool gameUp = false;
        try {
            GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
            using var p = Process.GetProcessById(pid);
            gameUp = string.Equals(p.ProcessName + ".exe", gameExe, StringComparison.OrdinalIgnoreCase);
        } catch { }
        if (gameUp) gameSince ??= DateTime.Now; else gameSince = null;
        if (gameSince != null && (DateTime.Now - gameSince.Value).TotalSeconds > 20) {
            compact = true;
            var wa = Screen.PrimaryScreen.WorkingArea;
            Bounds = new Rectangle(wa.Right - 330, wa.Bottom - 74, 316, 60);
            Region = Round(Size, 12);
        }
    }

    protected override void OnPaint(PaintEventArgs e) {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        var white = Brushes.WhiteSmoke; using var dim = new SolidBrush(Color.FromArgb(150, 150, 158)); using var acc = new SolidBrush(Color.FromArgb(166, 138, 249));
        using var red = new SolidBrush(Color.FromArgb(251, 70, 76)); using var green = new SolidBrush(Color.FromArgb(68, 207, 110)); using var warn = new SolidBrush(Color.FromArgb(224, 172, 0));
        var now = DateTime.Now; var el = now - start;
        string clock = now.ToString("yyyy-MM-dd HH:mm:ss.f"), elapsed = $"{(int)el.TotalHours:00}:{el.Minutes:00}:{el.Seconds:00}";
        string sid = ((string)session["id"] ?? "").ToUpperInvariant();
        if (compact) {
            if ((int)(el.TotalSeconds * 2) % 2 == 0) g.FillEllipse(red, 14, 14, 10, 10);
            g.DrawString("BEDROCK VERIFIED", fHead, acc, 30, 10);
            g.DrawString(elapsed, fMono, white, 190, 9);
            g.DrawString($"{clock}  ·  {sid}", fSmall, dim, 14, 34);
            int n; lock (events) n = events.Count(x => x.started && !x.info.Microsoft);
            g.DrawString(n == 0 ? "no new apps" : $"+{n} app{(n == 1 ? "" : "s")}", fSmall, n == 0 ? green : warn, 238, 34);
            return;
        }
        float y = 16;
        if (logo != null) g.DrawImage(logo, 16, y, 26, 26);
        g.DrawString("BEDROCK · VERIFIED SESSION", fHead, acc, 50, y + 1);
        g.DrawString("Recording started before the game", fSmall, dim, 50, y + 17); y += 46;
        var game = session["game"] as JsonObject;
        g.DrawString((string)game?["name"] ?? "Game not set", fBig, white, 16, y); y += 30;
        if (game?["placeId"] != null) { g.DrawString($"Place {game["placeId"]}   ·   Universe {game["universeId"]}", fText, dim, 16, y); y += 20; }
        var user = (string)session["username"]; var mode = (string)session["usernameMode"];
        if (!string.IsNullOrEmpty(user) || mode == "hide") { g.DrawString(mode == "hash" ? $"Player (hashed): {((string)session["usernameSha256"] ?? "")[..Math.Min(16, ((string)session["usernameSha256"] ?? "").Length)]}…" : mode == "hide" ? "Player: hidden" : $"Player: {user}", fText, dim, 16, y); y += 20; }
        y += 6;
        g.DrawString(clock, fMono, white, 16, y); g.DrawString(elapsed, fMono, acc, 300, y); y += 22;
        g.DrawString($"Session {sid}   ·   apps hash {SnapshotSha[..12]}…", fSmall, dim, 16, y); y += 26;
        using var line = new Pen(Color.FromArgb(40, 255, 255, 255)); g.DrawLine(line, 16, y, Width - 16, y); y += 10;
        var others = snapshot.Where(x => !x.Microsoft).ToList();
        g.DrawString($"RUNNING WHEN RECORDING STARTED  ·  {others.Count} apps + {snapshot.Count - others.Count} Windows", fHead, dim, 16, y); y += 20;
        foreach (var p in others) {
            if (y > Height - 170) { g.DrawString($"…and {others.Count - others.IndexOf(p)} more (all listed in the session file)", fSmall, dim, 16, y); y += 18; break; }
            g.DrawString(p.Name, fText, white, 16, y);
            var tag = p.Signed ? p.Publisher : $"{p.Publisher} · not signed";
            var size = g.MeasureString(tag, fSmall);
            g.DrawString(tag, fSmall, p.Signed ? dim : warn, Width - 16 - Math.Min(size.Width, 210), y + 2);
            y += 18;
        }
        y += 8; g.DrawLine(line, 16, y, Width - 16, y); y += 10;
        g.DrawString("SINCE THE START", fHead, dim, 16, y); y += 20;
        List<(Procs.Info info, bool started, TimeSpan at)> ev; lock (events) ev = events.Where(x => !x.info.Microsoft || x.info.Name.StartsWith("Roblox", StringComparison.OrdinalIgnoreCase)).TakeLast(8).ToList();
        if (ev.Count == 0) g.DrawString("Nothing has started or stopped.", fText, green, 16, y);
        foreach (var x in ev) {
            g.DrawString($"{(x.started ? "+" : "−")} {x.info.Name}", fText, x.started ? white : dim, 16, y);
            g.DrawString($"{(int)x.at.TotalMinutes:00}:{x.at.Seconds:00}", fSmall, dim, Width - 56, y + 2);
            y += 18;
        }
    }

    public JsonObject Integrity() {
        JsonArray ev; lock (events) ev = new JsonArray(events.Select(x => (JsonNode)new JsonObject { ["t"] = Math.Round(x.at.TotalSeconds, 1), ["event"] = x.started ? "start" : "stop", ["name"] = x.info.Name, ["publisher"] = x.info.Publisher, ["signed"] = x.info.Signed }).ToArray());
        return new JsonObject {
            ["snapshotSha256"] = SnapshotSha,
            ["snapshot"] = new JsonArray(snapshot.Select(x => (JsonNode)new JsonObject { ["name"] = x.Name, ["publisher"] = x.Publisher, ["signed"] = x.Signed, ["windows"] = x.Microsoft }).ToArray()),
            ["events"] = ev,
        };
    }
    protected override void OnFormClosed(FormClosedEventArgs e) { tick.Dispose(); poll.Dispose(); base.OnFormClosed(e); }
}

/// small notice that never appears in recordings (excluded from capture)
sealed class Toast : Form {
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
    readonly string text, sub;
    public Toast(string text, string sub) {
        this.text = text; this.sub = sub;
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(28, 28, 31); Opacity = 0.97; DoubleBuffered = true;
        var wa = Screen.PrimaryScreen.WorkingArea; Bounds = new Rectangle(wa.Left + (wa.Width - 360) / 2, wa.Top + 24, 360, 58);
        using var p = new GraphicsPath(); int r = 14; p.AddArc(0, 0, r * 2, r * 2, 180, 90); p.AddArc(Width - r * 2, 0, r * 2, r * 2, 270, 90); p.AddArc(Width - r * 2, Height - r * 2, r * 2, r * 2, 0, 90); p.AddArc(0, Height - r * 2, r * 2, r * 2, 90, 90); Region = new Region(p);
        var t = new System.Windows.Forms.Timer { Interval = 2600 }; t.Tick += (_, _) => { t.Dispose(); Close(); }; t.Start();
    }
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x20 | 0x80 | 0x8000000 | 0x8 | 0x80000; return cp; } }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SetWindowDisplayAffinity(Handle, 0x11); }
    protected override void OnPaint(PaintEventArgs e) {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using var acc = new SolidBrush(Color.FromArgb(138, 92, 245)); g.FillEllipse(acc, 16, 21, 16, 16);
        using var f1 = new Font("Inter", 10.5f, FontStyle.Bold); using var f2 = new Font("Inter", 8.5f);
        g.DrawString(text, f1, Brushes.WhiteSmoke, 42, 10); using var dim = new SolidBrush(Color.FromArgb(160, 160, 168)); g.DrawString(sub, f2, dim, 42, 31);
    }
    public static void Show(Form owner, string text, string sub = "") { if (owner.InvokeRequired) { owner.BeginInvoke(() => Show(owner, text, sub)); return; } new Toast(text, sub).Show(); }
}

public static class Hotkeys {
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
    public static bool Parse(string s, out uint mod, out uint vk) {
        mod = 0; vk = 0; if (string.IsNullOrWhiteSpace(s)) return false;
        foreach (var part in s.Split('+').Select(x => x.Trim())) {
            switch (part.ToLowerInvariant()) {
                case "ctrl": case "control": mod |= 2; break;
                case "alt": mod |= 1; break;
                case "shift": mod |= 4; break;
                case "win": mod |= 8; break;
                default: if (Enum.TryParse<Keys>(part, true, out var k)) vk = (uint)k; else return false; break;
            }
        }
        return vk != 0;
    }
    public static JsonObject Register(IntPtr h, JsonObject cfg) {
        var r = new JsonObject();
        foreach (var (id, key) in new[] { (1, "hkClip"), (2, "hkRecord"), (3, "hkPre") }) {
            UnregisterHotKey(h, id);
            var s = (string)cfg[key];
            r[key] = Parse(s, out var m, out var vk) && RegisterHotKey(h, id, m | 0x4000 /* no repeat */, vk);
        }
        return r;
    }
}
