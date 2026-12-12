using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Win32;

namespace Bedrock;

static class Program {
    static readonly string PipeName = "Bedrock.Open" + Store.Profile;

    [STAThread]
    static int Main(string[] args) {
        if (args.Length > 0 && args[0] == "--selftest") {
            var outp = args.FirstOrDefault(a => a.EndsWith(".txt")) ?? Path.Combine(Path.GetTempPath(), "bedrock-selftest.txt");
            try { File.WriteAllText(outp, SelfTest.Run(args.Contains("--bench"))); return 0; } catch (Exception e) { File.WriteAllText(outp, e.ToString()); return 1; }
        }
        if (args.Length > 0 && args[0] == "--register") { Assoc.Register(); return 0; }
        Harden.Early();
        string path = args.FirstOrDefault(a => !a.StartsWith("--"));
        using var mutex = new Mutex(true, @"Local\Bedrock.App" + Store.Profile, out bool first);
        if (!first) {
            try { using var c = new NamedPipeClientStream(".", PipeName, PipeDirection.Out); c.Connect(1500); var b = Encoding.UTF8.GetBytes(path ?? ""); c.Write(b); } catch { }
            return 0;
        }
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Directory.CreateDirectory(Store.Dir);
        Harden.LockFolder(Store.Dir);
        if (Vault.Init()) MainForm.AfterUnlock();
        try { Assoc.Register(); } catch { }
        Application.Run(new MainForm(path, PipeName));
        Sync.Stop();
        return 0;
    }
}

static class Assoc {
    [DllImport("shell32.dll")] static extern void SHChangeNotify(int e, uint f, IntPtr a, IntPtr b);
    public static void Register() {
        var exe = Environment.ProcessPath;
        var ico = Path.Combine(AppContext.BaseDirectory, "bedrock.ico");
        if (!File.Exists(ico)) ico = exe;
        bool changed = false;
        void Set(string ext, string prog, string desc) {
            using var cls = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + prog);
            var cmd = $"\"{exe}\" \"%1\"";
            using (var c = cls.CreateSubKey(@"shell\open\command")) if ((string)c.GetValue("") != cmd) { c.SetValue("", cmd); changed = true; }
            cls.SetValue("", desc);
            using (var i = cls.CreateSubKey("DefaultIcon")) i.SetValue("", ico);
            using var e = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ext);
            if ((string)e.GetValue("") != prog) { e.SetValue("", prog); changed = true; }
        }
        Set(".rock", "Bedrock.Rock", "Bedrock encrypted file");
        Set(".chain", "Bedrock.Chain", "Bedrock chain (encryption recipe)");
        if (changed) SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
    }
}

sealed class Job {
    public string Id = Guid.NewGuid().ToString("n")[..10];
    public string Title;
    public CancellationTokenSource Cts = new();
    public long LastPost;
}

sealed partial class MainForm : Form {
    readonly WebView2 web = new();
    CoreWebView2 core;
    readonly string startPath, pipeName;
    readonly ConcurrentDictionary<string, Job> jobs = new();
    string uiDir;

    public MainForm(string path, string pipe) {
        startPath = path; pipeName = pipe;
        Text = "Bedrock";
        BackColor = Color.FromArgb(30, 30, 30);
        MinimumSize = new Size(820, 520);
        StartPosition = FormStartPosition.CenterScreen;
        var wa = Screen.PrimaryScreen.WorkingArea;
        Size = new Size(Math.Min(wa.Width - 40, Math.Max(1100, wa.Width * 3 / 4)), Math.Min(wa.Height - 40, Math.Max(720, wa.Height * 4 / 5)));
        try { Icon = new Icon(Path.Combine(AppContext.BaseDirectory, "bedrock.ico")); } catch { }
        web.DefaultBackgroundColor = BackColor;
        web.Dock = DockStyle.Fill;
        Controls.Add(web);
        ApplyPadding();
        Load += async (_, _) => await Init();
        Resize += (_, _) => { ApplyPadding(); Post(new JsonObject { ["type"] = "max", ["max"] = WindowState == FormWindowState.Maximized }); };
        ListenPipe();
    }

    // ---------- frameless window that still snaps/resizes (same approach as WLE Files) ----------
    const int Grip = 5;
    void ApplyPadding() => Padding = WindowState == FormWindowState.Maximized ? Padding.Empty : new Padding(Grip);
    protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.Style |= 0x00040000 | 0x00020000 | 0x00010000 | 0x00080000 | 0x00C00000; return cp; } }
    protected override void OnHandleCreated(EventArgs e) {
        base.OnHandleCreated(e);
        int dark = 1; N.DwmSetWindowAttribute(Handle, 20, ref dark, 4);
        var m = new N.MARGINS { l = 1, r = 1, t = 1, b = 1 }; N.DwmExtendFrameIntoClientArea(Handle, ref m);
    }
    protected override void WndProc(ref Message m) {
        if (m.Msg == 0x0312) { var id = (int)m.WParam; Task.Run(() => HotKey(id)); return; }
        if (m.Msg == 0x83 && m.WParam != IntPtr.Zero) {
            if (WindowState == FormWindowState.Maximized) {
                var p = Marshal.PtrToStructure<N.NCCALCSIZE_PARAMS>(m.LParam);
                var wa = Screen.FromHandle(Handle).WorkingArea;
                p.r0 = new N.RECT { l = wa.Left, t = wa.Top, r = wa.Right, b = wa.Bottom };
                Marshal.StructureToPtr(p, m.LParam, false);
            }
            m.Result = IntPtr.Zero; return;
        }
        if (m.Msg == 0x84 && WindowState != FormWindowState.Maximized) {
            var pt = PointToClient(new Point((short)(m.LParam.ToInt64() & 0xFFFF), (short)((m.LParam.ToInt64() >> 16) & 0xFFFF)));
            bool l = pt.X < Grip, r = pt.X >= ClientSize.Width - Grip, t = pt.Y < Grip, b = pt.Y >= ClientSize.Height - Grip;
            m.Result = (IntPtr)(t && l ? 13 : t && r ? 14 : b && l ? 16 : b && r ? 17 : l ? 10 : r ? 11 : t ? 12 : b ? 15 : 1);
            return;
        }
        base.WndProc(ref m);
    }

    void ListenPipe() {
        new Thread(() => {
            while (true) {
                try {
                    using var s = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
                    s.WaitForConnection();
                    using var r = new StreamReader(s);
                    var p = r.ReadToEnd();
                    BeginInvoke(() => {
                        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                        Activate();
                        if (p.Length > 0) Post(new JsonObject { ["type"] = "open", ["path"] = p });
                    });
                } catch { Thread.Sleep(500); }
            }
        }) { IsBackground = true }.Start();
    }

    async Task Init() {
#if DEBUG
        var dbg = Environment.GetEnvironmentVariable("BEDROCK_DEBUG_PORT"); // test builds only - Release builds have no debug switch
#else
        string dbg = null;
#endif
        if (dbg == null) {
            Harden.ScrubEnvironment();
            if (!GuardDebugPort()) { Close(); return; }
        }
        var opts = new CoreWebView2EnvironmentOptions("--disable-features=msSmartScreenProtection,msWebOOUI --disable-background-networking" + (int.TryParse(dbg, out var port) ? $" --remote-debugging-port={port}" : ""));
        var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Store.Dir, "webview"), opts);
        var co = env.CreateCoreWebView2ControllerOptions();
        co.IsInPrivateModeEnabled = true; // no profile data (cache, storage) left on disk
        await web.EnsureCoreWebView2Async(env, co);
        core = web.CoreWebView2;
        // lock down every helper as it appears (rclone/ffprobe children included - they can carry tokens/paths)
        void Guard() { try { Harden.ProtectPids(Harden.Descendants().Concat(env.GetProcessInfos().Select(p => p.ProcessId)).Distinct()); } catch { } }
        Guard(); env.ProcessInfosChanged += (_, _) => { Guard(); Task.Delay(1500).ContinueWith(_ => Guard()); };
        var guardTimer = new System.Windows.Forms.Timer { Interval = 5000 }; guardTimer.Tick += (_, _) => Task.Run(Guard); guardTimer.Start();
        Harden.CaptureShield(Handle, (bool?)Store.Boot()["captureShield"] ?? true);
        Vault.Locked += () => { Store.Unload(); Post(new JsonObject { ["type"] = "locked" }); };
        Sync.Event = e => Post(new JsonObject { ["type"] = "sync", ["event"] = e });
        Peers.Event = e => Post(new JsonObject { ["type"] = "sync", ["event"] = e });
        var diskTimer = new System.Windows.Forms.Timer { Interval = 3 * 60_000 }; diskTimer.Tick += (_, _) => OffloadCheck(); diskTimer.Start();
        var shareTimer = new System.Windows.Forms.Timer { Interval = 10 * 60_000 }; shareTimer.Tick += (_, _) => Task.Run(() => { try { Shares.Sweep(); } catch { } }); shareTimer.Start();
        Vault.Locked += CloudPlayer.CloseAll; // nothing decrypted stays in memory once locked
        Recorder.CanUseCloud = () => (bool?)Recorder.Cfg["offload"] == true && Cloud.Remotes().OfType<JsonObject>().Any(r => (string)r["type"] != "alias");
        Recorder.UploadPart = info => UploadPart(info);
        Recorder.Event = e => {
            Post(new JsonObject { ["type"] = "rec", ["event"] = e });
            if ((string)e["type"] == "recSaved" && Vault.Unlocked && Backup.On) { var sid = (string)e["session"]["id"]; Task.Run(() => { try { BackupSession(sid); } catch (Exception ex) { BeginInvoke(() => Toast.Show(this, "Backup didn't start", ex.Message, Toast.Kind.Warn)); } }); }
            if ((string)e["type"] == "recSaved") OffloadCheck();
            if ((string)e["type"] == "recSaved") { var ses = (JsonObject)e["session"]; var secs = (int)((double?)ses["duration"] ?? 0); Toast.Show(this, (string)ses["mode"] == "clip" ? "Clip saved" : (string)ses["mode"] == "prerecord" ? "Verified session saved" : "Recording saved", $"{ses["game"]?["name"] ?? "Desktop"} · {secs / 60}:{secs % 60:00}", Toast.Kind.Saved); }
            if ((string)e["type"] == "recError") Toast.Show(this, "Recording stopped", (string)e["error"], Toast.Kind.Warn);
            if ((string)e["type"] == "recPart") {
                var st = (string)e["state"];
                if (st == "inCloud") Toast.Show(this, $"Part {e["n"]} is in {e["remote"]}", $"Freed {Fmt((long?)e["size"] ?? 0)} · {((bool?)e["saved"] == true ? "the recording is complete" : "still recording")}", Toast.Kind.Saved);
                else if (st == "kept") Toast.Show(this, $"Part {e["n"]} stayed on this PC", (string)e["error"], Toast.Kind.Warn);
            }
            if ((string)e["type"] == "diskLow") Toast.Show(this, "Disk almost full", (bool?)e["cloud"] == true ? "Moving the recording so far to the cloud as it goes" : $"{Fmt((long?)e["free"] ?? 0)} free · connect a cloud, or the recording stops before the disk fills", Toast.Kind.Warn);
            if ((string)e["type"] == "diskFull" && Recorder.Recording && Interlocked.Exchange(ref diskStop, 1) == 0) {
                Task.Run(() => { try { var p = panel; StopRec(p == null ? null : new JsonObject { ["integrity"] = p.Integrity(), ["stoppedBy"] = "disk full" }, p); } catch (Exception ex) { Store.Log("disk stop: " + ex.Message); } finally { diskStop = 0; } });
                BeginInvoke(() => Toast.Show(this, "Stopped: the disk is full", "The recording so far is saved", Toast.Kind.Warn));
            }
            if ((string)e["type"] == "recGame") {
                var how = (string)e["how"];
                if (how == "joined") Toast.Show(this, "Recording " + (string)e["game"], "Picked up when you joined - saved under this game", Toast.Kind.Rec);
                BeginInvoke(() => panel?.GameChanged());
            }
            BeginInvoke(UpdateTray);
        };
        MapMedia();
        if (Vault.Unlocked) BeginInvoke(() => { RegisterKeys(); if ((bool?)Recorder.Cfg["buffer"] == true) Task.Run(() => { try { Recorder.EnsureEngine(); } catch (Exception ex) { Store.Log("buffer: " + ex.Message); } }); });
        Microsoft.Win32.SystemEvents.SessionSwitch += (_, e) => { if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionLock && Vault.Unlocked && ((bool?)Store.Settings["lockWithWindows"] ?? true) && Vault.HasPassword) Vault.Lock(); };
        FormClosing += (_, e) => {
            // keep recording / the replay buffer going in the tray when the window is closed
            if (!quitting && e.CloseReason == CloseReason.UserClosing && Recorder.Running) { e.Cancel = true; Hide(); UpdateTray(); Toast.Show(this, "Still recording in the tray", "Right-click the tray icon to stop or quit"); return; }
            try { if (Recorder.Recording) Recorder.Stop(); } catch { }
            Recorder.StopEngine();
            if (tray != null) tray.Visible = false;
        };
        FormClosing += (_, _) => { try { if ((bool?)Store.Settings["clearTempOnExit"] ?? true) { var d = Path.Combine(Store.TempDir, "out"); if (Directory.Exists(d)) Directory.Delete(d, true); } } catch { } };
        var st = core.Settings;
        st.AreDefaultContextMenusEnabled = false; st.IsStatusBarEnabled = false; st.IsZoomControlEnabled = false;
        st.IsGeneralAutofillEnabled = false; st.IsPasswordAutosaveEnabled = false; st.AreBrowserAcceleratorKeysEnabled = false;
        st.AreDevToolsEnabled = true;
        uiDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "ui"));
        if (!Directory.Exists(uiDir)) uiDir = Path.Combine(AppContext.BaseDirectory, "ui");
        core.SetVirtualHostNameToFolderMapping("bedrock.app", uiDir, CoreWebView2HostResourceAccessKind.Deny);
        // recordings played straight from a cloud: answered here from memory (no local server, no port)
        core.AddWebResourceRequestedFilter("https://stream.bedrock/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) => {
            var uri = new Uri(e.Request.Uri); var rock = System.IO.Path.GetFileNameWithoutExtension(uri.AbsolutePath);
#if DEBUG
            Store.Log($"stream req {e.Request.Method} {(e.Request.Headers.Contains("Range") ? e.Request.Headers.GetHeader("Range") : "-")} known={CloudPlayer.Get(rock) != null}");
#endif
            var cp = CloudPlayer.Get(rock);
            if (cp == null) { e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", ""); return; }
            long from = 0; long? to = null;
            var rh = e.Request.Headers.Contains("Range") ? e.Request.Headers.GetHeader("Range") : null;
            var m = rh == null ? null : System.Text.RegularExpressions.Regex.Match(rh, @"bytes=(\d+)-(\d*)");
            if (m?.Success == true) { from = long.Parse(m.Groups[1].Value); if (m.Groups[2].Value.Length > 0) to = long.Parse(m.Groups[2].Value); }
            var def = e.GetDeferral();
            Task.Run(() => {
                byte[] data = null; string err = null;
                try { int max = (int)(to is long tt ? Math.Clamp(tt - from + 1, 1, 4L << 20) : 4L << 20); /* "bytes=N-" = as much as we like */ data = cp.Read(from, max); } catch (Exception ex) { err = ex.Message; }
                BeginInvoke(() => {
                    try {
                        if (data == null) e.Response = env.CreateWebResourceResponse(null, 503, "Unavailable", "");
                        else {
                            var end = from + data.Length - 1;
                            e.Response = env.CreateWebResourceResponse(new MemoryStream(data), 206, "Partial Content",
                                $"Content-Type: video/mp4\r\nAccept-Ranges: bytes\r\nContent-Length: {data.Length}\r\nContent-Range: bytes {from}-{end}/{cp.Size}\r\nCache-Control: no-store\r\nAccess-Control-Allow-Origin: https://bedrock.app\r\nAccess-Control-Expose-Headers: Content-Range");
                        }
                    } finally { def.Complete(); }
                    if (err != null) Store.Log("stream: " + err);
                });
            });
        };
        core.WebMessageReceived += OnMessage;
        core.NewWindowRequested += (_, e) => { e.Handled = true; Open(e.Uri); };
        core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith("https://bedrock.app/")) { e.Cancel = true; Open(e.Uri); } };
        core.Navigate("https://bedrock.app/index.html");
    }

    // ---------- recording glue ----------
    bool quitting; NotifyIcon tray; VerifiedPanel panel;
    RecPill pill;
    void UpdateTray() {
        // the private REC timer for normal recordings (verified ones have their own on-screen panel)
        bool want = Recorder.Recording && Recorder.Mode != "prerecord" && Recorder.Since != null;
        if (want && pill == null) { pill = new RecPill(Recorder.Since.Value, "REC"); pill.Show(); }
        else if (!want && pill != null) { pill.Close(); pill = null; }
        if (!Recorder.Running) { if (tray != null) tray.Visible = false; return; }
        if (tray == null) {
            tray = new NotifyIcon { Icon = Icon, Text = "Bedrock" };
            var menu = new ContextMenuStrip();
            menu.Items.Add("Open Bedrock", null, (_, _) => { Show(); WindowState = FormWindowState.Normal; Activate(); });
            menu.Items.Add("Save clip", null, (_, _) => Task.Run(() => HotKey(1)));
            menu.Items.Add("Start / stop recording", null, (_, _) => Task.Run(() => HotKey(2)));
            menu.Items.Add("Pause / resume recording", null, (_, _) => Task.Run(() => { try { TogglePause(null); } catch { } }));
            menu.Items.Add("Verified panel: full / bar / hidden", null, (_, _) => BeginInvoke(CyclePanel));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quit", null, (_, _) => { quitting = true; Close(); });
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += (_, _) => { Show(); WindowState = FormWindowState.Normal; Activate(); };
        }
        tray.Text = Recorder.Recording ? "Bedrock - recording" : "Bedrock - replay buffer on";
        tray.Visible = true;
    }
    JsonObject hkState = new();
    void RegisterKeys() { hkState = Hotkeys.Register(Handle, Recorder.Cfg); }
    void MapMedia() {
        try {
            var dir = (string)Recorder.Cfg["dir"]; Directory.CreateDirectory(dir);
            core?.SetVirtualHostNameToFolderMapping("media.bedrock", dir, CoreWebView2HostResourceAccessKind.Allow);
            var th = Path.Combine(Store.Dir, "thumbs"); Directory.CreateDirectory(th);
            core?.SetVirtualHostNameToFolderMapping("thumbs.bedrock", th, CoreWebView2HostResourceAccessKind.Allow);
        } catch (Exception e) { Store.Log("media map: " + e.Message); }
    }
    // hotkeys answer straight away (toast first); starting, stopping and saving happen off the UI thread, so a
    // long recording never freezes Bedrock while it's being finished
    volatile bool starting;
    void HotKey(int id) {
        if (!Vault.Unlocked) { Toast.Show(this, "Bedrock is locked", "Unlock it to record", Toast.Kind.Warn); return; }
        var c = Recorder.Cfg;
        void Bg(Action a, string what) => Task.Run(() => { try { a(); } catch (Exception e) { BeginInvoke(() => Toast.Show(this, what, e.Message, Toast.Kind.Warn)); } });
        if (id == 4) { CyclePanel(); return; }
        if (id == 5) { Bg(() => TogglePause(null), "Couldn't pause"); return; }
        if (id == 1) {
            if (!Recorder.Running) { Toast.Show(this, "Replay buffer is off", "Turn it on in Bedrock → Record", Toast.Kind.Warn); return; }
            Toast.Show(this, "Saving clip…", $"Last {c["bufferMin"]} minutes", Toast.Kind.Rec);
            Bg(() => Recorder.SaveClip((double?)c["bufferMin"] ?? 5, Recorder.GuessGame(), AutoMeta()), "Couldn't save the clip");
            return;
        }
        if (id is not (2 or 3)) return;
        if (starting) return; // already on its way
        if (Recorder.Recording) {
            var p = panel; var integrity = p == null ? null : new JsonObject { ["integrity"] = p.Integrity() };
            Toast.Show(this, "Stopped", "Saving in the background - you can start another one", Toast.Kind.Rec);
            Bg(() => StopRec(integrity, p), "Couldn't save the recording");
            return;
        }
        starting = true;
        bool verified = id == 3;
        Toast.Show(this, verified ? "Verified pre-record" : "Recording", verified ? $"{c["hkPanel"]} shrinks or hides the panel" : $"{c["hkRecord"]} again to stop", Toast.Kind.Rec);
        Bg(() => { try { StartRec(verified ? "prerecord" : "fast", Recorder.GuessGame(), AutoMeta()); } finally { starting = false; } }, "Couldn't record");
    }
    void TogglePause(string reason) {
        var c = Recorder.Cfg;
        if (!Recorder.Recording) { Toast.Show(this, "Not recording", "Nothing to pause", Toast.Kind.Info); return; }
        if (Recorder.PausedSince is DateTime since) {
            Recorder.Resume();
            Toast.Show(this, "Recording again", $"Break was {(int)(DateTime.Now - since).TotalMinutes} min · noted in the video", Toast.Kind.Rec);
        } else {
            Recorder.Pause(reason);
            Toast.Show(this, "Paused", $"{c["hkPause"]} to resume · say what the break is for in Bedrock", Toast.Kind.Info);
        }
        BeginInvoke(UpdateTray);
    }
    void CyclePanel() {
        if (InvokeRequired) { BeginInvoke(CyclePanel); return; } // the panel is a window: only its own thread may touch it
        if (panel == null || panel.IsDisposed) { Toast.Show(this, "No verified recording running", $"Start one with {Recorder.Cfg["hkPre"]}", Toast.Kind.Info); return; }
        panel.Cycle();
        Toast.Show(this, "Verified panel: " + panel.ViewName, panel.ViewName == "hidden" ? "Noted in the recording's proof as a hidden stretch" : $"{Recorder.Cfg["hkPanel"]} to change", Toast.Kind.Info);
    }
    JsonObject AutoMeta() {
        var c = Recorder.Cfg; var m = new JsonObject { ["usernameMode"] = (string)c["usernameMode"] };
        { var r = Roblox.Current(); var u = (string)r["username"] ?? (string)c["username"]; if (u != null) m["username"] = u; // dropped at the end unless "show"
          if (r["userId"] != null) m["userId"] = r["userId"].DeepClone(); } // only used to tell accounts apart, never stored
        return m;
    }
    JsonObject StartRec(string mode, JsonObject game, JsonObject meta) {
        if (mode != "prerecord") { var r = Recorder.Start(mode, game, meta); BeginInvoke(UpdateTray); return r; }
        // verified: the panel goes up first and the recording starts on the next 4-second piece, so the very first
        // frame of the video already shows it
        if (game != null) { Store.Settings["rec"]["lastGame"] = game.DeepClone(); Store.SaveSettings(); }
        var exe = (string)game?["platform"] == "Roblox" ? "RobloxPlayerBeta.exe" : (string)game?["exe"] ?? "";
        var shown = Recorder.Preview(mode, game, meta);
        Invoke(() => {
            panel?.Close(); panel = new VerifiedPanel(shown, exe, (int?)Recorder.Cfg["panelAuto"] ?? 20); panel.Show();
        });
        try {
            var s = Recorder.Start(mode, game, meta, shown, nextPiece: true);
            BeginInvoke(UpdateTray);
            return s;
        } catch { Invoke(() => { panel?.Close(); panel = null; }); throw; }
    }
    JsonObject StopRec() { var p = panel; return StopRec(p == null ? null : new JsonObject { ["integrity"] = p.Integrity() }, p); }
    JsonObject StopRec(JsonObject extra, VerifiedPanel p) {
        // the panel stays on screen until the last frame is written, then goes; the file is finished after that
        var r = Recorder.Stop(extra, () => { if (p != null) BeginInvoke(() => { p.Close(); if (panel == p) panel = null; }); BeginInvoke(UpdateTray); });
        BeginInvoke(UpdateTray);
        return r;
    }

    /// false = quit. Runs before any page (or decrypted data) exists.
    bool GuardDebugPort() {
        var x = Harden.DebugExposure();
        if (!x.Exposed) return true;
        var fix = new TaskDialogButton("Protect Bedrock") { };
        var once = new TaskDialogButton("Open anyway this time");
        var quit = new TaskDialogButton("Quit");
        var page = new TaskDialogPage {
            Caption = "Bedrock", Icon = TaskDialogIcon.ShieldWarningYellowBar,
            Heading = "A setting on this PC opens a debug port in apps like Bedrock",
            Text = $"A Windows policy ({x.Hive}\\...\\WebView2\\AdditionalBrowserArguments) adds \"{x.Args}\" to every WebView2 app. While it's on, any program on this PC could connect to that port and read what Bedrock shows - including decrypted notes.\n\n"
                 + "\"Protect Bedrock\" asks Windows for admin permission once and gives Bedrock its own entry, so the port stays closed for Bedrock. Other apps (like Seelen) are not changed.",
            Buttons = { fix, once, quit }, DefaultButton = fix,
        };
        var r = TaskDialog.ShowDialog(this, page);
        if (r == quit) return false;
        if (r == once) return true;
        Harden.WriteOverride(x.Hive);
        var after = Harden.DebugExposure();
        if (!after.Exposed) { MessageBox.Show(this, "Done - the debug port is closed for Bedrock.", "Bedrock", MessageBoxButtons.OK, MessageBoxIcon.Information); return true; }
        var rm = new TaskDialogButton("Remove it for all apps");
        var keep = new TaskDialogButton("Open anyway");
        var page2 = new TaskDialogPage { Caption = "Bedrock", Icon = TaskDialogIcon.ShieldErrorRedBar, Heading = "Bedrock's own entry wasn't enough",
            Text = "The global setting still applies. Remove it for every app? (Anything that relied on attaching a debugger to WebView2 apps, like a developer tool, would stop working.)", Buttons = { rm, keep, quit } };
        var r2 = TaskDialog.ShowDialog(this, page2);
        if (r2 == quit) return false;
        if (r2 == rm) Harden.RemoveGlobal(after.Hive);
        return true;
    }

    static void Open(string uri) { if (uri.StartsWith("https://") || uri.StartsWith("http://")) Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }

    void Post(JsonNode o) {
        var json = o.ToJsonString();
        if (IsDisposed) return;
        if (InvokeRequired) BeginInvoke(() => core?.PostWebMessageAsJson(json)); else core?.PostWebMessageAsJson(json);
    }
    void Reply(JsonNode id, bool ok, JsonNode data, string error = null) =>
        Post(new JsonObject { ["type"] = "reply", ["id"] = id?.DeepClone(), ["ok"] = ok, ["data"] = data, ["error"] = error });

    void OnMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e) {
        JsonObject msg;
        try { msg = JsonNode.Parse(e.WebMessageAsJson) as JsonObject; } catch { return; }
        if (msg == null) return;
        string cmd = (string)msg["cmd"]; var id = msg["_rid"]; // request id (commands use "id" for rocks/chains)
        var dropped = new JsonArray();
        if (e.AdditionalObjects != null) foreach (var o in e.AdditionalObjects) if (o is CoreWebView2File f) dropped.Add(f.Path);
        try {
            switch (cmd) {
                case "drag": N.ReleaseCapture(); N.SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); return;
                case "min": WindowState = FormWindowState.Minimized; return;
                case "max": WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; return;
                case "close": Close(); return;
                case "dropped": Reply(id, true, dropped); return;
                case "copy": Clipboard.SetText((string)msg["text"]); Reply(id, true, null); return;
                case "clipGet": Reply(id, true, Clipboard.ContainsText() ? Clipboard.GetText() : ""); return;
                case "pickFiles": {
                    using var d = new OpenFileDialog { Multiselect = (bool?)msg["multi"] ?? true, Filter = (string)msg["filter"] ?? "All files|*.*", Title = (string)msg["title"] ?? "Pick files" };
                    Reply(id, true, d.ShowDialog(this) == DialogResult.OK ? new JsonArray(d.FileNames.Select(x => (JsonNode)x).ToArray()) : new JsonArray()); return;
                }
                case "pickFolder": {
                    using var d = new FolderBrowserDialog { Description = (string)msg["title"] ?? "Pick a folder", UseDescriptionForTitle = true };
                    Reply(id, true, d.ShowDialog(this) == DialogResult.OK ? d.SelectedPath : null); return;
                }
                case "pickSave": {
                    using var d = new SaveFileDialog { FileName = (string)msg["name"] ?? "", Filter = (string)msg["filter"] ?? "All files|*.*", Title = (string)msg["title"] ?? "Save" };
                    Reply(id, true, d.ShowDialog(this) == DialogResult.OK ? d.FileName : null); return;
                }
                case "reveal": { var p = (string)msg["path"]; if (File.Exists(p)) Process.Start("explorer.exe", $"/select,\"{p}\""); else if (Directory.Exists(p)) Process.Start("explorer.exe", $"\"{p}\""); Reply(id, true, null); return; }
                case "openPath": { var p = (string)msg["path"]; if (File.Exists(p) || Directory.Exists(p)) Process.Start(new ProcessStartInfo(p) { UseShellExecute = true }); Reply(id, true, null); return; }
                case "openUrl": Open((string)msg["url"]); Reply(id, true, null); return;
                case "ready":
                    if (!string.IsNullOrEmpty(startPath)) Post(new JsonObject { ["type"] = "open", ["path"] = startPath });
                    return;
            }
        } catch (Exception ex) { Reply(id, false, null, ex.Message); return; }
        Task.Run(() => {
            try { Reply(id, true, Command(cmd, msg)); }
            catch (BedrockError ex) { Reply(id, false, null, ex.Message); }
            catch (Exception ex) { Store.Log(cmd + ": " + ex); Reply(id, false, null, ex.Message); }
        });
    }

    // ---------- jobs ----------
    JsonObject StartJob(string title, Func<Job, JsonNode> work) {
        var j = new Job { Title = title };
        jobs[j.Id] = j;
        Post(new JsonObject { ["type"] = "job", ["id"] = j.Id, ["title"] = title, ["state"] = "running", ["stage"] = "Starting" });
        Task.Run(() => {
            try {
                var r = work(j);
                Post(new JsonObject { ["type"] = "job", ["id"] = j.Id, ["title"] = title, ["state"] = "done", ["result"] = r });
            } catch (OperationCanceledException) {
                Post(new JsonObject { ["type"] = "job", ["id"] = j.Id, ["title"] = title, ["state"] = "cancelled" });
            } catch (Exception ex) {
                if (ex is not BedrockError) Store.Log(title + ": " + ex);
                Post(new JsonObject { ["type"] = "job", ["id"] = j.Id, ["title"] = title, ["state"] = "error", ["error"] = ex is AggregateException a ? a.InnerException?.Message : ex.Message });
            } finally { jobs.TryRemove(j.Id, out _); }
        });
        return new JsonObject { ["job"] = j.Id };
    }
    void Progress(Job j, string stage, long done = 0, long total = 0, bool force = false) {
        long now = Environment.TickCount64;
        if (!force && now - j.LastPost < 120 && done < total) return;
        j.LastPost = now;
        Post(new JsonObject { ["type"] = "job", ["id"] = j.Id, ["title"] = j.Title, ["state"] = "running", ["stage"] = stage, ["done"] = done, ["total"] = total });
    }

    static KeyMaterial Keys(JsonObject m) {
        var k = new KeyMaterial { Password = (string)m["password"] ?? "" };
        if (m["keyfiles"] is JsonArray a) foreach (var f in a) k.Keyfiles.Add((string)f);
        return k;
    }
    static JsonNode ChainNode(Recipe r) {
        var n = JsonNode.Parse(r.ToJson()) as JsonObject;
        n["hasPepper"] = r.Pepper != null; n.Remove("pepper");
        return n;
    }
    static JsonObject bench;

    public static void AfterUnlock() {
        Store.Load();
        Sessions.Flush();
        Task.Run(() => { try { Shares.Sweep(); } catch { } });
        Task.Run(() => { try { var n = Sessions.Tidy(); if (n > 0) Store.Log($"recordings: moved {n} into the Games folder"); } catch { } });
        Peers.Start();
        Cloud.EnsureEncrypted();
        try { if ((bool?)Store.Settings["sync"]?["enabled"] == true) Sync.Start(); } catch (Exception e) { Store.Log("sync: " + e.Message); }
    }

    static readonly HashSet<string> OpenWhileLocked = new() { "init", "unlock", "unlockWindows", "security" };

    JsonNode Command(string cmd, JsonObject m) {
        if (!Vault.Unlocked && !OpenWhileLocked.Contains(cmd)) throw new BedrockError("LOCKED:Bedrock is locked.");
        switch (cmd) {
            case "unlock":
                if (!Vault.TryUnlock((string)m["password"] ?? "")) throw new BedrockError("Wrong password.");
                AfterUnlock(); return true;
            case "unlockWindows":
                if (!Vault.Init()) throw new BedrockError("Windows can't open this vault - it needs the password.");
                AfterUnlock(); return true;
            case "lock": Vault.Lock(); return true;
            case "setPassword": Vault.SetPassword((string)m["password"], (bool?)m["keepWindows"] ?? false); return Security();
            case "removePassword": Vault.SetPassword(null, true); return Security();
            case "security": return Security();
            case "captureShield": { bool on = (bool)m["on"]; Store.Settings["captureShield"] = on; Store.SaveSettings(); Invoke(() => Harden.CaptureShield(Handle, on)); return Security(); }
            // ---- notes ----
            case "notes": return new JsonArray(Store.Notes.Values.Where(n => (bool?)n["deleted"] != true).Select(n => (JsonNode)n.DeepClone()).ToArray());
            case "noteSave": {
                var n = (JsonObject)m["note"].DeepClone();
                n["updated"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                n["created"] ??= n["updated"].DeepClone();
                var saved = Store.SaveNote(n).DeepClone(); Peers.Soon();
                return saved;
            }
            case "notesSaveMany": {
                int c = 0;
                foreach (var x in ((JsonArray)m["notes"]).OfType<JsonObject>()) { var n = (JsonObject)x.DeepClone(); n["updated"] ??= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); n["created"] ??= n["updated"].DeepClone(); Store.SaveNote(n); c++; }
                Peers.Soon();
                return c;
            }
            case "noteDelete": Store.DeleteNote((string)m["id"]); Peers.Soon(); return true;
            case "importScan": return Importer.Scan(((JsonArray)m["paths"]).Select(x => (string)x));
            case "noteExport": {
                var dir = (string)m["dir"]; Directory.CreateDirectory(dir); int c = 0;
                foreach (var id in ((JsonArray)m["ids"]).Select(x => (string)x)) {
                    if (!Store.Notes.TryGetValue(id, out var n) || (bool?)n["deleted"] == true) continue;
                    var sub = ((string)n["folder"] ?? "").Replace('/', Path.DirectorySeparatorChar).Trim(Path.DirectorySeparatorChar);
                    var d = Path.Combine(dir, string.Join(Path.DirectorySeparatorChar, sub.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Select(Safe)));
                    Directory.CreateDirectory(d);
                    var fm = new StringBuilder("---\n");
                    fm.Append($"title: \"{((string)n["title"] ?? "").Replace("\"", "\\\"")}\"\n");
                    if (n["tags"] is JsonArray tg && tg.Count > 0) fm.Append("tags: [" + string.Join(", ", tg.Select(t => (string)t)) + "]\n");
                    fm.Append($"created: {DateTimeOffset.FromUnixTimeMilliseconds((long?)n["created"] ?? 0):s}\nupdated: {DateTimeOffset.FromUnixTimeMilliseconds((long?)n["updated"] ?? 0):s}\n---\n\n");
                    File.WriteAllText(Unique(Path.Combine(d, Safe((string)n["title"] ?? "Untitled") + ".md")), fm + ((string)n["body"] ?? ""));
                    c++;
                }
                return c;
            }
            // ---- phone link ----
            case "syncSettings": {
                var sy = (JsonObject)Store.Settings["sync"];
                foreach (var k in new[] { "enabled", "port", "host", "extPort", "localPort" }) if (m[k] != null) sy[k] = m[k].DeepClone();
                Store.SaveSettings();
                if ((bool?)sy["enabled"] == true) Sync.Start(); else Sync.Stop();
                return SyncState();
            }
            case "syncState": return SyncState();
            case "routeTest": return Sync.TestRoute().GetAwaiter().GetResult();
            case "pairCancel": Sync.CancelPairing(); return true;
            case "pairStart": {
                var p = Sync.NewPairing();
                Store.Settings["sync"]["enabled"] = true; Store.SaveSettings();
                p["qr"] = Qr((string)p["link"], true); p["state"] = SyncState();
                return p;
            }
            case "deviceForget": Sync.Forget((string)m["id"]); return SyncState();
            // ---- other computers ----
            case "peers": return Peers.List();
            case "peerAdd": Peers.Pair((string)m["link"] ?? "").GetAwaiter().GetResult(); return Peers.List();
            case "peerRemove": Peers.Remove((string)m["id"]).GetAwaiter().GetResult(); return Peers.List();
            case "peerSync": Peers.SyncAll().GetAwaiter().GetResult(); return Peers.List();
            case "peerSessions": return Peers.Sessions().GetAwaiter().GetResult();
            case "peerThumb": return Peers.Thumb((string)m["peer"], (string)m["id"]).GetAwaiter().GetResult();
            // ---- recording ----
            case "recState": { var st = Recorder.State(); var cfg = (JsonObject)Recorder.Cfg.DeepClone(); cfg.Remove("accountKey"); if (cfg["backup"] is JsonObject bk) bk.Remove("key"); st["cfg"] = cfg; st["hotkeys"] = hkState.DeepClone(); st["game"] = Recorder.GuessGame(); st["roblox"] = Roblox.Current(); return st; }
            case "recSettings": {
                var c = Recorder.Cfg; bool wasBuffer = (bool?)c["buffer"] ?? false; var oldDir = (string)c["dir"];
                foreach (var (k, v) in (JsonObject)m["settings"]) if (k is "dir" or "fps" or "quality" or "bufferMin" or "buffer" or "desktopAudio" or "mic" or "monitor" or "encoder" or "hkClip" or "hkRecord" or "hkPre" or "hkPanel" or "hkPause" or "panelAuto" or "offload" or "offloadGb" or "usernameMode" or "username") c[k] = v?.DeepClone();
                Store.SaveSettings();
                Invoke(RegisterKeys);
                if ((string)c["dir"] != oldDir) Invoke(MapMedia);
                bool nowBuffer = (bool?)c["buffer"] ?? false;
                bool restart = Recorder.Running && !Recorder.Recording && ((JsonObject)m["settings"]).Any(kv => kv.Key is "fps" or "quality" or "desktopAudio" or "mic" or "monitor" or "encoder");
                if (restart || (wasBuffer && !nowBuffer && !Recorder.Recording)) Recorder.StopEngine();
                if (nowBuffer && !Recorder.Running) Recorder.EnsureEngine();
                BeginInvoke(UpdateTray);
                return Command("recState", new JsonObject());
            }
            case "recStart": {
                var meta = AutoMeta(); // detected account, then anything the page filled in on top
                if (m["meta"] is JsonObject given) foreach (var (k, v) in given) if (v != null) meta[k] = v.DeepClone();
                return StartRec((string)m["mode"] ?? "fast", (m["game"] as JsonObject) ?? Recorder.GuessGame(), meta);
            }
            case "recStop": return StopRec();
            case "recClip": return Recorder.SaveClip((double?)m["minutes"] ?? (double?)Recorder.Cfg["bufferMin"] ?? 5, Recorder.GuessGame(), AutoMeta());
            case "sessions": return Sessions.All();
            case "sessionUpdate": Sessions.Update((string)m["id"], (JsonObject)m["fields"]); return Sessions.All();
            case "streamOpen": return StartJob("Getting the video ready", j => StreamOpen(j, (string)m["id"], (int?)m["part"] ?? -1));
            case "streamClose": CloudPlayer.Get((string)m["rock"])?.Dispose(); return true;
            case "diskFree": return Store.FreeOn((string)m["path"] ?? (string)Recorder.Cfg["dir"]);
            case "shareCreate": return StartJob("Sharing", j => ShareSession(j, (string)m["id"], (string)m["remote"], (int?)m["days"] ?? 7, (bool?)m["proof"] ?? true));
            case "shares": return Shares.List();
            case "shareStop": return Shares.Stop((string)m["id"]);
            case "sessionOffload": return StartJob("Moving to the cloud", j => { var n = Offload((string)m["id"]).GetAwaiter().GetResult(); return n; });
            case "sessionBringBack": return StartJob("Bringing back a recording", j => BringBack(j, (string)m["id"]));
            case "offloadNow": OffloadCheck(); return true;
            case "sessionFileUnder": return Sessions.FileUnder((string)m["id"], m["game"] as JsonObject);
            case "sessionDelete": Sessions.Delete((string)m["id"], (bool?)m["files"] ?? false); return Sessions.All();
            case "recPause": Recorder.Pause((string)m["reason"]); BeginInvoke(UpdateTray); return Recorder.State();
            case "recResume": Recorder.Resume(); BeginInvoke(UpdateTray); return Recorder.State();
            case "recBreakNote": Recorder.BreakReason((string)m["reason"]); return Recorder.State();
            case "accountName": Recorder.NameAccount((string)m["key"], (string)m["name"], true); return Command("recState", new JsonObject());
            case "gameMeta": Recorder.GameMeta((string)m["game"], (string)m["name"], (string)m["description"]); return Command("recState", new JsonObject());
            case "sessionPartDelete": { var (rock, all) = Sessions.DeletePart((string)m["id"], (int)m["n"]); return new JsonObject { ["sessions"] = Sessions.All(), ["rock"] = rock, ["all"] = all }; }
            case "sessionCopy": return StartJob("Saving a copy", j => {
                var s = Sessions.All().OfType<JsonObject>().FirstOrDefault(x => (string)x["id"] == (string)m["id"]) ?? throw new BedrockError("Recording not found.");
                var to = (string)m["to"]; CopyTagged(j, s, (string)s["file"], to); return new JsonObject { ["path"] = to };
            });
            case "peerVideo": return StartJob("Downloading from " + ((string)m["pc"] ?? "the other PC"), j => {
                var to = (string)m["to"];
                Peers.Download((string)m["peer"], (string)m["id"], to, (d, t) => Progress(j, "Downloading", d, t), j.Cts.Token).GetAwaiter().GetResult();
                return new JsonObject { ["path"] = to };
            });
            case "backupState": return Backup.State();
            case "backupSettings": {
                var c = Backup.Cfg;
                foreach (var (k, v) in (JsonObject)m["settings"]) if (k is "on" or "copies" or "phones" or "keepPc" or "remotes" or "chainId") c[k] = v?.DeepClone();
                if ((bool?)c["on"] == true) Backup.Key();
                Store.SaveSettings(); return Backup.State();
            }
            case "backupKey": return Backup.Key();
            case "backupSession": return BackupSession((string)m["id"]);
            case "robloxNow": return Roblox.Current();
            case "robloxPlace": return Roblox.ByPlace(long.Parse(((string)m["placeId"] ?? "").Trim()));
            case "init": {
                if (!Vault.Unlocked) return new JsonObject { ["locked"] = true, ["boot"] = Store.Boot(), ["hasPassword"] = Vault.HasPassword, ["hasWindows"] = Vault.HasWindows };
                return InitData();
            }
        }
        return Command2(cmd, m);
    }

    static JsonObject Security() {
        var r = Harden.Report();
        r["vaultPassword"] = Vault.HasPassword; r["vaultWindows"] = Vault.HasWindows; r["unlocked"] = Vault.Unlocked;
        r["rcloneEncrypted"] = !File.Exists(Store.RcloneConf) || (File.ReadLines(Store.RcloneConf).FirstOrDefault() ?? "").StartsWith("# Encrypted") || new FileInfo(Store.RcloneConf).Length == 0;
        return r;
    }
    static JsonObject SyncState() {
        var sy = (JsonObject)Store.Settings["sync"];
        return new JsonObject { ["running"] = Sync.Running, ["settings"] = sy.DeepClone(), ["lan"] = new JsonArray(Sync.LanIps().Select(x => (JsonNode)x).ToArray()), ["devices"] = Sync.DeviceList(), ["fingerprint"] = Sync.Running ? Sync.Fingerprint : null,
            ["net"] = Sync.NetState(), ["routes"] = Sync.Routes() };
    }

    JsonNode InitData() {
        {
            {
                bench = Store.Settings["bench"] as JsonObject;
                if (bench == null) Task.Run(() => { bench = Rating.Bench(); Store.Settings["bench"] = bench.DeepClone(); Store.SaveSettings(); Post(new JsonObject { ["type"] = "bench", ["bench"] = bench.DeepClone() }); });
                return new JsonObject {
                    ["settings"] = Store.Settings.DeepClone(), ["index"] = new JsonArray(Store.Index.Select(e => (JsonNode)Slim(e)).ToArray()),
                    ["chains"] = new JsonArray(Store.Chains().Select(ChainNode).ToArray()),
                    ["ciphers"] = JsonSerializer.SerializeToNode(Ciphers.All.Values.ToList(), Recipe.Json), ["macs"] = JsonSerializer.SerializeToNode(Macs.All),
                    ["kinds"] = Cloud.Kinds.DeepClone(), ["disks"] = Store.Disks(), ["entropy"] = Entropy.Events,
                    ["tools"] = new JsonObject { ["rclone"] = Cloud.Exe != null, ["ffprobe"] = Game.FfProbe != null },
                    ["dataDir"] = Store.Dir, ["user"] = Environment.UserName, ["cores"] = Environment.ProcessorCount,
                    ["notes"] = new JsonArray(Store.Notes.Values.Where(n => (bool?)n["deleted"] != true).Select(n => (JsonNode)n.DeepClone()).ToArray()),
                    ["security"] = Security(), ["sync"] = SyncState(),
                };
            }
        }
    }

    JsonNode Command2(string cmd, JsonObject m) {
        switch (cmd) {
            case "remotes": return Cloud.Remotes();
            case "disks": return Store.Disks();
            case "settingsSave": {
                foreach (var (k, v) in (JsonObject)m["settings"]) if (k is "theme" or "tempDir" or "replaceOld" or "notarize" or "tsaUrl" or "defaultTargets" or "defaultChain" or "sidebar" or "clearTempOnExit" or "lockWithWindows" or "autoLockMin" or "notes" or "sideMode") Store.Settings[k] = v?.DeepClone();
                Store.SaveSettings(); return Store.Settings.DeepClone();
            }
            // ---- chains ----
            case "chains": return new JsonArray(Store.Chains().Select(ChainNode).ToArray());
            case "chainSave": {
                var incoming = Recipe.FromJson(m["chain"].ToJsonString());
                var old = Store.Chains().FirstOrDefault(c => c.Id == incoming.Id);
                // the pepper never travels to the page; keep it unless the page asked for a new one / none
                var pep = (string)m["pepper"];
                incoming.Pepper = pep == "new" ? Convert.ToBase64String(Entropy.Get(32)) : pep == "none" ? null : old?.Pepper;
                Store.SaveChain(incoming);
                return new JsonArray(Store.Chains().Select(ChainNode).ToArray());
            }
            case "chainDelete": Store.DeleteChain((string)m["id"]); return new JsonArray(Store.Chains().Select(ChainNode).ToArray());
            case "chainExport": File.WriteAllText((string)m["path"], Store.Chain((string)m["id"]).ToJson()); return true;
            case "chainImport": {
                var r = Recipe.FromJson(File.ReadAllText((string)m["path"]));
                r.Validate(); Store.SaveChain(r); return ChainNode(r);
            }
            case "rate": {
                var r = Recipe.FromJson(m["chain"].ToJsonString());
                var stored = Store.Chains().FirstOrDefault(c => c.Id == r.Id);
                var pep = (string)m["pepper"];
                r.Pepper = pep == "new" ? "x" : pep == "none" ? null : stored?.Pepper;
                double bits = m["password"] == null ? -1 : Rating.PasswordBits((string)m["password"]);
                return Rating.Rate(r, bits, (int?)m["keyfiles"] ?? 0, (bool?)m["apart"] ?? true, bench ?? Store.Settings["bench"] as JsonObject);
            }
            case "pwBits": return Math.Round(Rating.PasswordBits((string)m["password"] ?? ""));
            // ---- randomness ----
            case "entropyAdd": Entropy.Add(Convert.FromBase64String((string)m["data"])); return Entropy.Events;
            case "keyfileNew": {
                var p = (string)m["path"]; int n = Math.Clamp((int?)m["bytes"] ?? 64, 32, 4096);
                File.WriteAllBytes(p, Entropy.Get(n));
                return new JsonObject { ["path"] = p, ["synced"] = p.Contains("OneDrive", StringComparison.OrdinalIgnoreCase) || p.Contains("Google Drive", StringComparison.OrdinalIgnoreCase) || p.Contains("Dropbox", StringComparison.OrdinalIgnoreCase) };
            }
            case "passGen": return PassGen((string)m["kind"], (int?)m["n"] ?? 0);
            // ---- index ----
            case "index": return new JsonArray(Store.Index.Select(e => (JsonNode)Slim(e)).ToArray());
            case "entry": return Store.Entry((string)m["id"])?.DeepClone();
            case "entryUpdate": {
                var e = Store.Entry((string)m["id"]) ?? throw new BedrockError("Not in the index.");
                foreach (var (k, v) in (JsonObject)m["fields"]) if (k is "name" or "notes" or "tags" or "pinned") e[k] = v?.DeepClone();
                Store.Upsert(e); return Slim(e);
            }
            case "entryForget": { Store.Index.RemoveAll(x => (string)x["id"] == (string)m["id"]); Store.SaveIndex(); return true; }
            case "entryDelete": return StartJob("Deleting", j => DeleteEntry(j, (string)m["id"]));
            case "lookup": return Lookup((string)m["q"] ?? "", (bool?)m["clouds"] ?? false);
            // ---- files ----
            case "peek": {
                using var s = File.OpenRead((string)m["path"]);
                var p = Rock.Peek(s);
                var known = Store.Index.FirstOrDefault(x => (x["locations"] as JsonArray)?.Any(l => (string)l?["path"] == (string)m["path"]) == true);
                return new JsonObject { ["detached"] = p.Detached, ["public"] = p.Public.DeepClone(), ["size"] = new FileInfo((string)m["path"]).Length, ["known"] = (string)known?["id"] };
            }
            case "sizeOf": {
                long total = 0; int files = 0;
                foreach (var it in Pack.Collect(((JsonArray)m["paths"]).Select(x => (string)x))) if (!it.Dir) { total += it.Size; files++; }
                return new JsonObject { ["size"] = total, ["files"] = files };
            }
            case "encrypt": return StartJob("Encrypting " + ((string)m["name"] ?? "files"), j => Encrypt(j, m));
            case "decrypt": return StartJob("Decrypting", j => Decrypt(j, m, true));
            case "unlockInfo": return StartJob("Unlocking", j => Decrypt(j, m, false));
            case "cancel": if (jobs.TryGetValue((string)m["job"], out var jb)) jb.Cts.Cancel(); return true;
            case "tempList": {
                var d = Path.Combine(Store.TempDir, "out");
                var a = new JsonArray();
                if (Directory.Exists(d)) foreach (var x in new DirectoryInfo(d).EnumerateFileSystemInfos()) {
                    long sz = x is FileInfo fi ? fi.Length : ((DirectoryInfo)x).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
                    a.Add(new JsonObject { ["path"] = x.FullName, ["name"] = x.Name, ["size"] = sz, ["time"] = x.LastWriteTime.ToString("s") });
                }
                return new JsonObject { ["dir"] = d, ["items"] = a, ["free"] = Store.FreeOn(Store.TempDir) };
            }
            case "tempClear": {
                var d = Path.Combine(Store.TempDir, "out");
                if (m["path"] != null) { var p = Path.GetFullPath((string)m["path"]); if (!p.StartsWith(Path.GetFullPath(d) + "\\")) throw new BedrockError("Not a temp item."); if (File.Exists(p)) File.Delete(p); else Directory.Delete(p, true); }
                else if (Directory.Exists(d)) Directory.Delete(d, true);
                return true;
            }
            // ---- clouds ----
            case "remoteAdd": return StartJob("Adding " + (string)m["name"], j => { Cloud.Add((string)m["type"], (string)m["name"], m["fields"] as JsonObject, s => Progress(j, s, force: true), j.Cts.Token); return Cloud.Remotes(); });
            case "cloudKeys": return CloudKeys.List();
            case "cloudKeyFind": return CloudKeys.Find((string)m["type"]);
            case "cloudKeyAdd": return CloudKeys.Add((string)m["remote"], (string)m["path"], (string)m["text"], (bool?)m["wipe"] ?? false);
            case "cloudKeyShow": return CloudKeys.Get((string)m["remote"]);
            case "cloudKeyRemove": CloudKeys.Forget((string)m["remote"]); return CloudKeys.List();
            case "remoteRemove": Cloud.Remove((string)m["name"]); return Cloud.Remotes();
            case "remoteAbout": return Cloud.About((string)m["name"]);
            case "remoteList": return Cloud.List((string)m["name"]);
            case "link": {
                var e = Store.Entry((string)m["id"]) ?? throw new BedrockError("Not in the index.");
                var loc = (e["locations"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(l => (string)l["remote"] == (string)m["remote"]) ?? throw new BedrockError("Not on that cloud.");
                var link = Cloud.Link((string)loc["remote"], (string)loc["path"]);
                loc["link"] = link.DeepClone(); Store.Upsert(e);
                return link;
            }
            case "linkSafety": return Cloud.LinkSafety((string)m["type"], (string)m["url"]);
            // ---- games ----
            case "recent": return Game.Recent();
            case "analyze": return StartJob("Checking recording", j => Analyze(j, (string)m["path"]));
            case "learnPlace": { ((JsonObject)Store.Settings["learnedPlaces"])[(string)m["placeId"]] = (string)m["game"]; Store.SaveSettings(); return true; }
            // ---- index backup ----
            case "indexBackup": return StartJob("Backing up the index", j => IndexBackup(j, m));
            case "indexRestore": return StartJob("Restoring the index", j => IndexRestore(j, m));
            case "indexCloud": {
                var a = new JsonArray();
                foreach (var r in Cloud.Remotes()) try { foreach (var f in Cloud.List((string)r["name"])) if (((string)f["path"]).Contains("/_index/")) a.Add(f.DeepClone()); } catch { }
                return a;
            }
            case "qr": return Qr((string)m["text"], false);
            // ---- tools ----
            case "install": {
                var what = (string)m["what"] == "ffmpeg" ? "Gyan.FFmpeg.Essentials" : "Rclone.Rclone";
                return StartJob("Installing " + what, j => {
                    var p = Process.Start(new ProcessStartInfo("winget", $"install --id {what} -e --accept-source-agreements --accept-package-agreements --disable-interactivity") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true });
                    p.StandardOutput.ReadToEnd(); p.WaitForExit();
                    return new JsonObject { ["rclone"] = Cloud.Exe != null, ["ffprobe"] = Game.FfProbe != null };
                });
            }
            case "bench": { bench = Rating.Bench(); Store.Settings["bench"] = bench.DeepClone(); Store.SaveSettings(); return bench.DeepClone(); }
        }
        throw new BedrockError("Unknown command " + cmd);
    }

    static JsonObject Slim(JsonObject e) {
        var s = (JsonObject)e.DeepClone();
        s["sourceKey"] = (string)s["source"]; s.Remove("source"); // local paths, only for "update old files?"
        if (s["meta"] is JsonObject meta && meta["tsa"] is JsonObject t) t.Remove("token");
        return s;
    }

    static string Qr(string text, bool logo) {
        using var g = new QRCoder.QRCodeGenerator();
        // high error correction leaves room for the pickaxe in the middle
        using var d = g.CreateQrCode(text, logo ? QRCoder.QRCodeGenerator.ECCLevel.H : QRCoder.QRCodeGenerator.ECCLevel.M);
        return new QRCoder.SvgQRCode(d).GetGraphic(6, "#000000", "#ffffff", true, QRCoder.SvgQRCode.SizingMode.ViewBoxAttribute);
    }

    static string[] words;
    static JsonNode PassGen(string kind, int n) {
        if (kind == "words") {
            if (words == null) {
                var wf = Path.Combine(AppContext.BaseDirectory, "words.txt");
                if (!File.Exists(wf)) wf = Path.Combine(AppContext.BaseDirectory, "..", "data", "words.txt");
                words = File.Exists(wf) ? File.ReadAllLines(wf).Select(x => x.Trim()).Where(x => x.Length > 0).ToArray() : null;
            }
            if (words == null || words.Length < 1000) throw new BedrockError("Word list missing.");
            n = Math.Clamp(n == 0 ? 6 : n, 4, 20);
            var picked = Enumerable.Range(0, n).Select(_ => words[Pick(words.Length)]).Select(w => char.ToUpperInvariant(w[0]) + w[1..]);
            return new JsonObject { ["text"] = string.Join(" ", picked), ["bits"] = Math.Round(n * Math.Log2(words.Length)) };
        }
        n = Math.Clamp(n == 0 ? 24 : n, 12, 128);
        const string set = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789!#$%&*+-=?@^_~";
        var sb = new StringBuilder(); for (int i = 0; i < n; i++) sb.Append(set[Pick(set.Length)]);
        return new JsonObject { ["text"] = sb.ToString(), ["bits"] = Math.Round(n * Math.Log2(set.Length)) };
    }
    static int Pick(int max) { // unbiased, from the mixed entropy pool
        uint lim = uint.MaxValue - uint.MaxValue % (uint)max;
        while (true) { var v = BitConverter.ToUInt32(Entropy.Get(4)); if (v < lim) return (int)(v % (uint)max); }
    }

    // ---------- encrypt ----------
    static string Safe(string s) {
        var bad = Path.GetInvalidFileNameChars();
        var o = new string((s ?? "").Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return o.Length == 0 ? "untitled" : o.Length > 80 ? o[..80] : o;
    }
    static string Unique(string path) {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var d = Path.GetDirectoryName(path); var b = Path.GetFileNameWithoutExtension(path); var e = Path.GetExtension(path);
        for (int i = 2; ; i++) { var p = Path.Combine(d, $"{b} ({i}){e}"); if (!File.Exists(p) && !Directory.Exists(p)) return p; }
    }

    /// encrypted copy of one recording to the clouds / phone with the most room (Settings → Recording → Backups)
    Task<JsonNode> RunJob(string title, Func<Job, JsonNode> work) {
        var tcs = new TaskCompletionSource<JsonNode>(TaskCreationOptions.RunContinuationsAsynchronously);
        StartJob(title, j => { try { var r = work(j); tcs.TrySetResult(r); return r; } catch (Exception e) { tcs.TrySetException(e); throw; } });
        return tcs.Task;
    }

    // ---------------- keeping the disk from filling up ----------------
    // When free space on the recordings drive drops under the limit (10 GB by default), the oldest recordings are
    // moved to a cloud: encrypted into a .rock (or the backup they already have is used), the cloud copy's size
    // checked, and only then is the video deleted here. The picture, info and proof stay, so it's still in the
    // list; opening it brings the video back and checks its SHA-256 against the one recorded.
    int offloadBusy, diskStop; DateTime offloadWarned;
    /// one finished part of a long recording -> cloud (encrypted, size checked there); runs in the recorder's thread
    (string rock, string remote) UploadPart(JsonObject info) {
        var (req, _) = Backup.Request(info, cloudOnly: true);
        var r = (JsonObject)RunJob("Moving part of the recording to the cloud", j => Encrypt(j, req)).GetAwaiter().GetResult();
        var rock = (string)r["id"];
        var loc = CloudCopy(rock) ?? throw new BedrockError("The upload didn't finish.");
        var have = Cloud.SizeOf((string)loc["remote"], (string)loc["path"]); long want = (long?)Store.Entry(rock)?["rockSize"] ?? -1;
        if (have == null || (want > 0 && have != want)) throw new BedrockError($"The copy in {loc["remote"]} doesn't look complete.");
        return (rock, (string)loc["remote"]);
    }
    void OffloadCheck() {
        if (!Vault.Unlocked || (bool?)Recorder.Cfg["offload"] != true) return;
        if (Interlocked.Exchange(ref offloadBusy, 1) == 1) return;
        Task.Run(() => {
            try {
                var dir = (string)Recorder.Cfg["dir"]; long min = Recorder.KeepFree;
                if (Store.FreeOn(dir) >= min) return;
                // parts of long recordings that didn't make it to the cloud (upload failed, or Bedrock was closed)
                foreach (var (id, n, file) in Sessions.PartsHere()) {
                    if (Store.FreeOn(dir) >= min) break;
                    if (Recorder.Sending(file)) continue;
                    try {
                        var s = Sessions.Get(id); var seg = (s?["segments"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(x => (int?)x["n"] == n); if (seg == null) continue;
                        var info = (JsonObject)s.DeepClone(); info.Remove("segments"); info.Remove("offloaded");
                        info["file"] = file; info["sha256"] = (string)seg["sha256"]; info["id"] = id + "-p" + n; info["title"] = $"{(string)s["title"] ?? "Recording"} - part {n}";
                        var (rock, remote) = UploadPart(info);
                        Sessions.PartMoved(id, n, rock, remote); try { File.Delete(file); } catch { }
                        var size = (long?)seg["size"] ?? 0; var nn = n; var rr = remote;
                        BeginInvoke(() => Toast.Show(this, $"Part {nn} is in {rr}", $"Freed {Fmt(size)}", Toast.Kind.Saved));
                        Post(new JsonObject { ["type"] = "rec", ["event"] = new JsonObject { ["type"] = "offloaded", ["id"] = id } });
                    } catch (Exception e) { Store.Log("part to cloud (retry): " + e.Message); break; }
                }
                if (!Cloud.Remotes().OfType<JsonObject>().Any(r => (string)r["type"] != "alias")) {
                    if (DateTime.Now - offloadWarned > TimeSpan.FromHours(6)) { offloadWarned = DateTime.Now; BeginInvoke(() => Toast.Show(this, "Disk almost full", $"{Fmt(Store.FreeOn(dir))} free · connect a cloud so old recordings can move there", Toast.Kind.Warn)); }
                    return;
                }
                var cands = Sessions.All().OfType<JsonObject>()
                    .Where(s => s["offloaded"] == null && (bool?)s["keepLocal"] != true && File.Exists((string)s["file"] ?? ""))
                    .OrderBy(s => DateTime.TryParse((string)s["started"] ?? (string)s["created"], out var t) ? t : DateTime.MaxValue).ToList();
                int moved = 0; long freed = 0;
                foreach (var s in cands) {
                    if (Store.FreeOn(dir) >= min + (4L << 30)) break; // a little past the line, so it doesn't run after every recording
                    try { freed += Offload((string)s["id"]).GetAwaiter().GetResult(); moved++; }
                    catch (Exception e) { Store.Log("offload: " + e.Message); BeginInvoke(() => Toast.Show(this, "Couldn't move a recording to the cloud", e.Message, Toast.Kind.Warn)); break; }
                }
                if (moved > 0) { var n = moved; var f = freed; BeginInvoke(() => Toast.Show(this, $"Freed {Fmt(f)}", $"{n} old recording{(n == 1 ? "" : "s")} moved to the cloud, encrypted · open one to bring it back", Toast.Kind.Saved)); }
            } catch (Exception e) { Store.Log("offload check: " + e.Message); }
            finally { offloadBusy = 0; }
        });
    }
    /// one recording -> cloud; returns the bytes freed
    async Task<long> Offload(string id) {
        var s = Sessions.All().OfType<JsonObject>().FirstOrDefault(x => (string)x["id"] == id) ?? throw new BedrockError("Recording not found.");
        if (s["offloaded"] != null) return 0;
        var file = (string)s["file"]; if (!File.Exists(file)) throw new BedrockError("The video isn't there.");
        if (Recorder.Recording && Recorder.State()["session"]?["file"]?.ToString() == file) throw new BedrockError("That one is still recording.");
        var size = new FileInfo(file).Length;
        // a cloud copy it already has?
        JsonObject loc = CloudCopy((string)s["rock"]);
        string rock = (string)s["rock"];
        if (loc == null) {
            var (req, _) = Backup.Request(s, cloudOnly: true);
            var r = (JsonObject)await RunJob("Moving to the cloud: " + ((string)s["game"]?["name"] ?? "recording"), j => Encrypt(j, req));
            rock = (string)r["id"];
            Sessions.Update(id, new JsonObject { ["rock"] = rock });
            loc = CloudCopy(rock) ?? throw new BedrockError("The upload didn't finish.");
        }
        // check the cloud really has all of it before anything is deleted here
        var e = Store.Entry(rock); long want = (long?)e?["rockSize"] ?? -1; // the .rock (encrypted) size, not the video
        var have = Cloud.SizeOf((string)loc["remote"], (string)loc["path"]);
        if (have == null || (want > 0 && have != want)) throw new BedrockError($"The copy in {loc["remote"]} doesn't look complete - kept the video here.");
        Sessions.SetOffloaded(id, new JsonObject { ["at"] = DateTime.Now.ToString("o"), ["rock"] = rock, ["remote"] = (string)loc["remote"], ["size"] = size });
        File.Delete(file);
        Post(new JsonObject { ["type"] = "rec", ["event"] = new JsonObject { ["type"] = "offloaded", ["id"] = id } });
        return size;
    }
    static JsonObject CloudCopy(string rock) {
        if (rock == null) return null;
        var e = Store.Entry(rock);
        return (e?["locations"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(l => (string)l["kind"] == "remote" && Cloud.Remotes().OfType<JsonObject>().Any(r => (string)r["name"] == (string)l["remote"]));
    }
    /// cloud -> back where it was, checked against the recorded SHA-256
    JsonNode BringBack(Job j, string id) {
        var s = Sessions.All().OfType<JsonObject>().FirstOrDefault(x => (string)x["id"] == id) ?? throw new BedrockError("Recording not found.");
        var off = s["offloaded"] as JsonObject ?? throw new BedrockError("It's already on this PC.");
        var loc = CloudCopy((string)off["rock"]) ?? throw new BedrockError("Its cloud isn't connected any more - reconnect it in Clouds.");
        var file = (string)s["file"]; var dir = Path.GetDirectoryName(file); Directory.CreateDirectory(dir);
        long need = (long?)off["size"] ?? 0;
        if (Store.FreeOn(dir) < need + (2L << 30)) throw new BedrockError($"Not enough room: it's {Fmt(need)} and {Path.GetPathRoot(dir)} has {Fmt(Store.FreeOn(dir))} free (2 GB is kept spare). Play it from the cloud instead, or free some space.");
        var r = (JsonObject)Decrypt(j, new JsonObject { ["from"] = new JsonObject { ["remote"] = (string)loc["remote"], ["path"] = (string)loc["path"] }, ["expect"] = (string)off["rock"], ["password"] = "", ["dest"] = dir }, true);
        var outPath = (string)r["out"];
        Progress(j, "Checking the video", 0, 0, true);
        string sha; using (var f = File.OpenRead(outPath)) sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(f)).ToLowerInvariant();
        if (sha != (string)s["sha256"]) { try { File.Delete(outPath); } catch { } throw new BedrockError("The video that came back doesn't match the one recorded (SHA-256) - nothing was changed."); }
        if (!string.Equals(outPath, file, StringComparison.OrdinalIgnoreCase)) File.Move(outPath, file, true);
        Sessions.SetOffloaded(id, null);
        Post(new JsonObject { ["type"] = "rec", ["event"] = new JsonObject { ["type"] = "offloaded", ["id"] = id } });
        return new JsonObject { ["file"] = file };
    }

    /// unlock one of Bedrock's own recording backups (its password is the automatic backup key)
    static Rock.Unlocked UnlockRock(RockPeek peek, string rockId) {
        Recipe chain = null;
        if (peek.Detached || (bool?)peek.Public["needChain"] == true) {
            var c = Store.Chains().Where(x => peek.Detached ? x.Detached : x.Pepper != null).ToList();
            chain = c.Count == 1 ? c[0] : throw new BedrockError("This backup needs its .chain - pick it in Keys first.");
        }
        var pw = Backup.KeyFor(rockId) ?? throw new BedrockError("This backup's password isn't on this PC.");
        return Rock.Unlock(peek, chain, Keys(new JsonObject { ["password"] = pw }));
    }
    /// where a recording (or one part of it) lives in a cloud: rock id, cloud, path, size, length
    (string rock, string remote, string path, long size, double dur) CloudSource(JsonObject s, int part) {
        string rock; long size; double dur;
        if (part >= 0) {
            var seg = (s["segments"] as JsonArray)?[part] as JsonObject ?? throw new BedrockError("That part doesn't exist.");
            rock = (string)seg["rock"]; size = (long?)seg["size"] ?? 0; dur = (double?)seg["duration"] ?? 0;
        } else {
            var off = s["offloaded"] as JsonObject ?? throw new BedrockError("It's on this PC - no need to stream it.");
            rock = (string)off["rock"]; size = (long?)off["size"] ?? (long?)s["size"] ?? 0; dur = (double?)s["lastPartDuration"] ?? (double?)s["duration"] ?? 0;
        }
        var loc = CloudCopy(rock) ?? throw new BedrockError("Its cloud isn't connected any more - reconnect it in Clouds.");
        return (rock, (string)loc["remote"], (string)loc["path"], size, dur);
    }
    JsonNode StreamOpen(Job j, string id, int part) {
        var s = Sessions.All().OfType<JsonObject>().FirstOrDefault(x => (string)x["id"] == id) ?? throw new BedrockError("Recording not found.");
        var (rock, remote, path, size, dur) = CloudSource(s, part);
        double rate = dur > 1 ? size / dur : 12e6;
        long pre = (long)Math.Clamp(rate * 20, 24L << 20, 128L << 20); // about 20 s of video in memory before it plays
        Progress(j, "Unlocking", 0, 0, true);
        var cp = CloudPlayer.Open(rock, remote, path, p => UnlockRock(p, rock), pre, rate, (d, t) => Progress(j, "Loading into memory", d, t), j.Cts.Token);
        return new JsonObject { ["url"] = $"https://stream.bedrock/{rock}.mp4", ["size"] = cp.Size, ["remote"] = remote };
    }

    /// a copy of the recording in a cloud behind a link that ends after `days`
    JsonNode ShareSession(Job j, string id, string remote, int days, bool proof) {
        var s = Sessions.All().OfType<JsonObject>().FirstOrDefault(x => (string)x["id"] == id) ?? throw new BedrockError("Recording not found.");
        if (days is < 1 or > 366) throw new BedrockError("Pick how long the link lasts.");
        if (!Cloud.Remotes().OfType<JsonObject>().Any(r => (string)r["name"] == remote)) throw new BedrockError("Pick a cloud.");
        var when = DateTime.TryParse((string)s["started"] ?? (string)s["created"], out var t0) ? t0 : DateTime.Now;
        var baseName = Safe($"{s["game"]?["name"] ?? "Recording"} {when:yyyy-MM-dd HH-mm}{((string)s["title"] is { Length: > 0 } ti ? " - " + ti : "")}");
        // what to send: earlier parts from the cloud (decrypted on the way), the rest from this PC
        var items = new List<(string name, string local, int part, long size)>();
        var segs = (s["segments"] as JsonArray)?.OfType<JsonObject>().ToList() ?? new();
        int nParts = segs.Count + 1;
        for (int i = 0; i < segs.Count; i++) items.Add(($"{baseName} - part {i + 1}.mp4", segs[i]["rock"] == null ? (string)segs[i]["file"] : null, i, (long?)segs[i]["size"] ?? 0));
        var name = nParts > 1 ? $"{baseName} - part {nParts}.mp4" : baseName + ".mp4";
        items.Add((name, s["offloaded"] == null ? (string)s["file"] : null, -1, (long?)s["size"] ?? 0));
        long total = items.Sum(x => x.size);
        if (Backup.CloudFree(remote) is long free && free < total + (100L << 20)) throw new BedrockError($"{remote} has {Fmt(free)} free - the video needs {Fmt(total)}.");
        var folder = "Bedrock-share/" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
        long done = 0;
        try {
            foreach (var it in items) {
                j.Cts.Token.ThrowIfCancellationRequested();
                var up = new Cloud.Upload(remote, folder + "/" + it.name);
                try {
                    var prog = new Action<long, long>((d, _) => Progress(j, "Uploading " + it.name, done + d, total));
                    if (it.local != null) {
                        using var f = new FileStream(it.local, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, FileOptions.SequentialScan);
                        var buf = new byte[1 << 20]; int n; long sent = 0;
                        while ((n = f.Read(buf)) > 0) { j.Cts.Token.ThrowIfCancellationRequested(); up.In.Write(buf, 0, n); sent += n; prog(sent, 0); }
                    } else {
                        var (rock, rr, rp, _, _) = CloudSource(s, it.part);
                        var (cat, src) = Cloud.Cat(rr, rp);
                        try {
                            var hs = new BufferedStream(src, 1 << 20);
                            var peek = Rock.Peek(hs); var u = UnlockRock(peek, rock);
                            Rock.Decrypt(hs, u, up.In, (d, _) => prog(d, 0), j.Cts.Token);
                        } finally { try { if (!cat.HasExited) cat.Kill(true); } catch { } }
                    }
                    up.Finish();
                } catch { up.Abort(); throw; }
                done += it.size;
            }
            if (proof) {
                var tmp = Path.Combine(Store.TempDir, "share-" + Guid.NewGuid().ToString("n")[..8] + ".json");
                try { File.WriteAllText(tmp, Recorder.ShareInfo(s)); Cloud.Put(tmp, remote, folder + "/" + baseName + ".bedrock.json"); } finally { try { File.Delete(tmp); } catch { } }
            }
            Progress(j, "Making the link", 0, 0, true);
            var target = items.Count == 1 && !proof ? folder + "/" + items[0].name : folder;
            var (url, own) = Cloud.Link(remote, target, $"{days}d");
            var share = new JsonObject {
                ["id"] = Guid.NewGuid().ToString("n")[..10], ["session"] = id, ["remote"] = remote, ["path"] = folder, ["url"] = url,
                ["created"] = DateTime.Now.ToString("o"), ["expires"] = DateTime.Now.AddDays(days).ToString("o"), ["days"] = days,
                ["linkExpires"] = own, ["name"] = baseName, ["proof"] = proof, ["size"] = total,
            };
            Shares.Add(share);
            return share;
        } catch { try { Cloud.Purge(remote, folder); } catch { } throw; }
    }

    JsonObject BackupSession(string id) {
        var s = Sessions.All().OfType<JsonObject>().FirstOrDefault(x => (string)x["id"] == id) ?? throw new BedrockError("Recording not found.");
        var (req, phones) = Backup.Request(s);
        return StartJob("Backing up " + ((string)s["game"]?["name"] ?? "recording"), j => {
            var r = (JsonObject)Encrypt(j, req);
            Backup.Assign((string)r["id"], phones);
            Sessions.Update(id, new JsonObject { ["rock"] = (string)r["id"] });
            Post(new JsonObject { ["type"] = "rec", ["event"] = new JsonObject { ["type"] = "backedUp", ["id"] = id } });
            return r;
        });
    }
    void CopyWithProgress(Job j, string from, string to) {
        if (Path.GetFullPath(from).Equals(Path.GetFullPath(to), StringComparison.OrdinalIgnoreCase)) throw new BedrockError("That's the recording itself - pick another place.");
        long total = new FileInfo(from).Length, done = 0;
        if (Store.FreeOn(Path.GetDirectoryName(to)) < total + 50_000_000) throw new BedrockError($"Not enough space there ({Fmt(total)} needed).");
        var part = to + ".part";
        try {
            using (var a = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, FileOptions.SequentialScan))
            using (var b = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20)) {
                var buf = new byte[1 << 20]; int n;
                while ((n = a.Read(buf)) > 0) { j.Cts.Token.ThrowIfCancellationRequested(); b.Write(buf, 0, n); done += n; Progress(j, "Copying", done, total); }
            }
            File.Move(part, to, true);
        } catch { try { File.Delete(part); } catch { } throw; }
    }

    /// "Save a copy" of a recording: the same video (no re-encode), with its title, description, game and date
    /// written into the file's own details, so Explorer and video players show them. Plain copy if FFmpeg can't.
    void CopyTagged(Job j, JsonObject s, string from, string to) {
        var ff = Recorder.FfMpeg;
        if (ff == null || !File.Exists(from)) { CopyWithProgress(j, from, to); return; }
        if (Path.GetFullPath(from).Equals(Path.GetFullPath(to), StringComparison.OrdinalIgnoreCase)) throw new BedrockError("That's the recording itself - pick another place.");
        long total = new FileInfo(from).Length;
        if (Store.FreeOn(Path.GetDirectoryName(to)) < total + 50_000_000) throw new BedrockError($"Not enough space there ({Fmt(total)} needed).");
        string title = (string)s["title"] is { Length: > 0 } t ? t : (string)s["mode"] == "prerecord" ? "Verified recording" : "Recording";
        string desc = (string)s["description"] ?? "", game = (string)s["game"]?["name"] ?? "";
        DateTime? when = DateTime.TryParse((string)s["started"], null, System.Globalization.DateTimeStyles.RoundtripKind, out var w) ? w : null;
        var tags = (s["tags"] as JsonArray)?.Select(x => (string)x).Where(x => !string.IsNullOrEmpty(x)).ToArray() ?? Array.Empty<string>();
        var part = to + ".part.mp4";
        var psi = new ProcessStartInfo(ff) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var a in new[] { "-hide_banner", "-loglevel", "error", "-y", "-i", from, "-map", "0", "-c", "copy", "-map_metadata", "0" }) psi.ArgumentList.Add(a);
        void Meta(string k, string v) { psi.ArgumentList.Add("-metadata"); psi.ArgumentList.Add($"{k}={v}"); }
        Meta("title", title);
        Meta("comment", desc); Meta("description", desc); Meta("synopsis", desc);
        Meta("album", game); Meta("show", game);
        Meta("genre", "Game recording");
        Meta("keywords", string.Join(", ", tags));
        if (when is DateTime d) { Meta("date", d.ToLocalTime().ToString("yyyy-MM-dd")); Meta("creation_time", d.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")); }
        foreach (var a in new[] { "-movflags", "+faststart", "-f", "mp4", part }) psi.ArgumentList.Add(a);
        try {
            using (var p = Process.Start(psi)) {
                var err = p.StandardError.ReadToEndAsync();
                while (!p.WaitForExit(300)) {
                    if (j.Cts.IsCancellationRequested) { try { p.Kill(true); } catch { } j.Cts.Token.ThrowIfCancellationRequested(); }
                    try { Progress(j, "Copying", Math.Min(total, new FileInfo(part).Length), total); } catch { }
                }
                if (p.ExitCode != 0) { Store.Log("tagged copy: " + err.Result.Trim()); try { File.Delete(part); } catch { } CopyWithProgress(j, from, to); return; }
            }
            File.Move(part, to, true);
        } catch { try { File.Delete(part); } catch { } throw; }
    }

    JsonNode Encrypt(Job j, JsonObject m) {
        var ct = j.Cts.Token;
        var recipe = Store.Chain((string)m["chainId"]);
        var keys = Keys(m);
        var sources = ((JsonArray)m["sources"]).Select(x => (string)x).ToList();
        if (sources.Count == 0) throw new BedrockError("Nothing to encrypt.");
        bool single = sources.Count == 1 && File.Exists(sources[0]);
        List<Pack.Item> items = single ? null : Pack.Collect(sources);
        long size = single ? new FileInfo(sources[0]).Length : Pack.Size(items);
        string name = (string)m["name"] ?? (single ? Path.GetFileName(sources[0]) : sources.Count == 1 ? Path.GetFileName(sources[0].TrimEnd('\\')) : $"{sources.Count} items");
        var metaIn = m["meta"] as JsonObject ?? new JsonObject();
        var targets = (m["targets"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToList();
        if (targets.Count == 0) throw new BedrockError("Pick at least one destination.");
        long estimate = size + size / 8 + 1_000_000;
        foreach (var t in targets.Where(t => (string)t["kind"] == "local")) {
            var dir = (string)t["dir"]; Directory.CreateDirectory(dir);
            if (Store.FreeOn(dir) < estimate) throw new BedrockError($"Not enough space on {Path.GetPathRoot(dir)} for the .rock ({Fmt(estimate)} needed, {Fmt(Store.FreeOn(dir))} free).");
        }

        // game recordings: hash the original + trusted timestamp before it's locked away
        var meta = new JsonObject {
            ["name"] = name, ["kind"] = single ? "file" : "folder", ["size"] = size,
            ["created"] = DateTime.Now.ToString("s"), ["description"] = metaIn["description"]?.DeepClone(), ["tags"] = metaIn["tags"]?.DeepClone(),
            ["collection"] = (string)m["collection"] ?? "files",
        };
        if (single) meta["modified"] = File.GetLastWriteTime(sources[0]).ToString("s");
        else meta["files"] = items.Count(i => !i.Dir);
        foreach (var k in new[] { "game", "markers", "analysis", "plainSha256", "autoKey", "session" }) if (metaIn[k] != null) meta[k] = metaIn[k].DeepClone();
        if (single && (bool?)metaIn["notarize"] == true) {
            var sha = (string)meta["plainSha256"];
            if (sha == null) { Progress(j, "Hashing the original", 0, size, true); sha = Game.Sha256File(sources[0], (d, t) => Progress(j, "Hashing the original", d, t), ct); meta["plainSha256"] = sha; }
            Progress(j, "Getting a trusted timestamp", 0, 0, true);
            try { meta["tsa"] = Game.Notarize(sha, (string)Store.Settings["tsaUrl"]); }
            catch (Exception ex) { meta["tsaError"] = "Timestamp failed: " + ex.Message; }
        }

        string coll = string.Join("/", ((string)meta["collection"]).Split('/').Select(Safe));
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var fan = new FanOut();
        var uploads = new List<Cloud.Upload>(); var locals = new List<(FanOut.Target t, string part, string dir)>();
        try {
            foreach (var t in targets) {
                if ((string)t["kind"] == "local") {
                    var dir = (string)t["dir"];
                    var part = Path.Combine(dir, $".{Safe(name)}.{stamp}.rock.part");
                    var tg = new FanOut.Target { Name = dir, S = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20) };
                    fan.Targets.Add(tg); locals.Add((tg, part, dir));
                } else {
                    var remote = (string)t["remote"];
                    var up = new Cloud.Upload(remote, $"{Cloud.Root}/{coll}/{stamp}_uploading-{j.Id}.rock");
                    uploads.Add(up); fan.Targets.Add(new FanOut.Target { Name = remote, S = up.In });
                }
            }
            RockResult res;
            Stream plain = single ? new FileStream(sources[0], FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, FileOptions.SequentialScan) : null;
            if (single) {
                using (plain) res = Rock.Encrypt(plain, size, recipe, keys, meta, fan, (s, d, t) => Progress(j, s, d, t, d == 0), ct);
            } else {
                var pipe = new BlockingPipe();
                var writer = Task.Run(() => { try { Pack.Write(items, new PipeWriter(pipe)); } finally { pipe.Done(); } });
                try { res = Rock.Encrypt(pipe, size, recipe, keys, meta, fan, (s, d, t) => Progress(j, s, d, t, d == 0), ct); }
                finally { pipe.Aborted = true; }
                writer.GetAwaiter().GetResult();
            }
            var id = res.Sha256; var shortId = id[..16];
            var locs = new JsonArray();
            // finish local copies
            foreach (var (t, part, dir) in locals) {
                t.S.Dispose();
                if (t.Error != null) { try { File.Delete(part); } catch { } continue; }
                var final = Unique(Path.Combine(dir, Safe(Path.GetFileNameWithoutExtension(name)) + ".rock"));
                File.Move(part, final);
                locs.Add(new JsonObject { ["kind"] = "local", ["path"] = final });
            }
            // finish uploads, then give them their final name (hash is known only now)
            var errors = new JsonArray();
            foreach (var t in fan.Targets.Where(t => t.Error != null)) errors.Add($"{t.Name}: {t.Error}");
            for (int i = 0; i < uploads.Count; i++) {
                var up = uploads[i]; var tg = fan.Targets.First(t => t.S == up.In);
                Progress(j, $"Finishing upload to {up.Remote}", res.RockSize, res.RockSize, true);
                if (tg.Error != null) { up.Abort(); continue; }
                try {
                    up.Finish();
                    var final = $"{Cloud.Root}/{coll}/{stamp}_{shortId}.rock";
                    Cloud.Move(up.Remote, up.Path, final);
                    locs.Add(new JsonObject { ["kind"] = "remote", ["remote"] = up.Remote, ["type"] = Cloud.TypeOf(up.Remote), ["path"] = final, ["uploaded"] = DateTime.Now.ToString("s") });
                } catch (Exception ex) { errors.Add(ex.Message); try { Cloud.Delete(up.Remote, up.Path); } catch { } }
            }
            if (locs.Count == 0) throw new BedrockError("Nothing was saved: " + string.Join("; ", errors.Select(x => (string)x)));

            // "update old files?": remove the previous version of the same source from the same clouds
            string sourceKey = string.Join("|", sources.Select(s => Path.GetFullPath(s).ToLowerInvariant()));
            var prev = Store.Index.Where(x => (string)x["source"] == sourceKey && (string)x["replacedBy"] == null).ToList();
            string lineage = (string)prev.FirstOrDefault()?["lineage"] ?? Guid.NewGuid().ToString("n")[..12];
            var replaced = new JsonArray();
            if ((bool?)m["replace"] == true) {
                foreach (var p in prev) {
                    foreach (var l in (p["locations"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToList()) {
                        if ((string)l["kind"] != "remote") continue;
                        if (!locs.OfType<JsonObject>().Any(n => (string)n["remote"] == (string)l["remote"])) continue; // only where the new one landed
                        try { Cloud.Delete((string)l["remote"], (string)l["path"]); replaced.Add($"{l["remote"]}:{l["path"]}"); ((JsonArray)p["locations"]).Remove(l); } catch (Exception ex) { errors.Add("Couldn't remove the old version: " + ex.Message); }
                    }
                    p["replacedBy"] = id; Store.Upsert(p);
                }
            }
            var entry = new JsonObject {
                ["id"] = id, ["name"] = name, ["kind"] = (string)meta["kind"], ["size"] = size, ["rockSize"] = res.RockSize,
                ["created"] = (string)meta["created"], ["collection"] = (string)meta["collection"],
                ["chain"] = new JsonObject { ["id"] = recipe.Id, ["name"] = recipe.Name, ["layers"] = new JsonArray(recipe.Layers.Select(x => (JsonNode)x).ToArray()), ["mac"] = recipe.Mac, ["detached"] = recipe.Detached, ["pepper"] = recipe.Pepper != null },
                ["meta"] = StripToken(meta), ["locations"] = locs, ["source"] = sourceKey, ["lineage"] = lineage,
                ["tsaToken"] = (string)meta["tsa"]?["token"],
            };
            if (prev.Count > 0) entry["previous"] = (string)prev[0]["id"];
            Store.Upsert(entry);
            var r = Slim(entry); r["errors"] = errors; r["replaced"] = replaced;
            return r;
        } catch {
            foreach (var u in uploads) { u.Abort(); try { Cloud.Delete(u.Remote, u.Path); } catch { } }
            foreach (var (t, part, _) in locals) { try { t.S.Dispose(); File.Delete(part); } catch { } }
            throw;
        }
    }
    static JsonObject StripToken(JsonObject meta) { var c = (JsonObject)meta.DeepClone(); if (c["tsa"] is JsonObject t) t.Remove("token"); return c; }

    sealed class PipeWriter : Stream {
        readonly BlockingPipe p; public PipeWriter(BlockingPipe p) { this.p = p; }
        public override void Write(byte[] b, int o, int n) => p.Write(b, o, n);
        public override void Write(ReadOnlySpan<byte> b) { var a = b.ToArray(); p.Write(a, 0, a.Length); }
        public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true;
        public override long Length => 0; public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override int Read(byte[] b, int o, int n) => throw new NotSupportedException();
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) { }
    }

    // ---------- decrypt / unlock ----------
    JsonNode Decrypt(Job j, JsonObject m, bool body) {
        var ct = j.Cts.Token;
        var from = (JsonObject)m["from"];
        Process cat = null; Stream src;
        string expect = (string)m["expect"];
        if (from["remote"] != null) {
            Progress(j, $"Connecting to {from["remote"]}", 0, 0, true);
            (cat, src) = Cloud.Cat((string)from["remote"], (string)from["path"]);
        } else src = new FileStream((string)from["path"], FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        var hr = new HashingReader(new BufferedStream(src, 1 << 20));
        try {
            var peek = Rock.Peek(hr);
            Recipe chain = m["chainId"] != null ? Store.Chain((string)m["chainId"]) : null;
            if (m["chainPath"] != null) chain = Recipe.FromJson(File.ReadAllText((string)m["chainPath"]));
            if (chain == null && (peek.Detached || (bool?)peek.Public["needChain"] == true)) {
                // try every saved chain that could fit (detached ones / ones with a secret)
                var cands = Store.Chains().Where(c => peek.Detached ? c.Detached : c.Pepper != null).ToList();
                if (cands.Count == 1) chain = cands[0];
                else throw new BedrockError(peek.Detached ? "NEEDCHAIN:This file was made with a detached chain - pick which .chain to use." : "NEEDCHAIN:This file needs the .chain that holds its secret - pick it.");
            }
            Progress(j, "Stretching the key", 0, 0, true);
            if (string.IsNullOrEmpty((string)m["password"]) && expect != null && Backup.KeyFor(expect) is string bk) m["password"] = bk; // Bedrock's own recording backups
            var u = Rock.Unlock(peek, chain, Keys(m), s => Progress(j, s, 0, 0, true));
            var meta = (JsonObject)u.Meta.DeepClone();
            if (!body) return new JsonObject { ["meta"] = meta, ["chain"] = u.Header["chainInfo"]?.DeepClone(), ["size"] = u.Size };

            string dest = (string)m["dest"];
            bool temp = string.IsNullOrEmpty(dest);
            if (temp) dest = Path.Combine(Store.TempDir, "out");
            Directory.CreateDirectory(dest);
            if (Store.FreeOn(dest) < u.Size + 50_000_000) throw new BedrockError($"Not enough space on {Path.GetPathRoot(dest)}: needs {Fmt(u.Size)}, {Fmt(Store.FreeOn(dest))} free. Pick another drive.");
            string name = Safe((string)meta["name"] ?? "file");
            string outPath;
            if ((string)meta["kind"] == "folder") {
                // unpack into a hidden staging folder, then move the single top folder into place (no "src\src")
                var stage = Path.Combine(dest, ".bedrock-unpack-" + j.Id);
                outPath = stage;
                Directory.CreateDirectory(outPath);
                var pipe = new BlockingPipe();
                var reader = Task.Run(() => { try { return Pack.Read(pipe, outPath); } catch { pipe.Aborted = true; throw; } });
                try { Rock.Decrypt(hr, u, new PipeWriter(pipe), (d, t) => Progress(j, "Decrypting", d, t), ct); }
                catch { pipe.Aborted = true; pipe.Done(); try { reader.Wait(2000); } catch { } try { Directory.Delete(outPath, true); } catch { } throw; }
                pipe.Done();
                reader.GetAwaiter().GetResult();
                var top = new DirectoryInfo(stage).GetFileSystemInfos();
                if (top.Length == 1) {
                    var final = Unique(Path.Combine(dest, top[0].Name));
                    if (top[0] is DirectoryInfo td) td.MoveTo(final); else ((FileInfo)top[0]).MoveTo(final);
                    Directory.Delete(stage, true); outPath = final;
                } else {
                    var final = Unique(Path.Combine(dest, Path.GetFileNameWithoutExtension(name)));
                    Directory.Move(stage, final); outPath = final;
                }
            } else {
                outPath = Unique(Path.Combine(dest, name));
                var part = outPath + ".part";
                try {
                    using (var o = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
                        Rock.Decrypt(hr, u, o, (d, t) => Progress(j, "Decrypting", d, t), ct);
                    File.Move(part, outPath);
                } catch { try { File.Delete(part); } catch { } throw; }
            }
            var hash = hr.Hex();
            return new JsonObject {
                ["out"] = outPath, ["temp"] = temp, ["meta"] = meta, ["id"] = hash,
                ["verified"] = expect == null ? null : hash == expect, ["known"] = Store.Entry(hash) != null,
            };
        } finally {
            try { if (cat != null && !cat.HasExited) cat.Kill(true); } catch { }
            src.Dispose();
        }
    }

    JsonNode DeleteEntry(Job j, string id) {
        var e = Store.Entry(id) ?? throw new BedrockError("Not in the index.");
        var errs = new JsonArray();
        foreach (var l in (e["locations"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToList()) {
            try {
                if ((string)l["kind"] == "remote") { Progress(j, "Deleting from " + l["remote"], 0, 0, true); Cloud.Delete((string)l["remote"], (string)l["path"]); }
                else if (File.Exists((string)l["path"])) File.Delete((string)l["path"]);
            } catch (Exception ex) { errs.Add(ex.Message); }
        }
        if (errs.Count == 0) { Store.Index.RemoveAll(x => (string)x["id"] == id); Store.SaveIndex(); }
        return new JsonObject { ["errors"] = errs };
    }

    static JsonNode Lookup(string q, bool clouds) {
        q = q.Trim().ToLowerInvariant();
        var hex = new string(q.Where(Uri.IsHexDigit).ToArray());
        var local = new JsonArray();
        foreach (var e in Store.Index) {
            var id = (string)e["id"];
            bool hit = (hex.Length >= 6 && (id.StartsWith(hex) || ((string)e["meta"]?["plainSha256"] ?? "").StartsWith(hex)))
                || ((string)e["name"] ?? "").ToLowerInvariant().Contains(q)
                || ((string)e["meta"]?["game"]?["title"] ?? "").ToLowerInvariant().Contains(q)
                || ((string)e["meta"]?["description"] ?? "").ToLowerInvariant().Contains(q);
            if (hit) local.Add(Slim(e));
        }
        var cloud = new JsonArray();
        if (clouds && hex.Length >= 6) {
            foreach (var r in Cloud.Remotes()) {
                try { foreach (var f in Cloud.List((string)r["name"])) if (((string)f["path"]).ToLowerInvariant().Contains(hex[..Math.Min(16, hex.Length)])) cloud.Add(f.DeepClone()); } catch { }
            }
        }
        return new JsonObject { ["local"] = local, ["cloud"] = cloud };
    }

    JsonNode Analyze(Job j, string path) {
        var ct = j.Cts.Token;
        var detect = Game.Detect(path);
        var a = Game.Analyze(path, s => Progress(j, s, 0, 0, true), ct);
        if (a["robloxVersion"] != null && !((JsonArray)detect["found"]).Any(f => (string)f["platform"] == "Roblox"))
            ((JsonArray)detect["found"]).Add(new JsonObject { ["game"] = "Roblox", ["platform"] = "Roblox", ["version"] = (string)a["robloxVersion"], ["source"] = "Roblox's recorder wrote its version into the video" });
        var len = new FileInfo(path).Length;
        var sha = Game.Sha256File(path, (d, t) => Progress(j, "Hashing the original", d, t), ct);
        return new JsonObject { ["analysis"] = a, ["detect"] = detect, ["sha256"] = sha, ["path"] = path, ["size"] = len };
    }

    JsonNode IndexBackup(Job j, JsonObject m) {
        var recipe = Store.Chain((string)m["chainId"]);
        var data = Encoding.UTF8.GetBytes(new JsonArray(Store.Index.Select(e => (JsonNode)e.DeepClone()).ToArray()).ToJsonString());
        var meta = new JsonObject { ["name"] = "bedrock-index.json", ["kind"] = "file", ["size"] = data.Length, ["created"] = DateTime.Now.ToString("s"), ["entries"] = Store.Index.Count, ["indexBackup"] = true };
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var fan = new FanOut(); var ups = new List<Cloud.Upload>();
        foreach (var r in (JsonArray)m["remotes"]) { var up = new Cloud.Upload((string)r, $"{Cloud.Root}/_index/index-{stamp}.rock"); ups.Add(up); fan.Targets.Add(new FanOut.Target { Name = (string)r, S = up.In }); }
        string localPath = null; FileStream lf = null;
        if (m["dir"] != null) { localPath = Unique(Path.Combine((string)m["dir"], $"bedrock-index-{stamp}.rock")); lf = new FileStream(localPath, FileMode.CreateNew); fan.Targets.Add(new FanOut.Target { Name = localPath, S = lf }); }
        if (fan.Targets.Count == 0) throw new BedrockError("Pick a cloud or a folder for the backup.");
        var res = Rock.Encrypt(new MemoryStream(data), data.Length, recipe, Keys(m), meta, fan, (s, d, t) => Progress(j, s, d, t, true), j.Cts.Token);
        lf?.Dispose();
        var done = new JsonArray();
        foreach (var up in ups) { try { up.Finish(); done.Add(up.Remote); } catch (Exception ex) { done.Add(up.Remote + " failed: " + ex.Message); } }
        Store.Settings["lastIndexBackup"] = DateTime.Now.ToString("s"); Store.SaveSettings();
        return new JsonObject { ["id"] = res.Sha256, ["clouds"] = done, ["local"] = localPath, ["entries"] = Store.Index.Count };
    }

    JsonNode IndexRestore(Job j, JsonObject m) {
        var from = (JsonObject)m["from"];
        Process cat = null; Stream src;
        if (from["remote"] != null) (cat, src) = Cloud.Cat((string)from["remote"], (string)from["path"]);
        else src = File.OpenRead((string)from["path"]);
        try {
            var bs = new BufferedStream(src);
            var p = Rock.Peek(bs);
            Recipe chain = m["chainId"] != null ? Store.Chain((string)m["chainId"]) : null;
            var u = Rock.Unlock(p, chain, Keys(m), s => Progress(j, s, 0, 0, true));
            if ((bool?)u.Meta["indexBackup"] != true) throw new BedrockError("That .rock isn't an index backup.");
            var ms = new MemoryStream(); Rock.Decrypt(bs, u, ms);
            var list = ((JsonArray)JsonNode.Parse(Encoding.UTF8.GetString(ms.ToArray()))).OfType<JsonObject>().ToList();
            int added = 0;
            foreach (var e in list) if (Store.Entry((string)e["id"]) == null) { Store.Index.Add((JsonObject)e.DeepClone()); added++; }
            Store.Index = Store.Index.OrderByDescending(x => (string)x["created"]).ToList();
            Store.SaveIndex();
            return new JsonObject { ["added"] = added, ["total"] = Store.Index.Count };
        } finally { try { if (cat != null && !cat.HasExited) cat.Kill(true); } catch { } src.Dispose(); }
    }

    static string Fmt(long b) => b >= 1L << 30 ? $"{b / (double)(1L << 30):0.0} GB" : b >= 1 << 20 ? $"{b / (double)(1 << 20):0} MB" : $"{b / 1024.0:0} KB";
}

static class N {
    [StructLayout(LayoutKind.Sequential)] public struct MARGINS { public int l, r, t, b; }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int l, t, r, b; }
    [StructLayout(LayoutKind.Sequential)] public struct NCCALCSIZE_PARAMS { public RECT r0, r1, r2; public IntPtr pos; }
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);
    [DllImport("dwmapi.dll")] public static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGINS m);
    [DllImport("user32.dll")] public static extern bool ReleaseCapture();
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
}
