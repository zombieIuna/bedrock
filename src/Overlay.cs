// Things that appear on screen around recording: the verified-session panel (in the video on purpose), toasts
// (kept OUT of recordings), the tray icon, and global hotkeys.
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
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

/// Base for Bedrock's on-screen pieces: a per-pixel-alpha layered window (smooth corners, soft shadow, glass),
/// click-through, never takes focus, drawn at the screen's DPI.
abstract class GlassWindow : Form {
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref PT pptDst, ref SZ psize, IntPtr hdcSrc, ref PT pprSrc, int crKey, ref BLEND pblend, int dwFlags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("user32.dll", SetLastError = true)] protected static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
    [DllImport("user32.dll")] static extern bool GetWindowDisplayAffinity(IntPtr h, out uint a);
    [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct SZ { public int W, H; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte Op, Flags, Alpha, Format; }

    protected readonly float S;              // DPI scale
    protected float M => Solid ? 0 : 18 * S;  // room around the card for its shadow
    /// Private pieces (toasts, REC timer) are plain square windows with one opacity for the whole window: Windows
    /// can't keep per-pixel-alpha windows out of captures (SetWindowDisplayAffinity fails on them), but can these.
    protected virtual bool Solid => false;
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    protected byte Opacity255 = 255;
    protected Point Pos;                      // top-left of the whole window (shadow included)
    protected readonly System.Windows.Forms.Timer Tick = new();

    // one palette for everything: dark glass, Bedrock purple
    protected static readonly Color Glass = Color.FromArgb(206, 30, 31, 34), Edge = Color.FromArgb(34, 255, 255, 255),
        Ink = Color.FromArgb(242, 242, 244), Dim = Color.FromArgb(168, 168, 174), Faint = Color.FromArgb(120, 120, 128),
        Accent = Color.FromArgb(196, 186, 230), AccentDeep = Color.FromArgb(124, 77, 255), Rec = Color.FromArgb(255, 72, 92),
        Ok = Color.FromArgb(52, 211, 153), Warn = Color.FromArgb(251, 191, 36);
    protected static Image Logo = LoadLogo();
    /// a copy in memory, so the file isn't held open (Bedrock refreshes these icons)
    internal static Image LoadFree(string f) { using var ms = new MemoryStream(File.ReadAllBytes(f)); using var i = Image.FromStream(ms); return new Bitmap(i); }
    static Image LoadLogo() { try { return Image.FromFile(Path.Combine(AppContext.BaseDirectory, "pickaxe-64.png")); } catch { return null; } }

    protected GlassWindow() {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; TopMost = true;
        S = Math.Max(1f, DeviceDpi / 96f);
        Tick.Tick += (_, _) => { Step(); Render(); };
    }
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= 0x80000 | 0x20 | 0x80 | 0x8000000 | 0x8; return cp; } }
    protected override void OnShown(EventArgs e) { base.OnShown(e); Render(); }
    protected override void OnFormClosed(FormClosedEventArgs e) { Tick.Dispose(); bmp?.Dispose(); base.OnFormClosed(e); }
    protected virtual void Step() { }
    protected override void OnPaintBackground(PaintEventArgs e) { if (!Solid) base.OnPaintBackground(e); }
    protected override void OnPaint(PaintEventArgs e) { if (Solid && bmp != null) e.Graphics.DrawImageUnscaled(bmp, 0, 0); }
    protected abstract Size Measure();
    protected abstract void Draw(Graphics g, RectangleF card);

    Bitmap bmp; bool privOk;
    public void Render() {
        // drawing is only ever done on the window's own thread: two threads drawing into the same bitmap deadlock GDI+
        if (InvokeRequired) { try { BeginInvoke(Render); } catch (InvalidOperationException) { } return; }
        if (IsDisposed || !IsHandleCreated || !Visible) return;
        var sz = Measure();
        if (bmp == null || bmp.Width != sz.Width || bmp.Height != sz.Height) { bmp?.Dispose(); bmp = new Bitmap(sz.Width, sz.Height, PixelFormat.Format32bppArgb); }
        using (var g = Graphics.FromImage(bmp)) {
            g.Clear(Solid ? Color.FromArgb(255, 26, 27, 30) : Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            // opaque background -> ClearType (sharpest); see-through -> grayscale anti-aliasing
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit; g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            var card = new RectangleF(MathF.Round(M), MathF.Round(M * 0.7f), MathF.Round(sz.Width - 2 * M), MathF.Round(sz.Height - M * 1.7f)); // whole pixels = sharp edges
            if (!Solid) Shadow(g, card, Radius(card));
            Draw(g, card);
        }
        if (Solid) {
            SetWindowPos(Handle, new IntPtr(-1), Pos.X, Pos.Y, sz.Width, sz.Height, 0x10 | 0x200); // topmost, no activate, keep z-order owner
            SetLayeredWindowAttributes(Handle, 0, (byte)(Opacity255 * 232 / 255), 2); // translucent glass
            using (var wg = CreateGraphics()) wg.DrawImageUnscaled(bmp, 0, 0);
            if (!privOk) { EnsurePrivate(); privOk = GetWindowDisplayAffinity(Handle, out var af0) && af0 == 0x11; }
            return;
        }
        var screen = GetDC(IntPtr.Zero); var mem = CreateCompatibleDC(screen);
        var hb = bmp.GetHbitmap(Color.FromArgb(0)); var old = SelectObject(mem, hb);
        var pos = new PT { X = Pos.X, Y = Pos.Y }; var size = new SZ { W = sz.Width, H = sz.Height }; var src = new PT();
        var bl = new BLEND { Op = 0, Flags = 0, Alpha = Opacity255, Format = 1 };
        UpdateLayeredWindow(Handle, screen, ref pos, ref size, mem, ref src, 0, ref bl, 2);
        if (Private && !privOk) { EnsurePrivate(); privOk = GetWindowDisplayAffinity(Handle, out var af) && af == 0x11; }
        SelectObject(mem, old); DeleteObject(hb); DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen);
    }
    protected virtual float Radius(RectangleF card) => 5 * S;
    /// keep a window out of screenshots and recordings (test builds can turn this off to check the design)
    protected static void Hide(IntPtr h) {
#if DEBUG
        if (Environment.GetEnvironmentVariable("BEDROCK_SHOW_PRIVATE") == "1") return;
#endif
        if (!SetWindowDisplayAffinity(h, 0x11)) Store.Log($"overlay: exclude from capture failed ({Marshal.GetLastWin32Error()})");
    }
    /// private windows (toasts, REC timer) re-check after being drawn: Windows only keeps the setting on a shown window
    protected bool Private;
    protected void EnsurePrivate() {
        if (!Private || !IsHandleCreated) return;
#if DEBUG
        if (Environment.GetEnvironmentVariable("BEDROCK_SHOW_PRIVATE") == "1") return;
#endif
        if (GetWindowDisplayAffinity(Handle, out var a) && a == 0x11) return;
        Hide(Handle);
    }

    // ---- drawing helpers ----
    protected static GraphicsPath Round(RectangleF r, float rad) {
        var p = new GraphicsPath(); float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
        if (d < 1) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); p.CloseFigure();
        return p;
    }
    void Shadow(Graphics g, RectangleF r, float rad) {
        for (int i = 10; i >= 1; i--) {
            var grow = i * 1.6f * S;
            using var p = Round(new RectangleF(r.X - grow, r.Y - grow + 4 * S, r.Width + grow * 2, r.Height + grow * 2), rad + grow);
            using var b = new SolidBrush(Color.FromArgb(7 - (int)(i * 0.5), 0, 0, 0)); g.FillPath(b, p);
        }
    }
    protected void Card(Graphics g, RectangleF r, float rad) {
        using var p = Round(r, rad);
        // the card itself is solid so text is drawn against a real colour (clean edges, ClearType); the glass look
        // comes from the whole window's opacity instead
        using (var b = new SolidBrush(Color.FromArgb(255, 30, 31, 34))) g.FillPath(b, p);
        using (var hi = new Pen(Color.FromArgb(22, 255, 255, 255), 1f)) g.DrawLine(hi, r.X + rad, r.Y + 1.5f, r.Right - rad, r.Y + 1.5f);
        using var edge = Round(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), rad); // 1px line on the pixel grid
        using var pen = new Pen(Edge, 1f); g.DrawPath(pen, edge);
    }
    // Segoe UI is hinted for the pixel grid, so small text stays sharp on 1080p screens
    protected Font F(float px, FontStyle st = FontStyle.Regular) => st.HasFlag(FontStyle.Bold)
        ? new("Segoe UI Semibold", (float)Math.Round(px * S), st & ~FontStyle.Bold, GraphicsUnit.Pixel)
        : new("Segoe UI", (float)Math.Round(px * S), st, GraphicsUnit.Pixel);
    protected Font Mono(float px, FontStyle st = FontStyle.Bold) => new(st.HasFlag(FontStyle.Bold) ? "Cascadia Mono SemiBold" : "Cascadia Mono", (float)Math.Round(px * S), FontStyle.Regular, GraphicsUnit.Pixel);
    protected static readonly StringFormat Ell = new(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter, LineAlignment = StringAlignment.Center };
    protected static readonly StringFormat EllR = new(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter, Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
    protected static readonly StringFormat Mid = new(StringFormatFlags.NoWrap) { LineAlignment = StringAlignment.Center };
    protected void Text(Graphics g, string s, Font f, Color c, RectangleF r, StringFormat sf = null) { using var b = new SolidBrush(c); g.DrawString(s, f, b, new RectangleF(MathF.Round(r.X), MathF.Round(r.Y), MathF.Round(r.Width), MathF.Round(r.Height)), sf ?? Ell); }
    protected float W(Graphics g, string s, Font f) => g.MeasureString(s, f, PointF.Empty, StringFormat.GenericTypographic).Width;
    protected void Dot(Graphics g, Color c, float cx, float cy, float rad) { using var b = new SolidBrush(c); g.FillEllipse(b, cx - rad, cy - rad, rad * 2, rad * 2); }
    protected void Pill(Graphics g, RectangleF r, Color fill) { using var p = Round(r, 3 * S); using var b = new SolidBrush(fill); g.FillPath(b, p); }
    protected void LogoTile(Graphics g, RectangleF r) {
        using (var p = Round(r, 4 * S)) using (var b = new LinearGradientBrush(r, AccentDeep, Color.FromArgb(88, 50, 200), 45f)) g.FillPath(b, p);
        if (Logo != null) { var pad = r.Width * 0.2f; g.DrawImage(Logo, r.X + pad, r.Y + pad, r.Width - pad * 2, r.Height - pad * 2); }
    }
    protected void RecBadge(Graphics g, float x, float cy, string time, bool blink) {
        using var f = Mono(12f);
        var col = Recorder.PausedSince != null ? Warn : Rec; if (Recorder.PausedSince is DateTime ps) { time = "PAUSED " + Elapsed(DateTime.Now - ps)[3..]; blink = true; }
        var w = W(g, time, f) + 34 * S; var r = new RectangleF(x - w, cy - 12 * S, w, 24 * S);
        Pill(g, r, Color.FromArgb(46, col));
        Dot(g, Color.FromArgb(blink ? 255 : 110, col), r.X + 13 * S, cy, 4.5f * S);
        Text(g, time, f, Color.FromArgb(255, 205, 210), new RectangleF(r.X + 24 * S, r.Y, w, r.Height), Mid);
    }
    protected static string Elapsed(TimeSpan t) => $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
}

/// The panel shown during a verified pre-record. It is in the video on purpose: the live clock makes any cut show as
/// a jump, and the app list shows what was (and wasn't) running before the game started. Once the game has been in
/// front for 20 s it shrinks to a slim badge that keeps the clock on screen.
sealed class VerifiedPanel : GlassWindow {
    readonly JsonObject session; string gameExe;
    readonly DateTime start = DateTime.Now;
    Dictionary<int, Procs.Info> known;
    readonly List<(Procs.Info info, bool started, TimeSpan at)> events = new();
    readonly List<Procs.Info> snapshot;
    public readonly string SnapshotSha;
    bool compact; DateTime? gameSince; float morph = 0; // 0 = full panel, 1 = badge
    int view; bool touched; // 0 full, 1 corner bar, 2 hidden; touched = you changed it (no more automatic shrinking)
    readonly int autoShrink; // seconds the game must be in front before it shrinks; 0 = start small, -1 = never
    readonly List<(TimeSpan at, int view)> views = new();
    public static readonly string[] ViewNames = { "full panel", "corner bar", "hidden" };
    public string ViewName => ViewNames[view];
    /// full -> corner bar -> hidden -> full. Every change is written into the recording's proof, so a hidden
    /// stretch is a disclosed gap, not something that looks like a cut.
    public void Cycle() => SetView((view + 1) % 3, true);
    void SetView(int v, bool byUser) {
        if (v == view) return;
        view = v; touched |= byUser; views.Add((DateTime.Now - start, v));
        compact = v == 1;
        if (v == 2) { Opacity255 = 0; Render(); Hide(); return; }
        Opacity255 = 236; Place(); if (!Visible) Show(); Render();
    }
    readonly System.Threading.Timer poll;
    Image gameIcon;
    readonly Font fTitle, fSub, fCaps, fName, fBody, fSmall, fClock, fMonoS, fBadge;

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);

    /// the recording picked up a game after it started (you joined one): new name, icon, and "game in front" check
    public void GameChanged() {
        var g = session["game"] as JsonObject;
        gameExe = (string)g?["platform"] == "Roblox" ? "RobloxPlayerBeta.exe" : (string)g?["exe"] ?? gameExe;
        try { var ic = (string)g?["icon"]; var old = gameIcon; gameIcon = ic != null && File.Exists(ic) ? GlassWindow.LoadFree(ic) : null; old?.Dispose(); } catch { }
        if (Visible) Render();
    }
    public VerifiedPanel(JsonObject session, string gameExe, int autoShrink = 20) {
        this.session = session; this.gameExe = gameExe; this.autoShrink = autoShrink; Opacity255 = 236;
        fTitle = F(15, FontStyle.Bold); fSub = F(12); fCaps = F(11, FontStyle.Bold); fName = F(16, FontStyle.Bold); fBody = F(13);
        fSmall = F(12); fClock = Mono(26); fMonoS = Mono(11, FontStyle.Regular); fBadge = Mono(13);
        try { var ic = (string)session["game"]?["icon"]; if (ic != null && File.Exists(ic)) gameIcon = GlassWindow.LoadFree(ic); } catch { }
        known = Procs.Now();
        snapshot = known.Values.DistinctBy(x => x.Name.ToLowerInvariant()).OrderBy(x => x.Microsoft).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
        SnapshotSha = Recorder.Sha(string.Join("\n", snapshot.Select(x => $"{x.Name}|{x.Publisher}|{x.Signed}")));
        Place();
        Tick.Interval = 100; Tick.Start();
        poll = new System.Threading.Timer(_ => Poll(), null, 1500, 1500);
    }

    Rectangle Area => Screen.PrimaryScreen.WorkingArea;
    void Place() {
        var sz = Measure(); var wa = Area;
        Pos = compact ? new Point(wa.Right - sz.Width + (int)(M * 0.4f), wa.Bottom - sz.Height + (int)(M - 16 * S)) : new Point(wa.Right - sz.Width + (int)(M * 0.2f), wa.Top + (int)(4 * S));
    }
    float FullW => 372 * S;
    protected override Size Measure() {
        if (compact) return new Size((int)(BadgeW() + 2 * M), (int)(46 * S + M * 1.7f));
        // as tall as its content, never taller than the screen
        int apps = snapshot.Count(z => !z.Microsoft), ev = Math.Max(1, Math.Min(6, NewEvents().Count));
        float h = (18 + 52 + 84 + 40 + 36 + 26 + apps * 20 + 10 + 26 + ev * 20 + 16) * S;
        return new Size((int)(FullW + 2 * M), (int)Math.Min(h + M * 1.7f, Area.Height - 8 * S));
    }
    float BadgeW() => 470 * S;
    protected override float Radius(RectangleF card) => 5 * S;

    void Poll() {
        try {
            var now = Procs.Now(); var at = DateTime.Now - start;
            lock (events) {
                foreach (var (pid, i) in now) if (!known.ContainsKey(pid)) events.Add((i, true, at));
                foreach (var (pid, i) in known) if (!now.ContainsKey(pid)) events.Add((i, false, at));
            }
            known = now;
        } catch { }
    }
    protected override void Step() {
        if (touched || view != 0 || autoShrink < 0) return;
        if (autoShrink == 0) { SetView(1, false); return; }
        bool gameUp = false;
        try {
            GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
            using var p = Process.GetProcessById(pid);
            gameUp = string.Equals(p.ProcessName + ".exe", gameExe, StringComparison.OrdinalIgnoreCase);
        } catch { }
        if (gameUp) gameSince ??= DateTime.Now; else gameSince = null;
        if (gameSince != null && (DateTime.Now - gameSince.Value).TotalSeconds > autoShrink) SetView(1, false);
    }

    protected override void Draw(Graphics g, RectangleF c) {
        var now = DateTime.Now; var el = now - start; bool blink = (int)(el.TotalMilliseconds / 600) % 2 == 0;
        string sid = ((string)session["id"] ?? "").ToUpperInvariant();
        Card(g, c, Radius(c));
        if (compact) { DrawBadge(g, c, now, el, blink, sid); return; }

        float x = c.X + 20 * S, r = c.Right - 20 * S, y = c.Y + 18 * S;
        // header
        LogoTile(g, new RectangleF(x, y, 34 * S, 34 * S));
        Text(g, "Verified session", fTitle, Ink, new RectangleF(x + 46 * S, y - 1 * S, 200 * S, 20 * S));
        Text(g, "BEDROCK PRE-RECORD", fCaps, Accent, new RectangleF(x + 46 * S, y + 18 * S, 170 * S, 16 * S));
        RecBadge(g, r, y + 17 * S, Elapsed(el), blink);
        y += 52 * S;

        // game card
        var gc = new RectangleF(x, y, r - x, 70 * S);
        using (var p = Round(gc, 4 * S)) using (var b = new SolidBrush(Color.FromArgb(16, 255, 255, 255))) g.FillPath(b, p);
        var icon = new RectangleF(gc.X + 12 * S, gc.Y + 12 * S, 46 * S, 46 * S);
        if (gameIcon != null) { using var p = Round(icon, 4 * S); var st = g.Save(); g.SetClip(p); g.DrawImage(gameIcon, icon); g.Restore(st); }
        else { using var p = Round(icon, 4 * S); using var b = new SolidBrush(Color.FromArgb(40, Accent)); g.FillPath(b, p); Text(g, "▶", F(18, FontStyle.Bold), Accent, icon, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center }); }
        var game = session["game"] as JsonObject;
        float tx = icon.Right + 12 * S, tw = gc.Right - tx - 10 * S;
        Text(g, (string)game?["name"] ?? "Game not set", fName, Ink, new RectangleF(tx, gc.Y + 10 * S, tw, 22 * S));
        var line2 = game?["placeId"] != null ? $"{game["platform"] ?? "Roblox"}  ·  Place {game["placeId"]}" : ((string)game?["name"] ?? "Desktop") == "Desktop" ? "No game yet · picks it up when you join one" : (string)game?["platform"] ?? "Desktop";
        Text(g, line2, fSmall, Dim, new RectangleF(tx, gc.Y + 31 * S, tw, 16 * S));
        var user = (string)session["username"]; var mode = (string)session["usernameMode"]; var sha = (string)session["usernameSha256"] ?? "";
        var who = mode == "hide" || string.IsNullOrEmpty(user) && sha.Length == 0 ? "Player hidden" : mode == "hash" ? $"Player  {sha[..Math.Min(12, sha.Length)]}…  (hashed)" : $"Player  {user}";
        Text(g, who, fSmall, Dim, new RectangleF(tx, gc.Y + 47 * S, tw, 16 * S));
        y += 84 * S;

        // live clock (cuts show as jumps)
        Text(g, now.ToString("HH:mm:ss.f"), fClock, Ink, new RectangleF(x, y, 220 * S, 34 * S), Mid);
        Text(g, now.ToString("ddd d MMM yyyy"), fSmall, Dim, new RectangleF(r - 140 * S, y, 140 * S, 34 * S), EllR);
        y += 40 * S;
        float cx = x;
        foreach (var (k, v) in new[] { ("SESSION", sid), ("APPS", SnapshotSha[..8].ToUpperInvariant()) }) {
            using var fk = F(9.5f, FontStyle.Bold);
            float w = W(g, k, fk) + W(g, v, fMonoS) + 26 * S;
            Pill(g, new RectangleF(cx, y, w, 22 * S), Color.FromArgb(16, 255, 255, 255));
            Text(g, k, fk, Faint, new RectangleF(cx + 10 * S, y, 80 * S, 22 * S), Mid);
            Text(g, v, fMonoS, Ink, new RectangleF(cx + 14 * S + W(g, k, fk), y, 120 * S, 22 * S), Mid);
            cx += w + 8 * S;
        }
        y += 36 * S;

        // what was running
        var others = snapshot.Where(z => !z.Microsoft).ToList();
        Section(g, x, r, ref y, "RUNNING AT START", $"{others.Count} apps · {snapshot.Count - others.Count} Windows");
        var ev = NewEvents().TakeLast(6).ToList();
        float reserve = (10 + 26 + Math.Max(1, ev.Count) * 20 + 14) * S;
        int room = Math.Max(3, (int)((c.Bottom - y - reserve) / (20 * S)));
        for (int i = 0; i < others.Count; i++) {
            if (i == room - 1 && others.Count > room) { Text(g, $"+ {others.Count - i} more  ·  full list saved with the video", fSmall, Faint, new RectangleF(x, y, r - x, 20 * S)); y += 20 * S; break; }
            var pi = others[i];
            bool own = pi.Publisher.StartsWith("Bedrock");
            Dot(g, own ? Accent : pi.Signed ? Ok : Warn, x + 4 * S, y + 10 * S, 3.2f * S);
            Text(g, pi.Name, fBody, Ink, new RectangleF(x + 14 * S, y, (r - x) * 0.55f, 20 * S));
            Text(g, pi.Signed ? pi.Publisher : pi.Publisher + " · unsigned", fSmall, pi.Signed ? Faint : Warn, new RectangleF(x + (r - x) * 0.5f, y, (r - x) * 0.5f, 20 * S), EllR);
            y += 20 * S;
        }
        y += 10 * S;
        Section(g, x, r, ref y, "SINCE THE START", ev.Count == 0 ? "" : $"{ev.Count(z => z.started)} started");
        if (ev.Count == 0) { Dot(g, Ok, x + 4 * S, y + 10 * S, 3.2f * S); Text(g, "Nothing has started or stopped", fBody, Ok, new RectangleF(x + 14 * S, y, r - x, 20 * S)); }
        foreach (var z in ev) {
            Text(g, (z.started ? "+  " : "−  ") + z.info.Name, fBody, z.started ? Ink : Dim, new RectangleF(x, y, (r - x) - 60 * S, 20 * S));
            Text(g, $"{(int)z.at.TotalMinutes:00}:{z.at.Seconds:00}", fMonoS, Faint, new RectangleF(r - 60 * S, y, 60 * S, 20 * S), EllR);
            y += 20 * S;
        }
    }
    // programs that started/stopped, minus Windows and Bedrock's own helpers
    List<(Procs.Info info, bool started, TimeSpan at)> NewEvents() { lock (events) return events.Where(z => !z.info.Microsoft && !z.info.Publisher.StartsWith("Bedrock")).ToList(); }
    void Section(Graphics g, float x, float r, ref float y, string title, string right) {
        Text(g, title, fCaps, Faint, new RectangleF(x, y, 200 * S, 18 * S));
        if (right.Length > 0) Text(g, right, fSmall, Faint, new RectangleF(r - 200 * S, y, 200 * S, 18 * S), EllR);
        y += 22 * S;
        using var pen = new Pen(Color.FromArgb(18, 255, 255, 255), 1 * S); g.DrawLine(pen, x, y - 3 * S, r, y - 3 * S);
        y += 4 * S;
    }
    void DrawBadge(Graphics g, RectangleF c, DateTime now, TimeSpan el, bool blink, string sid) {
        float cy = c.Y + c.Height / 2, x = c.X + 8 * S;
        LogoTile(g, new RectangleF(x, cy - 15 * S, 30 * S, 30 * S)); x += 40 * S;
        var ps = Recorder.PausedSince;
        Dot(g, ps != null ? Warn : Color.FromArgb(blink ? 255 : 110, Rec), x + 4 * S, cy, 4.5f * S); x += 14 * S;
        Text(g, ps != null ? "PAUSED" : Elapsed(el), fBadge, ps != null ? Warn : Ink, new RectangleF(x, c.Y, 90 * S, c.Height), Mid); x += W(g, "00:00:00", fBadge) + 14 * S;
        using var sep = new Pen(Color.FromArgb(30, 255, 255, 255), 1 * S);
        g.DrawLine(sep, x, cy - 11 * S, x, cy + 11 * S); x += 12 * S;
        Text(g, now.ToString("HH:mm:ss.f"), fBadge, Dim, new RectangleF(x, c.Y, 110 * S, c.Height), Mid); x += W(g, "00:00:00.0", fBadge) + 14 * S;
        g.DrawLine(sep, x, cy - 11 * S, x, cy + 11 * S); x += 12 * S;
        using var fk = F(10, FontStyle.Bold);
        Text(g, "VERIFIED", fk, Accent, new RectangleF(x, c.Y, 70 * S, c.Height), Mid); x += W(g, "VERIFIED", fk) + 6 * S;
        Text(g, sid[..Math.Min(6, sid.Length)], fMonoS, Dim, new RectangleF(x, c.Y, 60 * S, c.Height), Mid);
        int n = NewEvents().Count(z => z.started);
        var tag = n == 0 ? "no new apps" : $"+{n} app{(n == 1 ? "" : "s")}";
        float tw = W(g, tag, fSmall) + 18 * S;
        var pr = new RectangleF(c.Right - tw - 12 * S, cy - 11 * S, tw, 22 * S);
        Pill(g, pr, Color.FromArgb(34, n == 0 ? Ok : Warn));
        Text(g, tag, fSmall, n == 0 ? Ok : Warn, new RectangleF(pr.X + 9 * S, pr.Y, tw, pr.Height), Mid);
    }

    public JsonObject Integrity() {
        JsonArray ev; lock (events) ev = new JsonArray(events.Select(x => (JsonNode)new JsonObject { ["t"] = Math.Round(x.at.TotalSeconds, 1), ["event"] = x.started ? "start" : "stop", ["name"] = x.info.Name, ["publisher"] = x.info.Publisher, ["signed"] = x.info.Signed }).ToArray());
        return new JsonObject {
            ["snapshotSha256"] = SnapshotSha,
            ["snapshot"] = new JsonArray(snapshot.Select(x => (JsonNode)new JsonObject { ["name"] = x.Name, ["publisher"] = x.Publisher, ["signed"] = x.Signed, ["windows"] = x.Microsoft }).ToArray()),
            ["events"] = ev,
            ["panel"] = new JsonArray(views.Select(x => (JsonNode)new JsonObject { ["t"] = Math.Round(x.at.TotalSeconds, 1), ["view"] = ViewNames[x.view] }).ToArray()),
        };
    }
    protected override void OnFormClosed(FormClosedEventArgs e) { poll.Dispose(); gameIcon?.Dispose(); base.OnFormClosed(e); }
}

/// Medal-style notice in the top-right corner. Never appears in recordings (excluded from capture). Slides in,
/// stacks with others, fades out.
sealed class Toast : GlassWindow {
    public enum Kind { Saved, Rec, Info, Warn }
    protected override bool Solid => true;
    protected override float Radius(RectangleF card) => 0;
    static readonly List<Toast> open = new();
    readonly string title, sub; readonly Kind kind;
    readonly DateTime born = DateTime.Now; readonly double life;
    float slot, slotNow = -1;
    readonly Font fT, fS;
    Toast(string title, string sub, Kind kind) {
        this.title = title; this.sub = sub; this.kind = kind;
        life = kind == Kind.Warn ? 4.5 : 2.8;
        fT = F(14, FontStyle.Bold); fS = F(12);
        Tick.Interval = 16; Tick.Start();
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Private = true; } // applied on first draw (a layered window isn't ready before)
    protected override Size Measure() => new((int)(344 * S + 2 * M), (int)(68 * S + M * 1.7f));
    protected override void Step() {
        var t = (DateTime.Now - born).TotalSeconds;
        double a = t < 0.18 ? t / 0.18 : t > life ? Math.Max(0, 1 - (t - life) / 0.3) : 1;
        if (a <= 0 && t > life) { Close(); return; }
        Opacity255 = (byte)(255 * Ease(a));
        int i = open.IndexOf(this); slot = Math.Max(0, i);
        slotNow = slotNow < 0 ? slot : slotNow + (slot - slotNow) * 0.25f;
        var wa = Screen.PrimaryScreen.WorkingArea; var sz = Measure();
        float slide = (float)(1 - Ease(Math.Min(1, t / 0.22))) * 40 * S;
        Pos = new Point((int)(wa.Right - sz.Width + M * 0.4f + slide), (int)(wa.Top + 46 * S + slotNow * 74 * S));
    }
    static double Ease(double x) => 1 - Math.Pow(1 - Math.Clamp(x, 0, 1), 3);
    protected override void Draw(Graphics g, RectangleF c) {
        Card(g, c, 0);
        var col = kind switch { Kind.Saved => Ok, Kind.Rec => Rec, Kind.Warn => Warn, _ => Accent };
        var tile = new RectangleF(c.X + 14 * S, c.Y + (c.Height - 40 * S) / 2, 40 * S, 40 * S);
        if (kind == Kind.Info) LogoTile(g, tile);
        else {
            using (var p = Round(tile, 4 * S)) using (var b = new SolidBrush(Color.FromArgb(40, col))) g.FillPath(b, p);
            float cx = tile.X + tile.Width / 2, cy = tile.Y + tile.Height / 2;
            using var pen = new Pen(col, 2.6f * S) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            if (kind == Kind.Saved) g.DrawLines(pen, new[] { new PointF(cx - 8 * S, cy), new PointF(cx - 2.5f * S, cy + 5.5f * S), new PointF(cx + 8.5f * S, cy - 6 * S) });
            else if (kind == Kind.Rec) { Dot(g, col, cx, cy, 7 * S); using var ring = new Pen(Color.FromArgb(90, col), 2 * S); g.DrawEllipse(ring, cx - 11 * S, cy - 11 * S, 22 * S, 22 * S); }
            else { g.DrawLine(pen, cx, cy - 8 * S, cx, cy + 2 * S); Dot(g, col, cx, cy + 7.5f * S, 1.8f * S); }
        }
        float tx = tile.Right + 13 * S, tw = c.Right - tx - 14 * S;
        bool two = !string.IsNullOrEmpty(sub);
        Text(g, title, fT, Ink, new RectangleF(tx, two ? c.Y + 13 * S : c.Y, tw, two ? 20 * S : c.Height));
        if (two) Text(g, sub, fS, Dim, new RectangleF(tx, c.Y + 34 * S, tw, 18 * S));
        // a thin bar showing how long it stays
        var t = (DateTime.Now - born).TotalSeconds;
        float left = (float)Math.Clamp(1 - t / life, 0, 1);
        using var bar = new SolidBrush(Color.FromArgb(110, col));
        g.FillRectangle(bar, c.X + 16 * S, c.Bottom - 3 * S, (c.Width - 32 * S) * left, 1.6f * S);
    }
    protected override void OnShown(EventArgs e) { open.Add(this); Step(); base.OnShown(e); }
    protected override void OnFormClosed(FormClosedEventArgs e) { open.Remove(this); base.OnFormClosed(e); }
    public static void Show(Form owner, string text, string sub = "", Kind kind = Kind.Info) {
        if (owner.InvokeRequired) { owner.BeginInvoke(() => Show(owner, text, sub, kind)); return; }
        while (open.Count >= 4) open[0].Close();
        new Toast(text, sub, kind).Show();
    }
}

/// a small "● REC 00:12:34" pill for normal recordings - only you see it (excluded from capture)
sealed class RecPill : GlassWindow {
    readonly DateTime since; readonly string label;
    protected override bool Solid => true;
    public RecPill(DateTime since, string label) { this.since = since; this.label = label; Tick.Interval = 250; Tick.Start(); }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Private = true; } // applied on first draw (a layered window isn't ready before)
    protected override Size Measure() => new((int)(176 * S + 2 * M), (int)(34 * S + M * 1.7f));
    protected override float Radius(RectangleF card) => 0;
    protected override void Step() { var wa = Screen.PrimaryScreen.WorkingArea; var sz = Measure(); Pos = new Point((int)(wa.Right - sz.Width + M * 0.4f), (int)(wa.Top - M * 0.3f + 6 * S)); }
    protected override void OnShown(EventArgs e) { Step(); base.OnShown(e); }
    protected override void Draw(Graphics g, RectangleF c) {
        Card(g, c, 0);
        var ps = Recorder.PausedSince;
        var el = DateTime.Now - (ps ?? since); bool blink = (int)(el.TotalMilliseconds / 600) % 2 == 0;
        float cy = c.Y + c.Height / 2;
        Dot(g, ps != null ? Warn : Color.FromArgb(blink ? 255 : 110, Rec), c.X + 17 * S, cy, 4.5f * S);
        using var f = F(10.5f, FontStyle.Bold); using var m = Mono(12.5f);
        Text(g, ps != null ? "PAUSED" : label, f, ps != null ? Warn : Color.FromArgb(255, 205, 210), new RectangleF(c.X + 28 * S, c.Y, 80 * S, c.Height), Mid);
        Text(g, Elapsed(el), m, Ink, new RectangleF(c.Right - 86 * S, c.Y, 80 * S, c.Height), Mid);
    }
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
        foreach (var (id, key) in new[] { (1, "hkClip"), (2, "hkRecord"), (3, "hkPre"), (4, "hkPanel"), (5, "hkPause") }) {
            UnregisterHotKey(h, id);
            var s = (string)cfg[key];
            r[key] = Parse(s, out var m, out var vk) && RegisterHotKey(h, id, m | 0x4000 /* no repeat */, vk);
        }
        return r;
    }
}
