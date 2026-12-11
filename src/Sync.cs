// Phone link: HTTPS with Bedrock's own certificate. The QR code carries the certificate's SHA-256 fingerprint,
// so the phone pins it - no certificate authority, and nobody in between (Wi-Fi, your router, the internet when
// you use your own domain/port) can pretend to be your PC. Pairing uses a one-time code from the QR; each phone
// then gets its own random token (only its hash is stored, in the vault). Notes sync both ways (newest wins).
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;

namespace Bedrock;

public static class Sync {
    static TcpListener listener; static CancellationTokenSource cts;
    static X509Certificate2 cert;
    static string pairCode; static DateTime pairUntil; static int pairFails;
    static readonly string TlsPath = Path.Combine(Store.Dir, "tls.bin");
    public static Action<JsonObject> Event;
    public static bool Running => listener != null;
    public static int Port { get; private set; }

    // Windows' TLS engine needs a persisted key, so the private key is a non-exportable CNG key owned by your
    // account ("Bedrock.PhoneLink"); the certificate itself lives in the vault.
    static readonly string KeyName = "Bedrock.PhoneLink" + Store.Profile;
    static X509Certificate2 Cert() {
        if (cert != null) return cert;
        bool fresh = !CngKey.Exists(KeyName);
        var key = fresh ? CngKey.Create(CngAlgorithm.ECDsaP256, KeyName, new CngKeyCreationParameters { ExportPolicy = CngExportPolicies.None, KeyUsage = CngKeyUsages.Signing }) : CngKey.Open(KeyName);
        var ec = new ECDsaCng(key);
        var raw = fresh ? null : Vault.ReadJson(TlsPath, "tls") as JsonObject;
        if (raw?["der"] != null) {
            var pub = X509CertificateLoader.LoadCertificate(Convert.FromBase64String((string)raw["der"]));
            try { cert = pub.CopyWithPrivateKey(ec); return cert; } catch { } // key changed: make a new certificate
        }
        var req = new CertificateRequest("CN=Bedrock", ec, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        Vault.WriteJson(TlsPath, new JsonObject { ["der"] = Convert.ToBase64String(cert.RawData) }, "tls");
        return cert;
    }
    public static string Fingerprint => Convert.ToHexString(Cert().GetCertHash(HashAlgorithmName.SHA256)).ToLowerInvariant();

    static readonly List<TcpListener> listeners = new();
    static int active;
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (int n, DateTime since)> fails = new();

    static JsonObject Cfg => (JsonObject)Store.Settings["sync"];
    static int LocalRoutePort => (int?)Cfg["localPort"] is int lp && lp > 0 ? lp : Port;

    public static void Start() {
        Stop();
        Port = (int?)Cfg["port"] ?? 47615;
        Cert();
        cts = new CancellationTokenSource(); var ct = cts.Token;
        // one listener for home/mesh networks, and one more if an internet route (tunnel / forwarded port) lands on another port
        foreach (var port in new[] { Port, LocalRoutePort }.Distinct()) {
            var l = new TcpListener(IPAddress.Any, port);
            try { l.Start(); } catch (SocketException e) { Stop(); throw new BedrockError($"Port {port} is busy ({e.SocketErrorCode}). Pick another port."); }
            listeners.Add(l);
            _ = Task.Run(async () => {
                while (!ct.IsCancellationRequested) {
                    TcpClient c;
                    try { c = await l.AcceptTcpClientAsync(ct); } catch { break; }
                    if (Interlocked.Increment(ref active) > 48 || Banned(c)) { Interlocked.Decrement(ref active); c.Dispose(); continue; }
                    _ = Task.Run(async () => { try { await Serve(c); } finally { Interlocked.Decrement(ref active); } });
                }
            });
        }
        listener = listeners[0];
    }
    public static void Stop() { try { cts?.Cancel(); foreach (var l in listeners) l.Stop(); } catch { } listeners.Clear(); listener = null; cert = null; }

    static string Ip(TcpClient c) { try { return ((IPEndPoint)c.Client.RemoteEndPoint).Address.ToString(); } catch { return "?"; } }
    // an internet-facing port sees scanners: failed requests are slowed down, and an address with many failures is
    // shut out for 15 minutes (not loopback: a tunnel like playit delivers every visitor from 127.0.0.1)
    static bool Banned(TcpClient c) {
        var ip = Ip(c);
        if (ip is "127.0.0.1" or "::1") return false;
        return fails.TryGetValue(ip, out var f) && f.n >= 30 && DateTime.UtcNow - f.since < TimeSpan.FromMinutes(15);
    }
    static void Fail(string ip) {
        fails.AddOrUpdate(ip, _ => (1, DateTime.UtcNow), (_, f) => DateTime.UtcNow - f.since > TimeSpan.FromMinutes(15) ? (1, DateTime.UtcNow) : (f.n + 1, f.since));
    }

    static bool Private(byte[] b) => b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] < 32) || (b[0] == 192 && b[1] == 168);
    static bool Mesh(byte[] b) => b[0] == 100 && b[1] >= 64 && b[1] < 128; // Tailscale / CGNAT range used by mesh VPNs
    static readonly string[] VpnWords = { "vpn", "wireguard", "wintun", "tap-windows", "openvpn", "pia ", "private internet", "nordlynx", "mullvad", "proton", "expressvpn", "surfshark", "windscribe", "warp", "anyconnect", "globalprotect", "fortinet", "hotspot shield", "ipvanish", "cyberghost" };
    static readonly string[] MeshWords = { "tailscale", "zerotier", "netbird", "hamachi", "nebula" };

    public static List<string> LanIps() {
        var o = new List<string>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces()) {
            if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var d = (ni.Name + " " + ni.Description).ToLowerInvariant();
            if (VpnWords.Any(d.Contains) || MeshWords.Any(d.Contains) || d.Contains("hyper-v") || d.Contains("virtualbox") || d.Contains("vmware")) continue;
            var ip = ni.GetIPProperties();
            if (!ip.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork)) continue;
            foreach (var u in ip.UnicastAddresses)
                if (u.Address.AddressFamily == AddressFamily.InterNetwork && Private(u.Address.GetAddressBytes())) o.Add(u.Address.ToString());
        }
        return o.Distinct().ToList();
    }

    /// what's in the way: VPNs on this PC, mesh networks, and whether PIA still lets the home network in
    public static JsonObject NetState() {
        var vpns = new JsonArray(); var mesh = new JsonArray();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces()) {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            var d = (ni.Name + " " + ni.Description).ToLowerInvariant();
            var v4 = ni.GetIPProperties().UnicastAddresses.Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork).Select(u => u.Address).ToList();
            if (MeshWords.Any(d.Contains) || v4.Any(a => Mesh(a.GetAddressBytes()))) {
                foreach (var a in v4.Where(a => Mesh(a.GetAddressBytes()) || MeshWords.Any(d.Contains))) mesh.Add(new JsonObject { ["name"] = ni.Description, ["ip"] = a.ToString() });
            } else if (VpnWords.Any(d.Contains) || ni.NetworkInterfaceType is NetworkInterfaceType.Ppp) {
                vpns.Add(new JsonObject { ["name"] = d.Contains("pia") || d.Contains("private internet") ? "Private Internet Access" : ni.Description });
            }
        }
        var seen = new HashSet<string>(); var uniq = new JsonArray();
        foreach (var v in vpns) if (seen.Add((string)v["name"])) uniq.Add(v.DeepClone());
        vpns = uniq;
        var o = new JsonObject { ["vpns"] = vpns, ["mesh"] = mesh, ["lan"] = new JsonArray(LanIps().Select(x => (JsonNode)x).ToArray()) };
        var pia = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Private Internet Access", "piactl.exe");
        if (File.Exists(pia)) {
            string Get(string k) { try { var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(pia, "get " + k) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true }); var r = p.StandardOutput.ReadToEnd().Trim(); p.WaitForExit(3000); return r; } catch { return null; } }
            o["pia"] = new JsonObject { ["state"] = Get("connectionstate"), ["allowLan"] = Get("allowlan") == "true", ["portForward"] = Get("portforward") };
        }
        o["playit"] = Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "playit_gg"));
        return o;
    }

    /// every address a phone could use, best first; sent in the QR and refreshed on every sync
    public static JsonArray Routes() {
        var r = new JsonArray();
        foreach (var ip in LanIps()) r.Add(new JsonObject { ["a"] = ip, ["p"] = Port, ["k"] = "home" });
        foreach (var m in (JsonArray)NetState()["mesh"]) r.Add(new JsonObject { ["a"] = (string)m["ip"], ["p"] = Port, ["k"] = "mesh" });
        var ext = ((string)Cfg["host"] ?? "").Trim();
        if (ext.Length > 0) r.Add(new JsonObject { ["a"] = ext, ["p"] = (int?)Cfg["extPort"] is int ep && ep > 0 ? ep : Port, ["k"] = "internet" });
        return r;
    }

    /// checks from this PC that the internet route really lands on Bedrock (TLS + the pinned certificate)
    public static async Task<JsonObject> TestRoute() {
        var ext = ((string)Cfg["host"] ?? "").Trim();
        if (ext.Length == 0) return new JsonObject { ["ok"] = false, ["why"] = "No internet route set." };
        int port = (int?)Cfg["extPort"] is int ep && ep > 0 ? ep : Port;
        try {
            using var tcp = new TcpClient();
            using var cto = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await tcp.ConnectAsync(ext, port, cto.Token);
            using var ssl = new SslStream(tcp.GetStream(), false, (_, c, _, _) => c != null && Convert.ToHexString(SHA256.HashData(c.GetRawCertData())).ToLowerInvariant() == Fingerprint);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "bedrock" }, cto.Token);
            return new JsonObject { ["ok"] = true, ["why"] = $"{ext}:{port} reaches this Bedrock (certificate matches)." };
        } catch (AuthenticationException) {
            return new JsonObject { ["ok"] = false, ["why"] = $"{ext}:{port} answers, but it isn't this Bedrock (wrong certificate). Check where the tunnel/forward points." };
        } catch (Exception e) {
            return new JsonObject { ["ok"] = false, ["why"] = $"Couldn't reach {ext}:{port} from this PC ({e.GetType().Name}). Some VPN port-forwards can't be reached from the same PC - test with the phone on mobile data." };
        }
    }

    /// a fresh one-time pairing code + the QR payload
    public static JsonObject NewPairing() {
        if (!Running) Start();
        pairCode = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        pairUntil = DateTime.UtcNow.AddMinutes(10); pairFails = 0;
        var hosts = Routes();
        var payload = new JsonObject { ["v"] = 1, ["n"] = Environment.MachineName, ["h"] = new JsonArray(hosts.Select(h => (JsonNode)new JsonObject { ["a"] = (string)h["a"], ["p"] = (int)h["p"] }).ToArray()), ["fp"] = Fingerprint, ["c"] = pairCode };
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(payload.ToJsonString())).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return new JsonObject { ["link"] = "bedrock://pair?d=" + b64, ["hosts"] = hosts, ["fingerprint"] = Fingerprint, ["until"] = pairUntil.ToLocalTime().ToString("t") };
    }
    public static void CancelPairing() { pairCode = null; }

    static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    static async Task Serve(TcpClient c) {
        using (c) {
            try {
                c.ReceiveTimeout = 15000; c.SendTimeout = 15000;
                using var ssl = new SslStream(c.GetStream(), false);
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = Cert(), EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13 });
                var (method, path, headers, body) = await ReadRequest(ssl);
                if (method == null) return;
                var ip = Ip(c);
                var (code, json) = Route(method, path, headers, body, ip);
                if (code is 401 or 403 or 404) { Fail(ip); await Task.Delay(700); } // slow down anyone guessing
                // videos and backups stream from disk; only the routes below can ask for that
                if (json is JsonObject fo && (string)fo["__file"] is string fp) await SendFile(ssl, fp, (string)fo["__type"], headers.TryGetValue("Range", out var rg) ? rg : null);
                else await Send(ssl, code, json);
            } catch (Exception e) { if (e is not IOException) Store.Log("phone link: " + e.Message); }
        }
    }

    static async Task<(string, string, Dictionary<string, string>, byte[])> ReadRequest(Stream s) {
        var buf = new MemoryStream(); var one = new byte[4096]; int headEnd = -1;
        while (headEnd < 0) {
            int n = await s.ReadAsync(one); if (n <= 0) return (null, null, null, null);
            buf.Write(one, 0, n);
            if (buf.Length > 32768) return (null, null, null, null);
            headEnd = IndexOf(buf.GetBuffer(), (int)buf.Length, "\r\n\r\n"u8);
        }
        var all = buf.ToArray();
        var head = Encoding.ASCII.GetString(all, 0, headEnd).Split("\r\n");
        var first = head[0].Split(' ');
        var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in head.Skip(1)) { int i = l.IndexOf(':'); if (i > 0) h[l[..i].Trim()] = l[(i + 1)..].Trim(); }
        int len = h.TryGetValue("Content-Length", out var cl) && int.TryParse(cl, out var x) ? x : 0;
        if (len > 8 << 20) return (null, null, null, null);
        var body = new byte[len]; int have = Math.Min(len, all.Length - headEnd - 4);
        Array.Copy(all, headEnd + 4, body, 0, have);
        while (have < len) { int n = await s.ReadAsync(body.AsMemory(have)); if (n <= 0) break; have += n; }
        return (first[0], first.Length > 1 ? first[1] : "/", h, body);
    }
    static int IndexOf(byte[] b, int len, ReadOnlySpan<byte> pat) { for (int i = 0; i + pat.Length <= len; i++) if (b.AsSpan(i, pat.Length).SequenceEqual(pat)) return i; return -1; }

    static async Task Send(Stream s, int code, JsonNode json) {
        var body = Encoding.UTF8.GetBytes(json?.ToJsonString() ?? "{}");
        var head = $"HTTP/1.1 {code} {(code < 300 ? "OK" : "Error")}\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
        await s.WriteAsync(Encoding.ASCII.GetBytes(head)); await s.WriteAsync(body); await s.FlushAsync();
    }

    static async Task SendFile(Stream s, string path, string type, string range) {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, FileOptions.SequentialScan);
        long len = f.Length, from = 0;
        if (range != null && range.StartsWith("bytes=") && long.TryParse(range[6..].Split('-')[0], out var r0) && r0 > 0 && r0 < len) from = r0; // resume
        var head = $"HTTP/1.1 {(from > 0 ? "206 Partial Content" : "200 OK")}\r\nContent-Type: {type}\r\nContent-Length: {len - from}\r\n"
            + (from > 0 ? $"Content-Range: bytes {from}-{len - 1}/{len}\r\n" : "") + "Accept-Ranges: bytes\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
        await s.WriteAsync(Encoding.ASCII.GetBytes(head));
        f.Position = from; await f.CopyToAsync(s, 1 << 20); await s.FlushAsync();
    }

    static (int, JsonNode) Route(string method, string path, Dictionary<string, string> h, byte[] body, string from) {
        var p = path.Split('?')[0];
        var q = System.Web.HttpUtility.ParseQueryString(path.Contains('?') ? path[(path.IndexOf('?') + 1)..] : "");
        // nothing answers anonymous visitors: no "hello", and pairing exists only while a QR code is on screen
        bool hasAuth = h.ContainsKey("Authorization");
        if (!Vault.Unlocked || !Store.Loaded) return hasAuth ? (423, (JsonNode)new JsonObject { ["error"] = "Bedrock on your PC is locked." }) : (404, (JsonNode)null);
        if (p == "/api/pair" && method == "POST") {
            if (pairCode == null || DateTime.UtcNow > pairUntil) return (404, null);
            JsonObject m; try { m = JsonNode.Parse(body) as JsonObject; } catch { return (404, null); }
            var code = (string)m?["code"] ?? "";
            if (code.Length != pairCode.Length || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(code), Encoding.ASCII.GetBytes(pairCode))) {
                if (++pairFails >= 5) pairCode = null;
                return (403, new JsonObject { ["error"] = "Wrong pairing code." });
            }
            pairCode = null;
            var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var dev = new JsonObject { ["id"] = Guid.NewGuid().ToString("n")[..12], ["name"] = Trim((string)m["device"], 60) ?? "iPhone", ["kind"] = (string)m["kind"] == "pc" ? "pc" : "phone", ["hash"] = Hash(token), ["paired"] = DateTime.Now.ToString("s"), ["lastSeen"] = DateTime.Now.ToString("s"), ["from"] = from };
            Store.Devices.Add(dev); Store.SaveDevices();
            Event?.Invoke(new JsonObject { ["type"] = "paired", ["device"] = (string)dev["name"] });
            return (200, new JsonObject { ["token"] = token, ["pc"] = Environment.MachineName, ["device"] = (string)dev["id"] });
        }
        // everything else needs a paired device
        var auth = h.TryGetValue("Authorization", out var a) && a.StartsWith("Bearer ") ? a[7..] : "";
        var d = auth.Length > 0 ? Store.Devices.FirstOrDefault(x => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes((string)x["hash"]), Encoding.ASCII.GetBytes(Hash(auth)))) : null;
        if (d == null) return hasAuth ? (401, (JsonNode)new JsonObject { ["error"] = "This phone isn't paired with this PC any more. Pair it again." }) : (404, (JsonNode)null);
        var seenWas = (string)d["lastSeen"];
        d["lastSeen"] = DateTime.Now.ToString("s");
        if (seenWas == null || (DateTime.Now - DateTime.Parse(seenWas)).TotalMinutes > 5) Store.SaveDevices();
        Event?.Invoke(new JsonObject { ["type"] = "seen", ["device"] = (string)d["name"], ["what"] = p });

        switch (p) {
            case "/api/status":
                return (200, new JsonObject { ["pc"] = Environment.MachineName, ["rocks"] = Store.Index.Count, ["notes"] = Store.Notes.Values.Count(n => (bool?)n["deleted"] != true), ["time"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    ["routes"] = new JsonArray(Routes().Select(r => (JsonNode)new JsonObject { ["a"] = (string)r["a"], ["p"] = (int)r["p"] }).ToArray()) });
            case "/api/unpair" when method == "POST": // the phone removes itself: nothing left behind on the PC
                Store.Devices.Remove(d); Store.SaveDevices();
                Event?.Invoke(new JsonObject { ["type"] = "unpaired", ["device"] = (string)d["name"] });
                return (200, new JsonObject { ["ok"] = true });
            case "/api/index":
                return (200, new JsonArray(Store.Index.Select(e => (JsonNode)PhoneEntry(e)).ToArray()));
            case "/api/notes" when method == "GET": {
                long since = long.TryParse(q["since"], out var sv) ? sv : 0;
                return (200, new JsonObject { ["now"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ["notes"] = new JsonArray(Store.Notes.Values.Where(n => ((long?)n["updated"] ?? 0) > since).Select(n => (JsonNode)n.DeepClone()).ToArray()) });
            }
            case "/api/notes" when method == "POST": {
                var r = MergeNotes(JsonNode.Parse(body) as JsonArray ?? new JsonArray());
                if (r.saved > 0) Event?.Invoke(new JsonObject { ["type"] = "notes", ["count"] = r.saved });
                return (200, new JsonObject { ["saved"] = r.savedIds, ["kept"] = r.keptIds });
            }
            // recordings: their info and hashes (no file paths); the videos stay on this PC
            case "/api/sessions":
                return (200, new JsonArray(Sessions.All().OfType<JsonObject>().Select(x => (JsonNode)Recorder.Public(x)).ToArray()));
            case "/api/thumb": {
                var s = Sessions.All().OfType<JsonObject>().FirstOrDefault(x => (string)x["id"] == q["id"]);
                var f = (string)s?["thumb"];
                // a paired device asking for a missing picture isn't guessing: answer empty instead of 404 (which counts toward a ban)
                return (200, f != null && File.Exists(f) ? new JsonObject { ["jpg"] = Convert.ToBase64String(File.ReadAllBytes(f)) } : new JsonObject());
            }
            case "/api/video": { // the recording itself, for "Download" on a linked PC
                var f = (string)Sessions.All().OfType<JsonObject>().FirstOrDefault(x => (string)x["id"] == q["id"])?["file"];
                return f != null && File.Exists(f) ? (200, new JsonObject { ["__file"] = f, ["__type"] = "video/mp4" }) : (410, new JsonObject { ["error"] = "That recording isn't on this PC any more." });
            }
            case "/api/backups" when method == "POST": { // a phone: its free space + the backups it holds -> what to fetch
                JsonObject b; try { b = JsonNode.Parse(body) as JsonObject; } catch { b = null; }
                return (200, Backup.CheckIn(d, b));
            }
            case "/api/rockfile": { // an encrypted backup assigned to this phone (never anything else)
                var f = Backup.FileFor(d, q["id"]);
                return f != null ? (200, new JsonObject { ["__file"] = f, ["__type"] = "application/octet-stream" }) : (410, new JsonObject { ["error"] = "Not waiting for this phone." });
            }
            case "/api/gameicon": { // a Roblox game icon, cached on this PC (so the phone never asks Roblox itself), made small
                var f = long.TryParse(q["id"], out var u) ? Path.Combine(Store.Dir, "thumbs", $"roblox-{u}.png") : null;
                if (f == null || !File.Exists(f)) return (200, new JsonObject());
                using var src = System.Drawing.Image.FromFile(f);
                using var bmp = new System.Drawing.Bitmap(128, 128);
                using (var g = System.Drawing.Graphics.FromImage(bmp)) { g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.DrawImage(src, 0, 0, 128, 128); }
                using var ms = new MemoryStream(); bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                return (200, new JsonObject { ["png"] = Convert.ToBase64String(ms.ToArray()) });
            }
        }
        return (404, null);
    }

    /// newest edit wins; deleted notes stay as tombstones so every device deletes them
    public static (int saved, JsonArray savedIds, JsonArray keptIds) MergeNotes(JsonArray arr) {
        var saved = new JsonArray(); var kept = new JsonArray();
        foreach (var n in arr.OfType<JsonObject>()) {
            var id = (string)n["id"]; if (string.IsNullOrEmpty(id) || id.Length > 64 || id.Any(c => !char.IsLetterOrDigit(c) && c != '-')) continue;
            long up = (long?)n["updated"] ?? 0;
            if (Store.Notes.TryGetValue(id, out var cur) && ((long?)cur["updated"] ?? 0) >= up) { kept.Add(id); continue; }
            var clean = new JsonObject { ["id"] = id, ["updated"] = up };
            if ((bool?)n["deleted"] == true) clean["deleted"] = true;
            else foreach (var k in new[] { "title", "body", "tags", "folder", "created", "pinned" }) if (n[k] != null) clean[k] = n[k].DeepClone();
            Store.SaveNote(clean); saved.Add(id);
        }
        return (saved.Count, saved, kept);
    }

    static string Trim(string s, int n) => s == null ? null : s.Length > n ? s[..n] : s;

    static JsonObject PhoneEntry(JsonObject e) {
        var m = e["meta"] as JsonObject ?? new JsonObject();
        return new JsonObject {
            ["id"] = (string)e["id"], ["name"] = (string)e["name"], ["kind"] = (string)e["kind"], ["size"] = (long?)e["size"], ["rockSize"] = (long?)e["rockSize"],
            ["created"] = (string)e["created"], ["collection"] = (string)e["collection"], ["replacedBy"] = (string)e["replacedBy"],
            ["chain"] = (string)e["chain"]?["name"], ["layers"] = e["chain"]?["layers"]?.DeepClone(),
            ["plainSha256"] = (string)m["plainSha256"], ["description"] = (string)m["description"], ["tags"] = m["tags"]?.DeepClone(),
            ["game"] = m["game"] is JsonObject g ? new JsonObject { ["title"] = (string)g["title"], ["mode"] = (string)g["mode"], ["version"] = (string)g["version"] } : null,
            ["verdict"] = (string)m["analysis"]?["verdict"], ["verdictText"] = (string)m["analysis"]?["verdictText"], ["duration"] = (double?)m["analysis"]?["duration"],
            ["flags"] = new JsonArray((m["analysis"]?["flags"] as JsonArray ?? new JsonArray()).Select(f => (JsonNode)(string)f?["text"]).ToArray()),
            ["markers"] = m["markers"]?.DeepClone(), ["tsaTime"] = (string)m["tsa"]?["time"],
            ["places"] = new JsonArray((e["locations"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Select(l => (JsonNode)new JsonObject {
                ["where"] = (string)l["kind"] == "remote" ? (string)l["remote"] : "PC", ["type"] = (string)l["type"],
                ["url"] = (string)l["link"]?["url"], ["level"] = (string)l["link"]?["safety"]?["level"] }).ToArray()),
        };
    }

    public static JsonArray DeviceList() => new(Store.Devices.Select(d => (JsonNode)new JsonObject { ["id"] = (string)d["id"], ["name"] = (string)d["name"], ["kind"] = (string)d["kind"] ?? "phone", ["paired"] = (string)d["paired"], ["lastSeen"] = (string)d["lastSeen"] }).ToArray());
    public static void Forget(string id) { Store.Devices.RemoveAll(d => (string)d["id"] == id); Store.SaveDevices(); }
}
