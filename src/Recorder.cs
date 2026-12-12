// Medal-style recording. One GPU capture (FFmpeg ddagrab -> NVENC/AMF/QSV, x264 as a last resort) writes
// 4-second fragmented-MP4 pieces. "Save last N minutes" stitches the newest pieces together (byte copy, no
// re-encode, about a second); a recording appends pieces to its file as they finish, so it never needs twice
// the disk space. Audio: Windows loopback (what you hear) + optional microphone, fed to FFmpeg through pipes.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Bedrock;

public static class Recorder {
    public static Action<JsonObject> Event;
    static readonly object gate = new();
    static Process ff; static string capDir; static DateTime engineStart;
    static AudioPump desk, mic;
    static readonly List<Piece> pieces = new();       // finished pieces, oldest first
    static Rec current;
    static readonly List<Rec> finishing = new(); // stopped, still writing their last piece
    public static int Saving; // recordings being saved in the background
    static Thread watcher; static volatile bool stopping;
    public static string LastError;

    sealed class Piece { public string File; public double Start, Dur; public DateTime Wall; public long Size; }
    sealed class Rec {
        public JsonObject Session; public string Path; public FileStream Out; public int NextPiece; public DateTime Started, Ended; public bool Wrote;
        // pauses: each stretch of video between breaks is its own file, joined at the end with clean timestamps
        public byte[] Header; public List<string> Parts = new(); public List<double> PartDur = new(); public bool NewPart;
        public List<Brk> Breaks = new(); public Brk Open; public bool StopPaused;
        public DateTime? StopAt; // stopped: only pieces from before this go in
        public Dictionary<string, (JsonObject Game, double Sec)> Seen = new(); public JsonArray GameLog = new();
        // long recordings with the disk running low: finished parts go to a cloud while recording goes on
        public bool RollWanted, LowWarned; public List<Seg> Segs = new(); public int Uploading; public bool Saved;
    }
    /// a pause: when, why (your words), and what happened meanwhile - keyboard/mouse activity (only whether there
    /// was any, and whether the game was in front - never which keys) and Roblox server changes
    sealed class Seg { public int N; public List<string> Parts; public double StartT, Dur; public string File, Sha, Rock, Remote; public long Size; public bool Failed; }
    /// a part is kept to this size once parts are going to the cloud, so each one needs little room on its way out
    const long PartCap = 2L << 30;
    /// nothing Bedrock does after recording (joining, tidying up a file) may take the disk below this
    const long Floor = 3L << 30;
    static bool RoomFor(string path, long bytes) => Store.FreeOn(path) > bytes + bytes / 20 + Floor;
    static readonly HashSet<string> sending = new(StringComparer.OrdinalIgnoreCase);
    /// what the background work on long recordings is doing right now (shown next to "saving")
    public static volatile string PartStep;
    /// is this part file on its way to a cloud right now (so nothing else starts on it)
    public static bool Sending(string file) { lock (sending) return sending.Contains(file); }
    /// set by the app: send one finished part of a recording to a cloud (encrypted, checked); returns where it went
    public static Func<JsonObject, (string rock, string remote)> UploadPart;
    /// set by the app: is moving to a cloud on, and is there a cloud to move to?
    public static Func<bool> CanUseCloud;
    sealed class Brk { public DateTime From, To; public string Reason; public int InputSec, GameInputSec; public double? FirstGameInput; public bool GameRunningAtEnd; public string GameExe; }

    public static JsonObject Cfg {
        get {
            var c = Store.Settings["rec"] as JsonObject;
            if (c == null) { c = new JsonObject(); Store.Settings["rec"] = c; }
            void D(string k, JsonNode v) { if (c[k] == null) c[k] = v; }
            D("dir", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Bedrock"));
            D("fps", 60); D("quality", 23); D("bufferMin", 5); D("buffer", false); D("desktopAudio", true); D("mic", false);
            D("monitor", 0); D("encoder", "auto"); D("hkClip", "F8"); D("hkRecord", "Ctrl+F8"); D("hkPre", "Ctrl+Shift+F8"); D("hkPanel", "Ctrl+Shift+F9"); D("hkPause", "Ctrl+F9"); D("offload", true); D("offloadGb", 10); D("panelAuto", 20);
            // the first defaults clashed with NVIDIA's overlay (Alt+F9 / Alt+F10)
            if ((string)c["hkClip"] == "Alt+F10" && (string)c["hkRecord"] == "Alt+F9") { c["hkClip"] = "F8"; c["hkRecord"] = "Ctrl+F8"; c["hkPre"] = "Ctrl+Shift+F8"; }
            D("usernameMode", "show"); D("lockAfter", false);
            return c;
        }
    }
    public static bool Running => ff != null && !ff.HasExited;
    public static DateTime? Since => current?.Started;
    public static string Mode => (string)current?.Session["mode"];
    /// bytes to keep free on the recordings drive (setting in GB; stored as an int or a double)
    public static long KeepFree => (long)((double.TryParse(Cfg["offloadGb"]?.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var gb) ? gb : 10) * (1L << 30));
    public static DateTime? PausedSince => current?.Open?.From;
    public static string PauseReason => current?.Open?.Reason;

    public static void Pause(string reason) {
        Brk b;
        lock (gate) {
            var r = current ?? throw new BedrockError("Not recording.");
            if (r.Open != null) throw new BedrockError("Already paused.");
            var g = r.Session["game"] as JsonObject;
            b = r.Open = new Brk { From = DateTime.Now, Reason = CleanReason(reason), GameExe = (string)g?["platform"] == "Roblox" ? "RobloxPlayerBeta" : ((string)g?["exe"])?.Replace(".exe", "") };
        }
        new Thread(() => WatchBreak(b)) { IsBackground = true, Name = "break" }.Start();
        Event?.Invoke(new JsonObject { ["type"] = "recState" });
    }
    public static void Resume() {
        lock (gate) {
            var r = current ?? throw new BedrockError("Not recording.");
            if (r.Open == null) return;
            r.Open.To = DateTime.Now; r.Breaks.Add(r.Open); r.Open = null;
        }
        Event?.Invoke(new JsonObject { ["type"] = "recState" });
    }
    public static void BreakReason(string reason) { lock (gate) if (current?.Open is Brk b) b.Reason = CleanReason(reason); }
    static string CleanReason(string s) { s = (s ?? "").Replace('\n', ' ').Replace('\r', ' ').Trim(); return s.Length == 0 ? "Break" : s.Length > 80 ? s[..80] : s; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct LastInput { public uint Size, Time; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput li);
    /// once a second: was there any keyboard/mouse input, and was the game in front then? The few seconds around
    /// pressing pause/resume don't count (that's you pressing the hotkey or the button).
    static void WatchBreak(Brk b) {
        uint last = 0;
        while (true) {
            Thread.Sleep(1000);
            bool open; lock (gate) open = current?.Open == b;
            var li = new LastInput { Size = 8 };
            if (GetLastInputInfo(ref li) && li.Time != last) {
                bool first = last == 0; last = li.Time;
                var at = DateTime.Now.AddMilliseconds(-(uint)(Environment.TickCount - (int)li.Time));
                if (!first && at > b.From.AddSeconds(3) && (open || at < b.To.AddSeconds(-3))) {
                    b.InputSec++;
                    bool game = false;
                    try { GetWindowThreadProcessId(GetForegroundWindow(), out var pid); using var p = Process.GetProcessById(pid); game = b.GameExe != null && string.Equals(p.ProcessName, b.GameExe, StringComparison.OrdinalIgnoreCase); } catch { }
                    if (game) { b.GameInputSec++; b.FirstGameInput ??= Math.Round((at - b.From).TotalSeconds); }
                }
            }
            if (!open) break;
        }
        try { b.GameRunningAtEnd = b.GameExe != null && Process.GetProcessesByName(b.GameExe).Length > 0; } catch { }
    }

    // FFmpeg lives in a job that is closed with Bedrock: if Bedrock ends in any way (crash, Task Manager), the
    // capture ends too - nothing keeps recording in the background
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr a, string name);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int cls, ref JobInfo info, int size);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr proc);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct JobInfo { public long a, b; public uint LimitFlags; public UIntPtr c, d; public uint e; public UIntPtr f; public uint g, h; public ulong i, j, k, l, m, n; public UIntPtr o, p, q, r; } // JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    static IntPtr job;
    public static void Contain(Process p) {
        try {
            if (job == IntPtr.Zero) {
                job = CreateJobObject(IntPtr.Zero, null);
                var info = new JobInfo { LimitFlags = 0x2000 }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                if (!SetInformationJobObject(job, 9, ref info, System.Runtime.InteropServices.Marshal.SizeOf<JobInfo>())) Store.Log("job: kill-on-close not set");
            }
            AssignProcessToJobObject(job, p.Handle);
        } catch (Exception e) { Store.Log("job: " + e.Message); }
    }
    public static bool Recording => current != null;

    // ---------------- ffmpeg ----------------
    static string ffmpegPath;
    public static string FfMpeg {
        get {
            if (ffmpegPath != null && File.Exists(ffmpegPath)) return ffmpegPath;
            var probe = Game.FfProbe;
            if (probe != null) { var f = Path.Combine(Path.GetDirectoryName(probe), "ffmpeg.exe"); if (File.Exists(f)) return ffmpegPath = f; }
            return null;
        }
    }
    static string encoderCache;
    /// first GPU encoder that actually works on this PC (a 1-frame test), cached
    public static string Encoder() {
        var pick = (string)Cfg["encoder"];
        if (pick is not (null or "auto")) return pick;
        if (encoderCache != null) return encoderCache;
        foreach (var enc in new[] { "h264_nvenc", "h264_amf", "h264_qsv" }) {
            try {
                var p = Process.Start(new ProcessStartInfo(FfMpeg, $"-hide_banner -loglevel error -f lavfi -i color=black:s=256x144:d=0.1 -frames:v 1 -c:v {enc} -f null -") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true });
                p.StandardError.ReadToEnd(); p.WaitForExit(15000);
                if (p.ExitCode == 0) return encoderCache = enc;
            } catch { }
        }
        return encoderCache = "libx264";
    }

    public static void EnsureEngine() {
        lock (gate) {
            if (Running) return;
            if (FfMpeg == null) throw new BedrockError("FFmpeg isn't installed. Settings → Tools → Install FFmpeg.");
            var c = Cfg;
            capDir = Path.Combine(Store.TempDir, "capture", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Directory.CreateDirectory(capDir);
            pieces.Clear(); Total = 0; Dropped = 0;
            int fps = (int?)c["fps"] ?? 60, q = (int?)c["quality"] ?? 23;
            var enc = Encoder();
            var args = new List<string> { "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", $"ddagrab=output_idx={(int?)c["monitor"] ?? 0}:framerate={fps}:draw_mouse=1" };
            int ain = 0; var audioIns = new List<int>();
            desk = mic = null;
            if ((bool?)c["desktopAudio"] ?? true) {
                desk = AudioPump.Start(true);
                if (desk != null) { args.AddRange(new[] { "-thread_queue_size", "4096", "-f", desk.Fmt, "-ar", desk.Rate.ToString(), "-ac", desk.Channels.ToString(), "-i", desk.PipePath }); audioIns.Add(++ain); }
            }
            if ((bool?)c["mic"] ?? false) {
                mic = AudioPump.Start(false);
                if (mic != null) { args.AddRange(new[] { "-thread_queue_size", "4096", "-f", mic.Fmt, "-ar", mic.Rate.ToString(), "-ac", mic.Channels.ToString(), "-i", mic.PipePath }); audioIns.Add(++ain); }
            }
            args.AddRange(new[] { "-map", "0:v" });
            if (audioIns.Count == 2) { args.AddRange(new[] { "-filter_complex", "[1:a]aresample=48000[a1];[2:a]aresample=48000,pan=stereo|c0=c0|c1=c0[a2];[a1][a2]amix=inputs=2:duration=longest:normalize=0[a]", "-map", "[a]" }); }
            else if (audioIns.Count == 1) args.AddRange(new[] { "-map", "1:a" });
            // NVENC/AMF take the GPU frames directly; QSV and x264 need them copied to system memory first
            if (enc == "h264_nvenc") args.AddRange(new[] { "-c:v", enc, "-preset", "p4", "-tune", "hq", "-rc", "vbr", "-cq", q.ToString(), "-b:v", "0", "-maxrate", "40M", "-bufsize", "40M" });
            else if (enc == "h264_amf") args.AddRange(new[] { "-c:v", enc, "-quality", "balanced", "-rc", "cqp", "-qp_i", q.ToString(), "-qp_p", (q + 2).ToString() });
            else if (enc == "h264_qsv") args.AddRange(new[] { "-vf", "hwdownload,format=bgra,format=nv12", "-c:v", enc, "-global_quality", q.ToString() });
            else args.AddRange(new[] { "-vf", "hwdownload,format=bgra,format=yuv420p", "-c:v", "libx264", "-preset", "veryfast", "-crf", q.ToString() });
            args.AddRange(new[] { "-g", (fps * 2).ToString() });
            if (audioIns.Count > 0) args.AddRange(new[] { "-c:a", "aac", "-b:a", "160k" });
            args.AddRange(new[] { "-f", "hls", "-hls_time", "4", "-hls_segment_type", "fmp4", "-hls_list_size", "0", "-hls_fmp4_init_filename", "init.mp4",
                "-hls_segment_filename", Path.Combine(capDir, "seg_%06d.m4s"), Path.Combine(capDir, "live.m3u8") });
            var psi = new ProcessStartInfo(FfMpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardInput = true, WorkingDirectory = capDir }; // init.mp4 lands in the working dir
            foreach (var a in args) psi.ArgumentList.Add(a);
            engineStart = DateTime.Now;
            ff = Process.Start(psi);
            Contain(ff);
            try { ff.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }
            var errBuf = new StringBuilder();
            ff.ErrorDataReceived += (_, e) => { if (e.Data != null && errBuf.Length < 4000) errBuf.AppendLine(e.Data); };
            ff.BeginErrorReadLine();
            desk?.Go(); mic?.Go();
            ff.EnableRaisingEvents = true;
            ff.Exited += (_, _) => { if (!stopping) { LastError = errBuf.ToString().Trim(); Store.Log("recorder stopped: " + LastError); Event?.Invoke(new JsonObject { ["type"] = "recError", ["error"] = LastError.Length > 0 ? LastError : "The capture stopped." }); } };
            stopping = false;
            watcher = new Thread(Watch) { IsBackground = true, Priority = ThreadPriority.BelowNormal }; watcher.Start();
            PingMeter.Start();
            Event?.Invoke(new JsonObject { ["type"] = "recState" });
        }
    }

    public static void StopEngine() {
        lock (gate) {
            if (!Running) return;
            stopping = true;
            try { ff.StandardInput.Write('q'); ff.StandardInput.Flush(); } catch { }
            if (!ff.WaitForExit(6000)) try { ff.Kill(); } catch { }
            ff = null;
            desk?.Dispose(); mic?.Dispose(); desk = mic = null;
            PingMeter.Stop();
        }
        Thread.Sleep(300);
        lock (gate) { try { if (capDir != null) Directory.Delete(capDir, true); } catch { } pieces.Clear(); }
        Event?.Invoke(new JsonObject { ["type"] = "recState" });
    }

    // ---------------- the piece list (read from the live playlist) ----------------
    static void Watch() {
        var pl = Path.Combine(capDir, "live.m3u8");
        while (!stopping && Running) {
            Thread.Sleep(500);
            try { Scan(pl); Trim(); Append(); } catch (Exception e) { Store.Log("recorder watch: " + e.Message); }
        }
        try { Scan(pl); Append(); } catch { }
    }
    static void Scan(string pl) {
        if (!File.Exists(pl)) return;
        string[] lines;
        using (var fs = new FileStream(pl, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) using (var r = new StreamReader(fs)) lines = r.ReadToEnd().Split('\n');
        double t = 0, dur = 0; int idx = 0;
        lock (gate) {
            foreach (var raw in lines) {
                var l = raw.Trim();
                if (l.StartsWith("#EXTINF:")) dur = double.Parse(l[8..].TrimEnd(','), System.Globalization.CultureInfo.InvariantCulture);
                else if (l.EndsWith(".m4s")) {
                    if (idx >= Total) {
                        var f = Path.Combine(capDir, l);
                        pieces.Add(new Piece { File = f, Start = t, Dur = dur, Wall = engineStart.AddSeconds(t), Size = File.Exists(f) ? new FileInfo(f).Length : 0 });
                        Total++;
                    }
                    t += dur; idx++;
                }
            }
        }
    }
    static int Total;   // pieces ever seen (including deleted ones)
    static int Dropped; // pieces deleted from the front
    static void Trim() {
        // keep the replay window; a running recording holds on to what it hasn't copied yet
        double keep = ((int?)Cfg["bufferMin"] ?? 5) * 60 + 8;
        lock (gate) {
            while (pieces.Count > 2) {
                var p = pieces[0];
                var age = (DateTime.Now - p.Wall).TotalSeconds - p.Dur;
                bool heldByRec = (current != null && current.NextPiece <= Dropped) || finishing.Any(f => f.NextPiece <= Dropped);
                if (age < keep || heldByRec) break;
                try { File.Delete(p.File); } catch { }
                pieces.RemoveAt(0); Dropped++;
            }
        }
    }
    static void Append() { lock (gate) if (current != null) AppendTo(current); }
    static void AppendTo(Rec r) {
        lock (gate) {
            while (r.NextPiece < Dropped + pieces.Count) {
                var p = pieces[r.NextPiece - Dropped];
                if (r.StopAt is DateTime sa && p.Wall >= sa) break; // started after you pressed stop
                if (r.Header == null) { r.Header = Init(); r.Out.Write(r.Header); } // the capture's header is complete once its first piece is
                // during a pause: skip the piece (the one in progress when you pause/resume is kept)
                bool inBreak = (r.Open != null && p.Wall >= r.Open.From) || (r.StopPaused && p.Wall >= r.Breaks[^1].From) || r.Breaks.Any(b => p.Wall >= b.From && p.Wall.AddSeconds(p.Dur) <= b.To);
                if (inBreak) { r.NextPiece++; if (r.Wrote) r.NewPart = true; continue; }
                if (r.RollWanted && r.Wrote && r.Header != null) Roll(r);
                if (r.NewPart) {
                    r.NewPart = false; r.Out.Dispose();
                    var next = r.Path + $".part{r.Parts.Count + 1}";
                    r.Parts.Add(next); r.PartDur.Add(0);
                    r.Out = new FileStream(next, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1 << 20); r.Out.Write(r.Header);
                }
                r.PartDur[^1] += p.Dur;
                if (!r.Wrote) { r.Wrote = true; r.Session["started"] = p.Wall.ToString("o"); } // when the video's first frame was taken
                r.Ended = p.Wall.AddSeconds(p.Dur);
                using (var src = new FileStream(p.File, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) src.CopyTo(r.Out);
                r.Out.Flush();
                r.NextPiece++;
            }
        }
    }

    // ---------------- clips ("save the last N minutes") ----------------
    public static JsonObject SaveClip(double minutes, JsonObject game, JsonObject meta = null) {
        if (!Running) throw new BedrockError("The replay buffer isn't on.");
        var asked = DateTime.Now;
        // wait for the piece that contains "now" to be finished (max ~5 s)
        for (int i = 0; i < 60; i++) { lock (gate) { if (pieces.Count > 0 && pieces[^1].Wall.AddSeconds(pieces[^1].Dur) >= asked.AddSeconds(-0.5)) break; } Thread.Sleep(100); }
        List<Piece> take;
        lock (gate) take = pieces.Where(p => p.Wall.AddSeconds(p.Dur) >= asked.AddMinutes(-minutes)).ToList();
        if (take.Count == 0) throw new BedrockError("Nothing in the buffer yet.");
        var session = NewSession("clip", game, meta);
        var path = OutPath(session, "Clip");
        var part = path + ".part";
        try {
            using var o = new FileStream(part, FileMode.CreateNew);
            o.Write(Init());
            foreach (var p in take) using (var s = new FileStream(p.File, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) s.CopyTo(o);
        } catch { try { File.Delete(part); } catch { } throw; }
        Rewrap(part, path);
        session["started"] = take[0].Wall.ToString("o"); session["ended"] = take[^1].Wall.AddSeconds(take[^1].Dur).ToString("o");
        session["duration"] = Math.Round(take.Sum(p => p.Dur), 1);
        return Finish(session, path);
    }

    // ---------------- recordings ----------------
    /// the capture's header piece (init.mp4), once FFmpeg has finished writing it (it's locked while being written)
    static byte[] Init() {
        var f = Path.Combine(capDir, "init.mp4");
        byte[] prev = null;
        for (int i = 0; i < 100; i++) {
            try {
                using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var b = new byte[fs.Length]; fs.ReadExactly(b);
                if (b.Length > 0 && prev != null && b.AsSpan().SequenceEqual(prev)) return b;
                prev = b;
            } catch (IOException) { }
            if (!Running) break;
            Thread.Sleep(100);
        }
        throw new BedrockError("The capture didn't start. " + (LastError ?? ""));
    }

    /// the session a recording is about to get (so the verified panel can show its code before it starts)
    public static JsonObject Preview(string mode, JsonObject game, JsonObject meta) => NewSession(mode, game, meta);

    public static JsonObject Start(string mode, JsonObject game, JsonObject meta, JsonObject preset = null, bool nextPiece = false) {
        EnsureEngine(); // no waiting for the capture's first piece: the recording starts now, its header is added with that piece
        Rec r;
        lock (gate) {
            if (current != null) throw new BedrockError("Already recording.");
            var session = preset ?? NewSession(mode, game, meta);
            var path = OutPath(session, mode == "prerecord" ? "Verified" : mode == "detailed" ? "Session" : "Recording");
            r = new Rec { Session = session, Path = path, Started = DateTime.Now, Out = new FileStream(path + ".part", FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1 << 20) };
            r.Parts.Add(path + ".part"); r.PartDur.Add(0);
            // normally from the piece in progress right now (so the last seconds are kept); for a verified recording
            // from the next one, which starts after the panel is on screen
            r.NextPiece = Dropped + pieces.Count + (nextPiece ? 1 : 0);
            current = r;
            session["started"] = DateTime.Now.ToString("o");
        }
        new Thread(() => WatchGame(r)) { IsBackground = true, Name = "rec-game" }.Start();
        Event?.Invoke(new JsonObject { ["type"] = "recState" });
        return (JsonObject)r.Session.DeepClone();
    }

    /// Stops at once (a new recording can start straight away); the last piece is then written and the file is
    /// finished in the calling thread. `captured` runs as soon as the last frame is in (the verified panel goes then).
    public static JsonObject Stop(JsonObject extra = null, Action captured = null) {
        Rec r; var stopAt = DateTime.Now;
        lock (gate) {
            r = current ?? throw new BedrockError("Not recording.");
            current = null; r.StopAt = stopAt; finishing.Add(r); Saving++;
            if (r.Open != null) { r.Open.To = stopAt; r.Breaks.Add(r.Open); r.Open = null; r.StopPaused = true; } // stopped while paused: nothing after the pause is kept
        }
        Event?.Invoke(new JsonObject { ["type"] = "recState", ["finishing"] = true });
        try { return StopFinish(r, stopAt, extra, captured); }
        finally { lock (gate) { finishing.Remove(r); Saving--; } Event?.Invoke(new JsonObject { ["type"] = "recState" }); }
    }
    static JsonObject StopFinish(Rec r, DateTime stopAt, JsonObject extra, Action captured) {
        for (int i = 0; i < 70; i++) { lock (gate) { if (pieces.Count > 0 && pieces[^1].Wall.AddSeconds(pieces[^1].Dur) >= stopAt.AddSeconds(-0.5)) break; } Thread.Sleep(100); }
        lock (gate) { AppendTo(r); r.Out.Dispose(); finishing.Remove(r); }
        try { captured?.Invoke(); } catch { }
        r.Session["ended"] = (r.Wrote ? r.Ended : stopAt).ToString("o");
        r.Session["duration"] = Math.Round((stopAt - r.Started).TotalSeconds, 1);
        if (extra != null) foreach (var (k, v) in extra) r.Session[k] = v?.DeepClone();
        lock (gate) if (!((bool?)Cfg["buffer"] ?? false) && current == null && finishing.Count == 0) StopEngine();
        if (r.Breaks.Count > 0) r.Session["breaks"] = BreakInfo(r);
        DecideGame(r);
        if (r.Segs.Count > 0) {
            // a part still being made: wait for its file and hash (minutes at most); the upload itself carries on
            // after the recording is saved and updates its entry when done, so stopping never waits for the internet
            for (int i = 0; i < 30 * 60 * 20 && r.Segs.Any(x => x.Sha == null && !x.Failed); i++) Thread.Sleep(50);
            lock (gate) {
                r.Session["segments"] = new JsonArray(r.Segs.Select(x => (JsonNode)new JsonObject {
                    ["n"] = x.N, ["t"] = Math.Round(x.StartT), ["duration"] = Math.Round(x.Dur, 1), ["size"] = x.Size, ["sha256"] = x.Sha,
                    ["rock"] = x.Rock, ["remote"] = x.Remote, ["file"] = x.Rock == null ? (x.File ?? x.Parts.FirstOrDefault()) : null,
                }).ToArray());
            }
        }
        if (r.Header == null) { foreach (var f in r.Parts) try { File.Delete(f); } catch { } throw new BedrockError("Stopped before anything was recorded."); }
        var parts = r.Parts.Where(f => File.Exists(f) && new FileInfo(f).Length > r.Header.Length).ToList();
        if (parts.Count <= 1) { if (parts.Count == 1 && parts[0] != r.Path + ".part") File.Move(parts[0], r.Path + ".part", true); Rewrap(r.Path + ".part", r.Path); }
        else Join(r, parts);
        foreach (var f in r.Parts) try { if (File.Exists(f)) File.Delete(f); } catch { }
        var done = Finish(r.Session, r.Path);
        // from now on a part reaching the cloud updates the saved entry; one that got there while saving is caught up here
        List<Seg> there; lock (gate) { r.Saved = true; there = r.Segs.Where(x => x.Rock != null).ToList(); }
        foreach (var x in there) Sessions.PartMoved((string)done["id"], x.N, x.Rock, x.Remote);
        return done;
    }

    /// the game in front right now: Roblox (from its log), Minecraft (window title), else the app's product name
    public static JsonObject GuessGame() {
        if (Roblox.IsRunning()) { var r = Roblox.Current(); if (r["name"] != null) { var g = new JsonObject(); foreach (var k in new[] { "platform", "name", "fullName", "placeId", "universeId", "rootPlaceId", "creator", "icon", "iconUrl" }) if (r[k] != null) g[k] = r[k].DeepClone(); return g; } }
        try {
            var h = GetForegroundWindow(); GetWindowThreadProcessId(h, out var pid);
            using var p = Process.GetProcessById(pid);
            var title = p.MainWindowTitle ?? "";
            if (p.ProcessName is "javaw" or "java" && title.StartsWith("Minecraft")) { var m = Regex.Match(title, @"(\d+\.\d+(\.\d+)?)"); return new JsonObject { ["platform"] = "Minecraft", ["name"] = "Minecraft", ["version"] = m.Success ? m.Value : null }; }
            if (p.ProcessName is not ("explorer" or "Bedrock" or "msedgewebview2")) { var prod = p.MainModule?.FileVersionInfo.ProductName; if (!string.IsNullOrWhiteSpace(prod)) return new JsonObject { ["name"] = prod.Trim(), ["exe"] = p.ProcessName + ".exe" }; }
        } catch { }
        return new JsonObject { ["name"] = "Desktop" };
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);

    public static JsonObject State() {
        lock (gate) {
            return new JsonObject {
                ["running"] = Running, ["recording"] = current != null, ["buffer"] = (bool?)Cfg["buffer"] ?? false,
                ["mode"] = (string)current?.Session["mode"], ["since"] = current?.Started.ToString("o"),
                ["paused"] = current?.Open?.From.ToString("o"), ["pauseReason"] = current?.Open?.Reason, ["breaks"] = current?.Breaks.Count ?? 0, ["saving"] = Saving, ["partStep"] = PartStep,
                ["bufferSec"] = Math.Round(pieces.Sum(p => p.Dur)), ["bufferBytes"] = pieces.Sum(p => p.Size),
                ["recBytes"] = current?.Out.Length ?? 0, ["encoder"] = encoderCache, ["ffmpeg"] = FfMpeg != null, ["error"] = LastError,
                ["session"] = current?.Session.DeepClone(),
            };
        }
    }

    // ---------------- long recordings: parts to the cloud ----------------
    /// close what's been recorded so far as a part (it's finished and uploaded in the background) and carry on
    /// in a new file - no frame is lost, the next piece simply goes into the new file
    static void Roll(Rec r) {
        r.RollWanted = false; r.NewPart = false;
        r.Out.Dispose();
        var seg = new Seg { N = r.Segs.Count + 1, Parts = r.Parts.ToList(), StartT = r.Segs.Sum(x => x.Dur), Dur = r.PartDur.Sum() };
        r.Segs.Add(seg); r.Uploading++;
        var next = r.Path + $".s{seg.N + 1}.part";
        r.Parts = new List<string> { next }; r.PartDur = new List<double> { 0 };
        r.Out = new FileStream(next, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1 << 20); r.Out.Write(r.Header);
        new Thread(() => FinishSegment(r, seg)) { IsBackground = true, Name = "rec-part" }.Start();
        Event?.Invoke(new JsonObject { ["type"] = "recPart", ["n"] = seg.N, ["state"] = "uploading" });
    }
    static void FinishSegment(Rec r, Seg seg) {
        try {
            var file = Path.Combine(Path.GetDirectoryName(r.Path), Path.GetFileNameWithoutExtension(r.Path) + $" part {seg.N}.mp4");
            PartStep = $"getting part {seg.N} ready"; Event?.Invoke(new JsonObject { ["type"] = "recState" });
            ConcatTo(seg.Parts, r.Header, file);
            seg.File = file; seg.Size = new FileInfo(file).Length;
            using (var f = File.OpenRead(file)) seg.Sha = Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
            foreach (var p in seg.Parts) try { File.Delete(p); } catch { }
            var info = (JsonObject)r.Session.DeepClone();
            info["file"] = file; info["sha256"] = seg.Sha; info["title"] = $"{(string)r.Session["title"] ?? "Recording"} - part {seg.N}"; info["id"] = (string)r.Session["id"] + "-p" + seg.N;
            info["started"] = r.Started.AddSeconds(seg.StartT).ToString("o");
            // locked (it locks itself when idle): encrypting needs the vault, so the part waits here, safe on disk
            if (!Vault.Unlocked) { PartStep = $"part {seg.N} waits for you to unlock Bedrock"; Event?.Invoke(new JsonObject { ["type"] = "recState" }); while (!Vault.Unlocked) Thread.Sleep(2000); }
            lock (sending) sending.Add(file);
            PartStep = $"sending part {seg.N} to the cloud"; Event?.Invoke(new JsonObject { ["type"] = "recState" });
            (string rock, string remote) up;
            try { up = UploadPart(info); } finally { lock (sending) sending.Remove(file); }
            var (rock, remote) = up;
            bool saved;
            lock (gate) { seg.Rock = rock; seg.Remote = remote; saved = r.Saved; }
            if (saved) Sessions.PartMoved((string)r.Session["id"], seg.N, rock, remote); // the recording was already saved: its entry is updated
            try { File.Delete(file); } catch { }
            Event?.Invoke(new JsonObject { ["type"] = "recPart", ["n"] = seg.N, ["state"] = "inCloud", ["remote"] = remote, ["size"] = seg.Size, ["saved"] = saved });
        } catch (Exception e) {
            seg.Failed = true; Store.Log("part to cloud: " + e.Message);
            Event?.Invoke(new JsonObject { ["type"] = "recPart", ["n"] = seg.N, ["state"] = "kept", ["error"] = e.Message });
        } finally { lock (gate) r.Uploading--; PartStep = null; Event?.Invoke(new JsonObject { ["type"] = "recState" }); }
    }
    /// pieces -> one MP4 (stream copy). That needs room for a second copy; without it (or if it fails) the pieces
    /// are stitched together in place, which needs no extra space - the result is the same video, just without
    /// the up-front index, so it still plays (seeking is a little slower)
    static void ConcatTo(List<string> parts, byte[] header, string outFile) {
        long total = parts.Sum(f => new FileInfo(f).Length);
        if (!RoomFor(outFile, total)) { Store.Log("part: low on space, stitching in place"); Stitch(parts, header.Length, outFile); return; }
        var list = outFile + ".join.txt";
        try {
            File.WriteAllText(list, string.Join("\n", parts.Select(f => "file '" + f.Replace("'", "'\\''") + "'")));
            var p = Process.Start(new ProcessStartInfo(FfMpeg, $"-hide_banner -loglevel error -y -f concat -safe 0 -i \"{list}\" -map 0 -c copy -movflags +faststart \"{outFile}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true });
            Contain(p);
            var err = p.StandardError.ReadToEndAsync(); p.WaitForExit();
            if (p.ExitCode == 0 && File.Exists(outFile)) return;
            Store.Log("concat failed: " + err.Result);
        } catch (Exception e) { Store.Log("concat: " + e.Message); }
        finally { try { File.Delete(list); } catch { } }
        try { File.Delete(outFile); } catch { }
        Stitch(parts, header.Length, outFile);
    }
    /// the first piece file grows by the others (each deleted once copied), then takes the final name
    static void Stitch(List<string> parts, int headerLen, string outFile) {
        using (var o = new FileStream(parts[0], FileMode.Append, FileAccess.Write, FileShare.Read, 1 << 20))
            foreach (var f in parts.Skip(1)) { using (var i = File.OpenRead(f)) { i.Position = headerLen; i.CopyTo(o); } o.Flush(); File.Delete(f); }
        File.Move(parts[0], outFile, true);
    }
    /// every few seconds while recording: room on the disk. Low -> the part so far goes to a cloud; no cloud and
    /// almost full -> the recording is stopped and saved before Windows runs out of space
    static void CheckDisk(Rec r) {
        long free = Store.FreeOn(r.Path), min = KeepFree;
        long partBytes; lock (gate) partBytes = r.Out?.Length ?? 0;
#if DEBUG
        if (int.TryParse(Environment.GetEnvironmentVariable("BEDROCK_TEST_ROLL_SEC"), out var testSec) && r.Uploading == 0 && r.PartDur.Sum() >= testSec) { r.RollWanted = true; return; }
#endif
        bool cloud = CanUseCloud?.Invoke() == true;
        // roll while there's still room to turn the part into a normal MP4 (it needs a second copy for a moment);
        // once parts are going out, keep each one small so the disk never swings far
        long need = partBytes + partBytes / 20 + (512L << 20);
        bool going = r.Segs.Count > 0 && free < min + (4L << 30);
        if (cloud && r.Uploading == 0 && partBytes > (256L << 20) && (free < min || free - need < min / 2 || (going && partBytes > PartCap))) r.RollWanted = true;
        if (free < (3L << 30) && !r.LowWarned) { r.LowWarned = true; Event?.Invoke(new JsonObject { ["type"] = "diskLow", ["free"] = free, ["cloud"] = cloud }); }
        if (free < (1200L << 20)) Event?.Invoke(new JsonObject { ["type"] = "diskFull", ["free"] = free });
    }

    // ---------------- which game this recording is of ----------------
    static string GameKey(JsonObject g) => g?["placeId"] != null ? "place:" + g["placeId"] : "name:" + ((string)g?["name"] ?? "Desktop");
    static bool IsDesk(JsonObject g) => g == null || ((string)g["name"] ?? "Desktop") == "Desktop";
    static bool IsGame(JsonObject g) => !IsDesk(g) && g["platform"] != null; // Roblox / Minecraft, not "whatever app is in front"

    /// every few seconds: what's being played. Starting without a game and then joining one makes it that game's
    /// recording right away (the verified panel switches too); at the end the game played longest wins.
    static void WatchGame(Rec r) {
        string lastKey = null;
        while (true) {
            Thread.Sleep(4000);
            lock (gate) if (current != r) break;
            try { CheckDisk(r); } catch { }
            if (r.Open != null) continue; // on a break
            JsonObject g; try { g = GuessGame(); } catch { continue; }
            if (!IsGame(g)) { lastKey = null; continue; }
            var k = GameKey(g);
            lock (gate) r.Seen[k] = (g, (r.Seen.TryGetValue(k, out var x) ? x.Sec : 0) + 4);
            if (k == lastKey && !IsGame(r.Session["game"] as JsonObject)) SetGame(r, g, "joined");
            lastKey = k;
        }
    }
    static void SetGame(Rec r, JsonObject g, string how) {
        string from;
        lock (gate) {
            var old = r.Session["game"] as JsonObject; from = (string)old?["name"] ?? "Desktop";
            if (GameKey(old) == GameKey(g)) return;
            var ng = new JsonObject(); foreach (var k in new[] { "platform", "name", "fullName", "placeId", "universeId", "rootPlaceId", "creator", "icon", "iconUrl", "version", "exe" }) if (g[k] != null) ng[k] = g[k].DeepClone();
            r.Session["game"] = ng;
            r.GameLog.Add(new JsonObject { ["t"] = Math.Round((DateTime.Now - r.Started).TotalSeconds), ["from"] = from, ["to"] = (string)ng["name"], ["how"] = how });
            // the account too, if the recording started before Roblox knew who you are
            if (r.Session["account"] == null && (string)ng["platform"] == "Roblox") {
                try {
                    var cur = Roblox.Current();
                    if (cur["userId"] != null) r.Session["account"] = AccountKey("Roblox", "id:" + cur["userId"]);
                    if (r.Session["username"] == null && (string)cur["username"] is string un) {
                        r.Session["username"] = un;
                        if ((string)r.Session["usernameMode"] == "hash") { r.Session["usernameSalt"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant(); r.Session["usernameSha256"] = UserHash(un, (string)r.Session["usernameSalt"]); }
                    }
                } catch { }
            }
        }
        Event?.Invoke(new JsonObject { ["type"] = "recGame", ["game"] = (string)g["name"], ["from"] = from, ["how"] = how });
    }
    /// at the end: if another game clearly took most of the time, it's that game's recording. Then the file is
    /// written into that game's folder.
    static void DecideGame(Rec r) {
        var cur = r.Session["game"] as JsonObject; var ck = GameKey(cur);
        var best = r.Seen.Where(kv => IsGame(kv.Value.Game)).OrderByDescending(kv => kv.Value.Sec).FirstOrDefault();
        double curSec = r.Seen.TryGetValue(ck, out var c) ? c.Sec : 0;
        if (best.Value.Game != null && best.Key != ck && (!IsGame(cur) || (best.Value.Sec >= 60 && best.Value.Sec > curSec * 2))) SetGame(r, best.Value.Game, "played most");
        if (r.GameLog.Count > 0) r.Session["gameChanges"] = r.GameLog.DeepClone();
        if (r.Seen.Count > 1) r.Session["gameTime"] = new JsonArray(r.Seen.Values.Where(v => IsGame(v.Game)).OrderByDescending(v => v.Sec).Take(6).Select(v => (JsonNode)new JsonObject { ["name"] = (string)v.Game["name"], ["seconds"] = v.Sec }).ToArray());
        var dir = GameDir(r.Session["game"] as JsonObject);
        if (!string.Equals(Path.GetDirectoryName(r.Path), dir, StringComparison.OrdinalIgnoreCase)) {
            Directory.CreateDirectory(dir);
            var np = Path.Combine(dir, Path.GetFileName(r.Path));
            for (int i = 2; File.Exists(np); i++) np = Path.Combine(dir, Path.GetFileNameWithoutExtension(r.Path) + $" ({i}).mp4");
            r.Path = np;
        }
    }

    /// where each break sits in the video, and what it says about it
    static JsonArray BreakInfo(Rec r) {
        var t0 = DateTime.TryParse((string)r.Session["started"], out var x) ? x : r.Started;
        var arr = new JsonArray(); double before = 0;
        foreach (var b in r.Breaks) {
            var len = (b.To - b.From).TotalSeconds;
            var ev = Roblox.Events(b.From, b.To);
            arr.Add(new JsonObject {
                ["t"] = Math.Max(0, Math.Round((b.From - t0).TotalSeconds - before)), // position in the video
                ["from"] = b.From.ToString("o"), ["to"] = b.To.ToString("o"), ["seconds"] = Math.Round(len), ["reason"] = b.Reason,
                ["inputSeconds"] = b.InputSec, ["gameInputSeconds"] = b.GameInputSec, ["firstGameInput"] = b.FirstGameInput,
                ["noGameInput"] = b.GameExe != null && b.GameInputSec == 0, ["gameRunningAtEnd"] = b.GameExe != null ? b.GameRunningAtEnd : null,
                ["leaves"] = ev.Count(e => e.Kind == "leave"), ["joins"] = ev.Count(e => e.Kind == "join"),
            });
            before += len;
        }
        return arr;
    }
    /// wall-clock moment -> position in the video (breaks taken out); null while inside a break
    static double? VideoTime(JsonObject s, DateTime t0, DateTime w) {
        double off = (w - t0).TotalSeconds;
        foreach (var b in (s["breaks"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()) {
            var f = DateTime.Parse((string)b["from"]); var to = DateTime.Parse((string)b["to"]);
            if (w >= to) off -= (to - f).TotalSeconds; else if (w >= f) return null;
        }
        return Math.Max(0, Math.Round(off));
    }
    static string Len(double sec) => sec < 60 ? $"{sec:0} s" : sec < 3600 ? $"{sec / 60:0} min" : $"{(int)(sec / 3600)} h {sec % 3600 / 60:0} min";
    /// several stretches (with breaks between) -> one MP4 with continuous timestamps and a chapter at each break
    static void Join(Rec r, List<string> parts) {
        if (r.Segs.Count > 0) { ConcatTo(parts, r.Header, r.Path); return; } // chapters only for one-file recordings
        if (!RoomFor(r.Path, parts.Sum(f => new FileInfo(f).Length))) { Store.Log("join: low on space, stitching in place"); Stitch(parts, r.Header.Length, r.Path); return; } // no chapters, but no second copy
        var dir = System.IO.Path.GetDirectoryName(r.Path); var tag = Guid.NewGuid().ToString("n")[..8];
        var list = System.IO.Path.Combine(dir, $".join-{tag}.txt"); var meta = System.IO.Path.Combine(dir, $".chapters-{tag}.txt");
        try {
            File.WriteAllText(list, string.Join("\n", parts.Select(f => "file '" + f.Replace("'", "'\\''") + "'")));
            string Esc(string v) => Regex.Replace(v, @"([=;#\\\n])", "\\$1");
            var sb = new StringBuilder(";FFMETADATA1\n"); double at = 0; var brk = r.Session["breaks"] as JsonArray;
            for (int i = 0; i < parts.Count; i++) {
                var d = i < r.PartDur.Count ? r.PartDur[r.Parts.IndexOf(parts[i])] : 0;
                var title = i == 0 ? "Start" : $"After break: {(string)brk?[i - 1]?["reason"] ?? "Break"} ({Len((double?)brk?[i - 1]?["seconds"] ?? 0)})";
                sb.Append($"[CHAPTER]\nTIMEBASE=1/1000\nSTART={(long)(at * 1000)}\nEND={(long)((at + d) * 1000)}\ntitle={Esc(title)}\n");
                at += d;
            }
            File.WriteAllText(meta, sb.ToString());
            var p = Process.Start(new ProcessStartInfo(FfMpeg, $"-hide_banner -loglevel error -y -f concat -safe 0 -i \"{list}\" -i \"{meta}\" -map 0 -map_metadata 1 -map_chapters 1 -c copy -movflags +faststart \"{r.Path}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true });
            Contain(p);
            var err = p.StandardError.ReadToEndAsync(); p.WaitForExit();
            if (p.ExitCode == 0 && File.Exists(r.Path)) return;
            Store.Log("join failed: " + err.Result);
        } catch (Exception e) { Store.Log("join: " + e.Message); }
        finally { try { File.Delete(list); } catch { } try { File.Delete(meta); } catch { } }
        // fallback: one file with a gap in its timeline (still every frame that was recorded)
        try { File.Delete(r.Path); } catch { }
        using (var o = new FileStream(r.Path + ".part", FileMode.Create)) { o.Write(r.Header); foreach (var f in parts) { using var i = File.OpenRead(f); i.Position = r.Header.Length; i.CopyTo(o); } }
        Rewrap(r.Path + ".part", r.Path);
    }

    /// stitched pieces -> a normal MP4 that starts at 0:00, knows its length and seeks instantly (stream copy,
    /// no re-encode). Needs room for a second copy for a moment; without it the stitched file is kept as is.
    static void Rewrap(string part, string final) {
        long size = new FileInfo(part).Length;
        if (RoomFor(final, size)) {
            try {
                var p = Process.Start(new ProcessStartInfo(FfMpeg, $"-hide_banner -loglevel error -y -i \"{part}\" -map 0 -c copy -movflags +faststart \"{final}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true });
                Contain(p);
                var err = p.StandardError.ReadToEndAsync(); p.WaitForExit();
                if (p.ExitCode == 0 && File.Exists(final) && new FileInfo(final).Length > size / 2) { File.Delete(part); return; }
                Store.Log("rewrap failed: " + err.Result);
                try { File.Delete(final); } catch { }
            } catch (Exception e) { Store.Log("rewrap: " + e.Message); }
        }
        File.Move(part, final);
    }

    // ---------------- sessions ----------------
    static JsonObject NewSession(string mode, JsonObject game, JsonObject meta) {
        var s = new JsonObject {
            ["id"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(), ["mode"] = mode,
            ["created"] = DateTime.Now.ToString("o"), ["game"] = game?.DeepClone(),
            ["bedrock"] = "1.2", ["encoder"] = encoderCache ?? Encoder(), ["fps"] = (int?)Cfg["fps"] ?? 60,
        };
        if (meta != null) foreach (var (k, v) in meta) if (k is "title" or "description" or "username" or "usernameMode" or "tags" or "markers") s[k] = v?.DeepClone();
        // which account played: the Roblox user id (it never changes, unlike names) turned into a keyed hash, so
        // recordings group by account without the id itself being stored anywhere
        var who = meta?["userId"]?.ToString() is string uid && uid.Length > 0 ? "id:" + uid : (string)s["username"] is string un && un.Length > 0 ? "name:" + un : null;
        if (who != null) s["account"] = AccountKey((string)game?["platform"] ?? "", who);
        // a hashed username gets a random salt that stays in the vault: on its own the hash can't be checked against
        // a list of usernames, and you can still prove it later by sharing the name + salt
        if ((string)s["usernameMode"] == "hash" && !string.IsNullOrEmpty((string)s["username"])) {
            s["usernameSalt"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            s["usernameSha256"] = UserHash((string)s["username"], (string)s["usernameSalt"]);
        }
        return s;
    }
    static string Safe(string s) { var bad = Path.GetInvalidFileNameChars(); var o = new string((s ?? "").Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.'); return o.Length == 0 ? "Other" : o.Length > 60 ? o[..60] : o; }
    /// where a game's recordings go: <folder>\Games\<game>; anything that isn't a game in <folder>\Desktop
    public static string GameDir(JsonObject g) {
        var name = (string)g?["name"] ?? "Desktop"; var root = (string)Cfg["dir"];
        return name == "Desktop" ? Path.Combine(root, "Desktop") : Path.Combine(root, "Games", Safe(name));
    }
    static string OutPath(JsonObject s, string kind) {
        var dir = GameDir(s["game"] as JsonObject);
        Directory.CreateDirectory(dir);
        var p = Path.Combine(dir, $"{DateTime.Now:yyyy-MM-dd HH-mm-ss} {kind}.mp4");
        return p;
    }
    static JsonObject Finish(JsonObject session, string path) {
        session["file"] = path;
        try {
            var pr = Process.Start(new ProcessStartInfo(Game.FfProbe, $"-v error -show_entries format=duration -of csv=p=0 \"{path}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
            var o = pr.StandardOutput.ReadToEnd().Trim(); pr.WaitForExit(15000);
            if (double.TryParse(o, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)) {
                session["duration"] = Math.Round(d, 1);
                if (session["segments"] is JsonArray sg && sg.Count > 0) { session["lastPartDuration"] = Math.Round(d, 1); session["duration"] = Math.Round(d + sg.Sum(x => (double?)x?["duration"] ?? 0), 1); }
            }
        } catch { }
        session["size"] = new FileInfo(path).Length;
        if (DateTime.TryParse((string)session["started"], out var t0) && DateTime.TryParse((string)session["ended"], out var t1)) {
            try { // extras: a failure here must never stop the recording from being saved
            if (PingMeter.For(t0, t1) is JsonObject ping) {
                // spike times as positions in the video (the graph itself stays on the clock, breaks included)
                if (session["breaks"] != null) foreach (var k in (ping["spikes"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()) { var vt = VideoTime(session, t0, t0.AddSeconds((double?)k["t"] ?? 0)); if (vt != null) k["vt"] = vt; else k["inBreak"] = true; }
                session["ping"] = ping;
            }
            // leaving and rejoining servers during the recording (times from Roblox's own log)
            var ev = Roblox.Events(t0, t1);
            if (ev.Count > 0) {
                var gamePlace = (long?)session["game"]?["placeId"];
                session["servers"] = new JsonObject {
                    ["joins"] = ev.Count(e => e.Kind == "join"), ["leaves"] = ev.Count(e => e.Kind == "leave"),
                    ["events"] = new JsonArray(ev.Select(e => {
                        var vt = VideoTime(session, t0, e.At);
                        var j = new JsonObject { ["t"] = vt ?? Math.Max(0, Math.Round((e.At - t0).TotalSeconds)), ["event"] = e.Kind };
                        if (vt == null) j["inBreak"] = true;
                        if (e.Place != null && gamePlace != null && e.Place != gamePlace) { j["otherGame"] = true; j["placeId"] = e.Place; }
                        return (JsonNode)j;
                    }).ToArray()),
                };
            }
            } catch (Exception ex) { Store.Log("recording extras: " + ex.Message); }
        }
        using (var f = File.OpenRead(path)) session["sha256"] = Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
        // username: shown, hashed or left out - as chosen
        var mode = (string)session["usernameMode"] ?? (string)Cfg["usernameMode"];
        var user = (string)session["username"];
        if (mode != "show") session.Remove("username");
        else if (user != null && session["account"] != null) NameAccount((string)session["account"], user, false);
        if (mode != "hash") { session.Remove("usernameSha256"); session.Remove("usernameSalt"); }
        if (session["game"]?["placeId"] is JsonNode pid) session["game"]["placeIdSha256"] = Sha(pid.ToString());
        // a still frame for the list
        try {
            var thumb = Path.ChangeExtension(path, ".jpg");
            var p = Process.Start(new ProcessStartInfo(FfMpeg, $"-hide_banner -loglevel error -y -ss 2 -i \"{path}\" -frames:v 1 -vf scale=480:-2 \"{thumb}\"") { UseShellExecute = false, CreateNoWindow = true });
            p.WaitForExit(15000); if (File.Exists(thumb)) session["thumb"] = thumb;
        } catch { }
        // the plain, shareable info file next to the video (everything here is what you chose to include)
        session["metaSha256"] = Sha(Canon(session));
        WriteInfo(session);
        Sessions.Add(session);
        Event?.Invoke(new JsonObject { ["type"] = "recSaved", ["session"] = session.DeepClone() });
        return session;
    }
    /// metaSha256 covers the recorded facts; title/description/tags can be edited later without breaking it
    static string Canon(JsonObject s) {
        var c = Public(s); foreach (var k in new[] { "metaSha256", "thumb", "file", "title", "description", "tags", "markers", "rock", "account", "filedUnder", "offloaded", "keepLocal", "lastDeleted" }) c.Remove(k);
        if (c["segments"] is JsonArray sg) foreach (var x in sg.OfType<JsonObject>()) { x.Remove("rock"); x.Remove("remote"); x.Remove("file"); x.Remove("deleted"); } // where a part lives can change; its hash can't
        return c.ToJsonString();
    }
    public static string AccountKey(string platform, string who) {
        var c = Cfg; var k = (string)c["accountKey"];
        if (k == null) { k = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)); c["accountKey"] = k; try { Store.SaveSettings(); } catch { } }
        return Convert.ToHexString(HMACSHA256.HashData(Convert.FromHexString(k), Encoding.UTF8.GetBytes(platform.ToLowerInvariant() + "|" + who.Trim().ToLowerInvariant())))[..12].ToLowerInvariant();
    }
    /// a name for an account in your own lists (the username when you chose to show it, or one you typed)
    public static void NameAccount(string key, string name, bool byUser) {
        if (Cfg["accounts"] is not JsonObject a) { a = new JsonObject(); Cfg["accounts"] = a; }
        if (!byUser && (bool?)a[key]?["custom"] == true) return;
        if (string.IsNullOrWhiteSpace(name)) a.Remove(key); else a[key] = new JsonObject { ["name"] = name.Trim(), ["custom"] = byUser };
        try { Store.SaveSettings(); } catch { }
    }
    public static void GameMeta(string game, string name, string description) {
        if (Cfg["gameMeta"] is not JsonObject a) { a = new JsonObject(); Cfg["gameMeta"] = a; }
        name = name?.Trim(); description = description?.Trim();
        if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(description)) a.Remove(game);
        else a[game] = new JsonObject { ["name"] = string.IsNullOrEmpty(name) ? null : name, ["description"] = string.IsNullOrEmpty(description) ? null : description };
        try { Store.SaveSettings(); } catch { }
    }
    public static string UserHash(string user, string salt) => Sha(salt + ":" + user.Trim().ToLowerInvariant());
    // what goes in the shareable info file: no local paths (they contain the Windows account name), no salt
    static readonly string[] Private = { "usernameSalt", "file", "thumb" };
    /// the info file as it goes out with a share link (same as the one next to the video)
    public static string ShareInfo(JsonObject s) { var pub = Public(s); pub.Remove("account"); pub.Remove("offloaded"); pub.Remove("filedUnder"); pub.Remove("keepLocal"); return pub.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }); }
    public static JsonObject Public(JsonObject s) {
        var c = (JsonObject)s.DeepClone(); foreach (var k in Private) c.Remove(k);
        c["file"] = Path.GetFileName((string)s["file"] ?? ""); if (s["thumb"] != null) c["thumb"] = Path.GetFileName((string)s["thumb"]);
        if (c["game"] is JsonObject g) g.Remove("icon");
        if (c["segments"] is JsonArray sg) foreach (var x in sg.OfType<JsonObject>()) if ((string)x["file"] is string sf) x["file"] = Path.GetFileName(sf);
        return c;
    }
    public static void WriteInfo(JsonObject s) { var f = (string)s["file"]; var pub = Public(s); pub.Remove("account"); /* the file may be shared: don't link videos of one account */ if (File.Exists(f ?? "") || File.Exists(Path.ChangeExtension(f ?? "x", ".bedrock.json"))) File.WriteAllText(Path.ChangeExtension(f, ".bedrock.json"), pub.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true })); }
    public static string Sha(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
}

/// sessions list, sealed in the vault
public static class Sessions {
    static readonly string P = Path.Combine(Store.Dir, "sessions.bin");
    static List<JsonObject> list;
    static List<JsonObject> L => list ??= (Vault.ReadJson(P, "sessions") as JsonArray)?.OfType<JsonObject>().Select(x => (JsonObject)x.DeepClone()).ToList() ?? new();
    public static JsonArray All() { lock (P) return new JsonArray(L.Where(Present).Select(s => (JsonNode)s.DeepClone()).ToArray()); }
    /// anything of it left: the last part here or in a cloud, or any earlier part
    static bool Present(JsonObject s) =>
        ((bool?)s["lastDeleted"] != true && (s["offloaded"] != null || File.Exists((string)s["file"] ?? "")))
        || (s["segments"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Any(x => (bool?)x["deleted"] != true && (x["rock"] != null || File.Exists((string)x["file"] ?? "")));
    /// delete one part of a long recording; n = its number, 0 = the last part. Returns the id of its encrypted
    /// cloud copy (if it was there) so that goes too. Deleting the only part left deletes the recording.
    public static (string rock, bool all) DeletePart(string id, int n) {
        lock (P) {
            var s = L.FirstOrDefault(x => (string)x["id"] == id) ?? throw new BedrockError("Recording not found.");
            var segs = s["segments"] as JsonArray ?? throw new BedrockError("This recording is one part - delete the recording instead.");
            string rock = null;
            if (n == 0) {
                rock = (string)s["offloaded"]?["rock"];
                var f = (string)s["file"]; if (f != null && File.Exists(f)) File.Delete(f);
                s["lastDeleted"] = true; s.Remove("offloaded");
            } else {
                var seg = segs.OfType<JsonObject>().FirstOrDefault(x => (int?)x["n"] == n) ?? throw new BedrockError("That part isn't there.");
                var f = (string)seg["file"];
                if (f != null && Recorder.Sending(f)) throw new BedrockError("That part is being sent to the cloud right now - try again in a minute.");
                rock = (string)seg["rock"];
                if (f != null && File.Exists(f)) File.Delete(f);
                seg["deleted"] = true; seg.Remove("rock"); seg.Remove("remote"); seg.Remove("file");
            }
            if (!Present(s)) {
                foreach (var f in new[] { (string)s["thumb"], Path.ChangeExtension((string)s["file"] ?? "x", ".bedrock.json") }) try { if (f != null && File.Exists(f)) File.Delete(f); } catch { }
                L.Remove(s); Save(); return (rock, true);
            }
            Save(); Recorder.WriteInfo(s);
            return (rock, false);
        }
    }
    /// the video moved to a cloud (or came back): the list keeps it either way
    public static void SetOffloaded(string id, JsonObject off) {
        lock (P) { var s = L.FirstOrDefault(x => (string)x["id"] == id); if (s == null) return; if (off == null) s.Remove("offloaded"); else s["offloaded"] = off; Save(); }
    }
    static readonly List<JsonObject> pending = new(); // recorded while Bedrock was locked
    public static void Add(JsonObject s) { lock (P) { if (!Vault.Unlocked) { pending.Add((JsonObject)s.DeepClone()); return; } L.Insert(0, (JsonObject)s.DeepClone()); Save(); } }
    public static void Flush() { lock (P) { if (pending.Count == 0 || !Vault.Unlocked) return; foreach (var s in pending) L.Insert(0, s); pending.Clear(); Save(); } }
    public static void Update(string id, JsonObject fields) {
        lock (P) {
            var s = L.FirstOrDefault(x => (string)x["id"] == id) ?? throw new BedrockError("Session not found.");
            foreach (var (k, v) in fields) if (k is "title" or "description" or "tags" or "markers" or "rock" or "keepLocal") s[k] = v?.DeepClone();
            Save();
            Recorder.WriteInfo(s);
        }
    }
    public static void Delete(string id, bool files) {
        lock (P) {
            var s = L.FirstOrDefault(x => (string)x["id"] == id); if (s == null) return;
            if (files) foreach (var f in new[] { (string)s["file"], (string)s["thumb"], Path.ChangeExtension((string)s["file"] ?? "x", ".bedrock.json") }.Concat((s["segments"] as JsonArray ?? new JsonArray()).Select(x => (string)x?["file"]))) try { if (f != null && File.Exists(f)) File.Delete(f); } catch { }
            // the game's folder goes too once nothing is left in it
            if (files) try { var d = Path.GetDirectoryName((string)s["file"]); if (d != null && Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch { }
            L.Remove(s); Save();
        }
    }
    public static void Unload() { list = null; }
    /// a part of a long recording reached the cloud after the recording was saved
    public static void PartMoved(string id, int n, string rock, string remote) {
        lock (P) {
            var s = L.FirstOrDefault(x => (string)x["id"] == id); var seg = (s?["segments"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(x => (int?)x["n"] == n);
            if (seg == null) return;
            seg["rock"] = rock; seg["remote"] = remote; seg.Remove("file"); Save(); Recorder.WriteInfo(s);
        }
    }
    /// parts that should be in a cloud but are still here (the upload failed, or Bedrock closed first)
    public static List<(string id, int n, string file)> PartsHere() {
        lock (P) return L.SelectMany(s => (s["segments"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .Where(x => x["rock"] == null && File.Exists((string)x["file"] ?? ""))
            .Select(x => ((string)s["id"], (int)x["n"], (string)x["file"]))).ToList();
    }
    public static JsonObject Get(string id) { lock (P) return (JsonObject)L.FirstOrDefault(x => (string)x["id"] == id)?.DeepClone(); }

    /// file a recording under another game (drag it onto that game). The recorded game - part of its proof -
    /// stays as it was; this only changes where it's listed and which folder the files are in.
    public static JsonObject FileUnder(string id, JsonObject game) {
        lock (P) {
            var s = L.FirstOrDefault(x => (string)x["id"] == id) ?? throw new BedrockError("Session not found.");
            var rec = s["game"] as JsonObject;
            bool same = game == null || ((string)game["name"] == (string)rec?["name"] && game["placeId"]?.ToString() == rec?["placeId"]?.ToString());
            if (same) s.Remove("filedUnder");
            else {
                var g = new JsonObject(); foreach (var k in new[] { "platform", "name", "placeId", "universeId", "icon", "iconUrl" }) if (game[k] != null) g[k] = game[k].DeepClone();
                s["filedUnder"] = g;
            }
            MoveFiles(s, Recorder.GameDir((s["filedUnder"] ?? s["game"]) as JsonObject));
            Save(); Recorder.WriteInfo(s);
            return (JsonObject)s.DeepClone();
        }
    }
    static void MoveFiles(JsonObject s, string dir) {
        var f = (string)s["file"]; if (f == null || !File.Exists(f)) return;
        var old = Path.GetDirectoryName(f);
        if (string.Equals(old, dir, StringComparison.OrdinalIgnoreCase)) return;
        Directory.CreateDirectory(dir);
        var nf = Path.Combine(dir, Path.GetFileName(f));
        for (int i = 2; File.Exists(nf); i++) nf = Path.Combine(dir, Path.GetFileNameWithoutExtension(f) + $" ({i}).mp4");
        File.Move(f, nf); s["file"] = nf;
        var info = Path.ChangeExtension(f, ".bedrock.json"); if (File.Exists(info)) try { File.Move(info, Path.ChangeExtension(nf, ".bedrock.json"), true); } catch { }
        var th = (string)s["thumb"]; if (th != null && File.Exists(th)) try { var nt = Path.ChangeExtension(nf, ".jpg"); File.Move(th, nt, true); s["thumb"] = nt; } catch { }
        try { if (!Directory.EnumerateFileSystemEntries(old).Any()) Directory.Delete(old); } catch { }
    }
    /// once: recordings saved before the Games folder existed move into <folder>\Games\<game> (or Desktop)
    public static int Tidy() {
        int n = 0;
        lock (P) {
            foreach (var s in L) {
                try {
                    var want = Recorder.GameDir((s["filedUnder"] ?? s["game"]) as JsonObject);
                    var f = (string)s["file"];
                    if (f != null && File.Exists(f) && !string.Equals(Path.GetDirectoryName(f), want, StringComparison.OrdinalIgnoreCase)) { MoveFiles(s, want); n++; }
                } catch (Exception e) { Store.Log("tidy: " + e.Message); }
            }
            if (n > 0) Save();
        }
        return n;
    }
    static void Save() => Vault.WriteJson(P, new JsonArray(L.Select(x => (JsonNode)x.DeepClone()).ToArray()), "sessions");
}

/// Windows audio -> FFmpeg pipe, with silence filled in (loopback delivers nothing while nothing plays,
/// which would otherwise make the audio drift)
sealed class AudioPump : IDisposable {
    public string PipePath, Fmt; public int Rate, Channels;
    NamedPipeServerStream pipe; IWaveIn cap; readonly ConcurrentQueue<byte[]> q = new();
    Thread writer; volatile bool done; int bytesPerFrame;

    public static AudioPump Start(bool loopback) {
        try {
            var a = new AudioPump();
            if (loopback) a.cap = new WasapiLoopbackCapture();
            else {
                var en = new MMDeviceEnumerator();
                if (!en.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Communications)) return null;
                a.cap = new WasapiCapture(en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications));
            }
            var wf = a.cap.WaveFormat;
            // shared-mode WASAPI is almost always 32-bit float; 16/24-bit integer devices work too
            a.Fmt = wf.BitsPerSample switch { 32 => wf.Encoding == WaveFormatEncoding.Pcm ? "s32le" : "f32le", 24 => "s24le", 16 => "s16le", _ => null };
            if (a.Fmt == null) { a.cap.Dispose(); return null; }
            a.Rate = wf.SampleRate; a.Channels = wf.Channels; a.bytesPerFrame = wf.BlockAlign;
            a.PipePath = @"\\.\pipe\bedrock-audio-" + Guid.NewGuid().ToString("n")[..10];
            a.pipe = new NamedPipeServerStream(a.PipePath[9..], PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 1 << 20);
            a.cap.DataAvailable += (_, e) => { if (e.BytesRecorded > 0) a.q.Enqueue(e.Buffer.AsSpan(0, e.BytesRecorded).ToArray()); };
            return a;
        } catch (Exception e) { Store.Log("audio: " + e.Message); return null; }
    }
    public void Go() {
        writer = new Thread(() => {
            try {
                pipe.WaitForConnection();
                cap.StartRecording();
                var sw = Stopwatch.StartNew(); long frames = 0; var zero = new byte[bytesPerFrame * 960];
                while (!done) {
                    while (q.TryDequeue(out var b)) { pipe.Write(b); frames += b.Length / bytesPerFrame; }
                    long expected = (long)(sw.Elapsed.TotalSeconds * Rate);
                    if (expected - frames > Rate / 20) { // more than 50 ms behind and nothing to send: silence
                        long n = Math.Min(expected - frames - Rate / 100, zero.Length / bytesPerFrame);
                        if (n > 0) { pipe.Write(zero, 0, (int)n * bytesPerFrame); frames += n; }
                    }
                    Thread.Sleep(5);
                }
            } catch (IOException) { } catch (Exception e) { Store.Log("audio pump: " + e.Message); }
        }) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
        writer.Start();
    }
    public void Dispose() { done = true; try { cap?.StopRecording(); } catch { } try { cap?.Dispose(); } catch { } try { pipe?.Dispose(); } catch { } }
}
