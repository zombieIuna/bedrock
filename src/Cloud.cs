// Clouds through rclone (one engine, 70+ providers). Bedrock keeps its own rclone.conf in %LOCALAPPDATA%\Bedrock,
// and everything lands under "Bedrock/" on each remote. Uploads are streamed (rclone rcat), so an encryption
// pass can feed several clouds at once without a local copy.
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Bedrock;

public static class Cloud {
    public const string Root = "Bedrock";
    static string exe;

    public static string Exe {
        get {
            if (exe != null && File.Exists(exe)) return exe;
            foreach (var p in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                try { var f = Path.Combine(p.Trim(), "rclone.exe"); if (File.Exists(f)) return exe = f; } catch { }
            var wg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(wg))
                foreach (var d in Directory.EnumerateDirectories(wg, "Rclone.Rclone*"))
                    foreach (var f in Directory.EnumerateFiles(d, "rclone.exe", SearchOption.AllDirectories)) return exe = f;
            return null;
        }
    }

    // What Bedrock knows how to set up from its own UI. Anything else: "rclone config" in a terminal, same conf file.
    public static readonly JsonArray Kinds = new() {
        K("drive", "Google Drive", "oauth", "Signs in through your browser (Google's own page). Bedrock only asks for access to files it creates.", "unsafe", F("client_id", "Your own Google client ID (optional)", false, true), F("client_secret", "Client secret (optional)", true, true)),
        K("mega", "MEGA", "fields", "Email + password. MEGA is end-to-end encrypted on top of Bedrock's encryption.", "safe", F("user", "Email"), F("pass", "Password", true), F("2fa", "2FA code (if on)")),
        K("onedrive", "OneDrive", "oauth", "Signs in through your browser.", "caution"),
        K("dropbox", "Dropbox", "oauth", "Signs in through your browser.", "caution"),
        K("pcloud", "pCloud", "oauth", "Signs in through your browser.", "caution"),
        K("box", "Box", "oauth", "Signs in through your browser.", "caution"),
        K("protondrive", "Proton Drive", "fields", "Proton account. End-to-end encrypted.", "na", F("username", "Email/username"), F("password", "Password", true), F("2fa", "2FA code (if on)")),
        K("b2", "Backblaze B2", "fields", "Application key from your B2 account.", "caution", F("account", "Key ID"), F("key", "Application key", true)),
        K("s3", "S3 / Cloudflare R2 / Wasabi", "fields", "Any S3-compatible bucket.", "caution", F("provider", "Provider (AWS, Cloudflare, Wasabi, Other)"), F("access_key_id", "Access key ID"), F("secret_access_key", "Secret key", true), F("endpoint", "Endpoint (blank for AWS)"), F("region", "Region")),
        K("webdav", "WebDAV / Nextcloud", "fields", "Your own server or Nextcloud.", "caution", F("url", "URL"), F("vendor", "Vendor (nextcloud, owncloud, other)"), F("user", "User"), F("pass", "Password", true)),
        K("sftp", "SFTP / your own server", "fields", "Any machine you can SSH into.", "na", F("host", "Host"), F("user", "User"), F("pass", "Password (or blank + key file)", true), F("key_file", "Private key file")),
        K("alias", "Disk / USB / other drive", "fields", "A folder on another drive (USB stick, second disk, NAS share). Counts as a destination like a cloud.", "na", F("remote", "Folder path, e.g. E:\\Vault")),
    };
    static JsonObject K(string type, string name, string auth, string note, string share, params JsonObject[] fields) =>
        new() { ["type"] = type, ["name"] = name, ["auth"] = auth, ["note"] = note, ["share"] = share, ["fields"] = new JsonArray(fields) };
    static JsonObject F(string key, string label, bool secret = false, bool optional = false) => new() { ["key"] = key, ["label"] = label, ["secret"] = secret, ["optional"] = optional };

    public sealed record Result(int Code, string Out, string Err);

    static ProcessStartInfo Psi(IEnumerable<string> args) {
        var x = Exe ?? throw new BedrockError("rclone isn't installed. Settings > Clouds has an Install button (winget Rclone.Rclone).");
        var p = new ProcessStartInfo(x) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        p.ArgumentList.Add("--config"); p.ArgumentList.Add(Store.RcloneConf);
        p.ArgumentList.Add("--ask-password=false");
        p.Environment["RCLONE_CONFIG_PASS"] = Vault.RclonePass; // rclone decrypts its config in memory only
        foreach (var a in args) p.ArgumentList.Add(a);
        return p;
    }

    public static Result Run(params string[] args) => Run(args, null, TimeSpan.FromMinutes(10));
    public static Result Run(string[] args, string stdin, TimeSpan timeout, CancellationToken ct = default) {
        var psi = Psi(args); psi.RedirectStandardInput = stdin != null;
        using var p = Process.Start(psi);
        Recorder.Contain(p); // ends with Bedrock, never left running in the background
        if (stdin != null) { p.StandardInput.Write(stdin); p.StandardInput.Close(); }
        var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
        // Cancel ends rclone right away (with a browser sign-in waiting, it would otherwise sit there for minutes)
        using (ct.Register(() => { try { p.Kill(true); } catch { } })) {
            if (!p.WaitForExit((int)timeout.TotalMilliseconds)) { try { p.Kill(true); } catch { } throw new BedrockError("rclone timed out: " + string.Join(' ', args.Take(2))); }
        }
        ct.ThrowIfCancellationRequested();
        return new Result(p.ExitCode, o.Result, e.Result);
    }
    static string Ok(Result r, string what) {
        if (r.Code != 0) throw new BedrockError(what + " failed: " + Last(r.Err));
        return r.Out;
    }
    static string Last(string err) {
        var lines = err.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var l = lines.LastOrDefault(x => x.Contains("ERROR") || x.Contains("Failed")) ?? lines.LastOrDefault() ?? "unknown error";
        return Regex.Replace(l, @"^\d{4}/\d\d/\d\d \d\d:\d\d:\d\d\s+", "");
    }

    /// rclone writes a plain config when it creates one; seal it with rclone's own config encryption
    public static void EnsureEncrypted() {
        if (Exe == null || !File.Exists(Store.RcloneConf)) return;
        var first = File.ReadLines(Store.RcloneConf).FirstOrDefault() ?? "";
        if (first.StartsWith("# Encrypted rclone")) return;
        if (new FileInfo(Store.RcloneConf).Length == 0) return;
        var psi = new ProcessStartInfo(Exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var x in new[] { "--config", Store.RcloneConf, "config", "encryption", "set", "--password-command", "cmd /c echo %BEDROCK_RCPASS%" }) psi.ArgumentList.Add(x);
        psi.Environment["BEDROCK_RCPASS"] = Vault.RclonePass;
        psi.Environment.Remove("RCLONE_CONFIG_PASS");
        using var p = Process.Start(psi); p.StandardOutput.ReadToEnd(); var err = p.StandardError.ReadToEnd(); p.WaitForExit();
        if (p.ExitCode != 0) Store.Log("rclone config encryption failed: " + err);
    }

    /// name + type only; tokens never leave this process
    public static JsonArray Remotes() {
        var a = new JsonArray();
        if (Exe == null || !File.Exists(Store.RcloneConf)) return a;
        var r = Run("config", "dump");
        if (r.Code != 0) return a;
        if (JsonNode.Parse(r.Out) is JsonObject o)
            foreach (var (name, v) in o) {
                var type = (string)v?["type"] ?? "?";
                var kind = Kinds.FirstOrDefault(k => (string)k["type"] == type);
                a.Add(new JsonObject { ["name"] = name, ["type"] = type, ["label"] = (string)kind?["name"] ?? type, ["share"] = (string)kind?["share"] ?? "caution", ["path"] = type == "alias" ? (string)v["remote"] : null });
            }
        return a;
    }
    public static string TypeOf(string remote) => (string)Remotes().FirstOrDefault(x => (string)x["name"] == remote)?["type"] ?? "?";

    public static void Add(string type, string name, JsonObject fields, Action<string> status, CancellationToken ct = default) {
        if (!Regex.IsMatch(name ?? "", @"^[A-Za-z0-9_\-]{1,32}$")) throw new BedrockError("Name it with letters, numbers, - or _ only.");
        if (Remotes().Any(r => (string)r["name"] == name)) throw new BedrockError("There's already a cloud called " + name + ".");
        var args = new List<string> { "config", "create", name, type };
        if (type == "drive") args.Add("scope=drive.file");
        if (type == "alias") {
            var path = ((string)fields?["remote"] ?? "").Trim();
            if (path.Length == 0) throw new BedrockError("Pick a folder.");
            Directory.CreateDirectory(path);
        }
        if (fields != null)
            foreach (var (k, v) in fields) {
                var s = ((string)v ?? "").Trim();
                if (s.Length > 0) args.Add($"{k}={s}");
            }
        args.Add("--obscure");
        if (type is "drive" or "onedrive" or "dropbox" or "pcloud" or "box") status?.Invoke("Finish signing in in your browser...");
        Result r;
        try { r = Run(args.ToArray(), null, TimeSpan.FromMinutes(6), ct); }
        catch { try { Run("config", "delete", name); } catch { } throw; } // cancelled or timed out: no half-added cloud left behind
        if (r.Code != 0) { try { Run("config", "delete", name); } catch { } throw new BedrockError(Friendly(type, Last(r.Err))); }
        // onedrive needs a drive picked; rclone's defaults pick the personal drive. Check it actually works:
        status?.Invoke("Checking the connection...");
        EnsureEncrypted();
        Result t;
        try { t = Run(new[] { "mkdir", $"{name}:{Root}" }, null, TimeSpan.FromMinutes(2), ct); }
        catch (OperationCanceledException) { try { Run("config", "delete", name); } catch { } throw; }
        if (t.Code != 0) throw new BedrockError("Added, but the test failed: " + Last(t.Err) + " (fix it with rclone config in a terminal, or remove and add again)");
    }

    /// rclone's errors for the usual sign-in problems, in plain words
    static string Friendly(string type, string err) {
        if (err.Contains("rate_limit_exceeded") || err.Contains("rateLimitExceeded"))
            return "Google is limiting sign-ins for rclone's shared app right now (not your VPN). Try later, or use your own Google client ID (the optional fields).";
        if (err.Contains("access_denied")) return "Sign-in was cancelled or denied in the browser.";
        if (err.Contains("address already in use") || err.Contains("53682")) return "Another sign-in is still waiting in the background. Wait a moment and try again.";
        return "Couldn't add it: " + err;
    }

    public static void Remove(string name) { Ok(Run("config", "delete", name), "Removing"); CloudKeys.Forget(name); }

    public static JsonObject About(string name) {
        var r = Run(new[] { "about", name + ":", "--json" }, null, TimeSpan.FromSeconds(40));
        if (r.Code != 0) return new JsonObject { ["error"] = Last(r.Err) };
        return JsonNode.Parse(r.Out) as JsonObject;
    }

    /// every .rock under Bedrock/ on a remote
    /// size of one file in a cloud (null if it isn't there)
    public static long? SizeOf(string name, string path) {
        var r = Run(new[] { "lsjson", "--stat", $"{name}:{path}" }, null, TimeSpan.FromMinutes(2));
        if (r.Code != 0) return null;
        try { return (long?)JsonNode.Parse(r.Out)?["Size"]; } catch { return null; }
    }
    public static JsonArray List(string name) {
        var r = Run(new[] { "lsjson", "-R", "--files-only", $"{name}:{Root}" }, null, TimeSpan.FromMinutes(3));
        if (r.Code != 0) { if (r.Err.Contains("directory not found")) return new JsonArray(); throw new BedrockError(name + ": " + Last(r.Err)); }
        var a = new JsonArray();
        foreach (var n in (JsonArray)JsonNode.Parse(r.Out))
            if (((string)n["Path"]).EndsWith(".rock")) a.Add(new JsonObject { ["remote"] = name, ["path"] = Root + "/" + (string)n["Path"], ["size"] = (long)n["Size"], ["time"] = (string)n["ModTime"] });
        return a;
    }

    /// starts `rclone rcat` and hands back its stdin; Finish() waits for the upload to complete
    public sealed class Upload {
        public Process P; public Stream In; public string Remote, Path; readonly Task<string> err;
        public Upload(string remote, string path) {
            Remote = remote; Path = path;
            var psi = Psi(new[] { "rcat", $"{remote}:{path}", "--retries", "3", "--low-level-retries", "10" });
            psi.RedirectStandardInput = true;
            var tmp = (string)Store.Settings["tempDir"];
            if (!string.IsNullOrEmpty(tmp)) { Directory.CreateDirectory(tmp); psi.ArgumentList.Add("--temp-dir"); psi.ArgumentList.Add(tmp); }
            P = Process.Start(psi);
            In = P.StandardInput.BaseStream;
            err = P.StandardError.ReadToEndAsync();
            P.StandardOutput.ReadToEndAsync();
        }
        public void Finish() {
            try { In.Flush(); In.Close(); } catch { }
            P.WaitForExit();
            if (P.ExitCode != 0) throw new BedrockError($"{Remote}: upload failed - {Last(err.Result)}");
        }
        public void Abort() { try { In.Close(); } catch { } try { P.Kill(true); } catch { } }
    }

    public static void Move(string remote, string from, string to) => Ok(Run(new[] { "moveto", $"{remote}:{from}", $"{remote}:{to}" }, null, TimeSpan.FromMinutes(5)), "Renaming on " + remote);
    public static void Delete(string remote, string path) => Ok(Run(new[] { "deletefile", $"{remote}:{path}" }, null, TimeSpan.FromMinutes(2)), "Deleting on " + remote);

    /// a byte range of a remote file (rclone cat --offset/--count: the cloud sends only those bytes)
    public static byte[] Range(string remote, string path, long offset, long count, CancellationToken ct = default) {
        var psi = Psi(new[] { "cat", "--offset", offset.ToString(), "--count", count.ToString(), $"{remote}:{path}" });
        using var p = Process.Start(psi);
        Recorder.Contain(p);
        var err = p.StandardError.ReadToEndAsync();
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
        var ms = new MemoryStream((int)Math.Min(count, 64L << 20));
        p.StandardOutput.BaseStream.CopyTo(ms);
        p.WaitForExit();
        ct.ThrowIfCancellationRequested();
        if (p.ExitCode != 0) throw new BedrockError(remote + ": " + Last(err.Result));
        return ms.ToArray();
    }
    /// a public link to a file or folder; expire like "7d" where the cloud supports it (falls back to no expiry,
    /// Bedrock then deletes the shared copy itself when the time is up)
    public static (string url, bool expires) Link(string remote, string path, string expire) {
        if (expire != null) {
            var r = Run(new[] { "link", "--expire", expire, $"{remote}:{path}" }, null, TimeSpan.FromMinutes(2));
            if (r.Code == 0 && r.Out.Trim().StartsWith("http")) return (r.Out.Trim(), true);
        }
        var r2 = Run(new[] { "link", $"{remote}:{path}" }, null, TimeSpan.FromMinutes(2));
        if (r2.Code != 0 || !r2.Out.Trim().StartsWith("http")) throw new BedrockError($"{remote} couldn't make a link: " + Last(r2.Err));
        return (r2.Out.Trim(), false);
    }
    public static void Purge(string remote, string path) => Ok(Run(new[] { "purge", $"{remote}:{path}" }, null, TimeSpan.FromMinutes(5)), "Removing from " + remote);

    /// streams a remote file (rclone cat) - no local copy
    public static (Process p, Stream s) Cat(string remote, string path) {
        var psi = Psi(new[] { "cat", $"{remote}:{path}" });
        var p = Process.Start(psi);
        p.StandardError.ReadToEndAsync();
        return (p, p.StandardOutput.BaseStream);
    }

    public static void Download(string remote, string path, string localFile) =>
        Ok(Run(new[] { "copyto", $"{remote}:{path}", localFile }, null, TimeSpan.FromHours(6)), "Downloading from " + remote);

    public static void Put(string localFile, string remote, string path) =>
        Ok(Run(new[] { "copyto", localFile, $"{remote}:{path}" }, null, TimeSpan.FromHours(6)), "Uploading to " + remote);

    // ---------- share links + what they give away ----------
    public static JsonObject Link(string remote, string path) {
        var type = TypeOf(remote);
        if (type == "alias") throw new BedrockError("A disk/USB destination has no share links.");
        var r = Run(new[] { "link", $"{remote}:{path}" }, null, TimeSpan.FromMinutes(2));
        var url = Ok(r, "Making a link on " + remote).Trim();
        return new JsonObject { ["url"] = url, ["safety"] = LinkSafety(type, url) };
    }

    public static JsonObject LinkSafety(string type, string url) {
        var why = new JsonArray(); string level;
        switch (type) {
            case "drive": level = "unsafe"; why.Add("Google Drive shows the owner's name, profile picture and Gmail address to anyone who opens the link."); break;
            case "mega": level = "safe"; why.Add("MEGA links show no name or email. The link carries MEGA's own key for the file - fine, the .rock inside is still locked by your chain."); break;
            case "onedrive": level = "caution"; why.Add("OneDrive's share page can show the owner's display name."); break;
            case "dropbox": level = "caution"; why.Add("Dropbox's preview page can show the account name."); break;
            case "pcloud": level = "caution"; why.Add("pCloud's public page can show the owner's name."); break;
            case "box": level = "caution"; why.Add("Box shared pages can show the owner's name."); break;
            case "b2": case "s3": level = "caution"; why.Add("The link contains your bucket name/endpoint; signed links expire."); break;
            default: level = "caution"; why.Add("Unknown provider - check what its share page shows before posting the link."); break;
        }
        var user = Environment.UserName; var host = Environment.MachineName;
        if (Regex.IsMatch(url, @"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")) { level = "unsafe"; why.Add("The link itself contains an email address."); }
        if (user.Length > 2 && Regex.IsMatch(url, $@"(?i)[/=_\-.]{Regex.Escape(user)}([/._\-?&]|$)")) { level = "unsafe"; why.Add($"The link contains your Windows user name ({user})."); }
        if (host.Length > 2 && url.Contains(host, StringComparison.OrdinalIgnoreCase)) { level = "unsafe"; why.Add("The link contains this computer's name."); }
        why.Add("Bedrock names cloud files by timestamp + hash only, so the file name leaks nothing.");
        return new JsonObject { ["level"] = level, ["why"] = why };
    }
}
