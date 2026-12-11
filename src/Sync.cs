// Phone link: HTTPS with Bedrock's own certificate. The QR code carries the certificate's SHA-256 fingerprint,
// so the phone pins it - no certificate authority, and nobody in between (Wi-Fi, your router, the internet when
// you use your own domain/port) can pretend to be your PC. Pairing uses a one-time code from the QR; each phone
// then gets its own random token (only its hash is stored, in the vault). Notes sync both ways (newest wins).
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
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
    const string KeyName = "Bedrock.PhoneLink";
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

    public static void Start() {
        Stop();
        var s = (JsonObject)Store.Settings["sync"];
        Port = (int?)s["port"] ?? 47615;
        Cert();
        var l = new TcpListener(IPAddress.Any, Port);
        try { l.Start(); } catch (SocketException e) { throw new BedrockError($"Port {Port} is busy ({e.SocketErrorCode}). Pick another port."); }
        listener = l; cts = new CancellationTokenSource(); var ct = cts.Token;
        _ = Task.Run(async () => {
            while (!ct.IsCancellationRequested) {
                TcpClient c;
                try { c = await l.AcceptTcpClientAsync(ct); } catch { break; }
                _ = Task.Run(() => Serve(c));
            }
        });
    }
    public static void Stop() { try { cts?.Cancel(); listener?.Stop(); } catch { } listener = null; cert = null; }

    public static List<string> LanIps() {
        var o = new List<string>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces()) {
            if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var ip = ni.GetIPProperties();
            if (!ip.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork)) continue;
            foreach (var u in ip.UnicastAddresses)
                if (u.Address.AddressFamily == AddressFamily.InterNetwork) { var b = u.Address.GetAddressBytes(); if (b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] < 32) || (b[0] == 192 && b[1] == 168)) o.Add(u.Address.ToString()); }
        }
        return o.Distinct().ToList();
    }

    /// a fresh one-time pairing code + the QR payload
    public static JsonObject NewPairing() {
        if (!Running) Start();
        pairCode = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        pairUntil = DateTime.UtcNow.AddMinutes(10); pairFails = 0;
        var s = (JsonObject)Store.Settings["sync"];
        var hosts = new JsonArray();
        foreach (var ip in LanIps()) hosts.Add(new JsonObject { ["a"] = ip, ["p"] = Port });
        var ext = ((string)s["host"] ?? "").Trim();
        if (ext.Length > 0) hosts.Add(new JsonObject { ["a"] = ext, ["p"] = (int?)s["extPort"] is int ep && ep > 0 ? ep : Port });
        var payload = new JsonObject { ["v"] = 1, ["n"] = Environment.MachineName, ["h"] = hosts, ["fp"] = Fingerprint, ["c"] = pairCode };
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(payload.ToJsonString())).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return new JsonObject { ["link"] = "bedrock://pair?d=" + b64, ["hosts"] = hosts.DeepClone(), ["fingerprint"] = Fingerprint, ["until"] = pairUntil.ToLocalTime().ToString("t") };
    }

    static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    static async Task Serve(TcpClient c) {
        using (c) {
            try {
                c.ReceiveTimeout = 15000; c.SendTimeout = 15000;
                using var ssl = new SslStream(c.GetStream(), false);
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = Cert(), EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13 });
                var (method, path, headers, body) = await ReadRequest(ssl);
                if (method == null) return;
                var (code, json) = Route(method, path, headers, body, ((IPEndPoint)c.Client.RemoteEndPoint).Address.ToString());
                await Send(ssl, code, json);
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
        if (len > 16 << 20) return (null, null, null, null);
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

    static (int, JsonNode) Route(string method, string path, Dictionary<string, string> h, byte[] body, string from) {
        var p = path.Split('?')[0];
        var q = System.Web.HttpUtility.ParseQueryString(path.Contains('?') ? path[(path.IndexOf('?') + 1)..] : "");
        if (p == "/api/hello") return (200, new JsonObject { ["app"] = "bedrock", ["v"] = 1, ["locked"] = !Vault.Unlocked });
        if (!Vault.Unlocked || !Store.Loaded) return (423, new JsonObject { ["error"] = "Bedrock on your PC is locked." });
        if (p == "/api/pair" && method == "POST") {
            var m = JsonNode.Parse(body) as JsonObject;
            if (pairCode == null || DateTime.UtcNow > pairUntil) return (410, new JsonObject { ["error"] = "This QR code expired. Show a new one on the PC." });
            var code = (string)m?["code"] ?? "";
            if (code.Length != pairCode.Length || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(code), Encoding.ASCII.GetBytes(pairCode))) {
                if (++pairFails >= 5) pairCode = null;
                return (403, new JsonObject { ["error"] = "Wrong pairing code." });
            }
            pairCode = null;
            var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var dev = new JsonObject { ["id"] = Guid.NewGuid().ToString("n")[..12], ["name"] = Trim((string)m["device"], 60) ?? "iPhone", ["hash"] = Hash(token), ["paired"] = DateTime.Now.ToString("s"), ["lastSeen"] = DateTime.Now.ToString("s"), ["from"] = from };
            Store.Devices.Add(dev); Store.SaveDevices();
            Event?.Invoke(new JsonObject { ["type"] = "paired", ["device"] = (string)dev["name"] });
            return (200, new JsonObject { ["token"] = token, ["pc"] = Environment.MachineName, ["device"] = (string)dev["id"] });
        }
        // everything else needs a paired device
        var auth = h.TryGetValue("Authorization", out var a) && a.StartsWith("Bearer ") ? a[7..] : "";
        var d = auth.Length > 0 ? Store.Devices.FirstOrDefault(x => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes((string)x["hash"]), Encoding.ASCII.GetBytes(Hash(auth)))) : null;
        if (d == null) return (401, new JsonObject { ["error"] = "This phone isn't paired (or was removed). Pair it again." });
        var seenWas = (string)d["lastSeen"];
        d["lastSeen"] = DateTime.Now.ToString("s");
        if (seenWas == null || (DateTime.Now - DateTime.Parse(seenWas)).TotalMinutes > 5) Store.SaveDevices();
        Event?.Invoke(new JsonObject { ["type"] = "seen", ["device"] = (string)d["name"], ["what"] = p });

        switch (p) {
            case "/api/status":
                return (200, new JsonObject { ["pc"] = Environment.MachineName, ["rocks"] = Store.Index.Count, ["notes"] = Store.Notes.Values.Count(n => (bool?)n["deleted"] != true), ["time"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
            case "/api/index":
                return (200, new JsonArray(Store.Index.Select(e => (JsonNode)PhoneEntry(e)).ToArray()));
            case "/api/notes" when method == "GET": {
                long since = long.TryParse(q["since"], out var sv) ? sv : 0;
                return (200, new JsonObject { ["now"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ["notes"] = new JsonArray(Store.Notes.Values.Where(n => ((long?)n["updated"] ?? 0) > since).Select(n => (JsonNode)n.DeepClone()).ToArray()) });
            }
            case "/api/notes" when method == "POST": {
                var arr = JsonNode.Parse(body) as JsonArray ?? new JsonArray();
                var saved = new JsonArray(); var kept = new JsonArray();
                foreach (var n in arr.OfType<JsonObject>()) {
                    var id = (string)n["id"]; if (string.IsNullOrEmpty(id) || id.Length > 64) continue;
                    long up = (long?)n["updated"] ?? 0;
                    if (Store.Notes.TryGetValue(id, out var cur) && ((long?)cur["updated"] ?? 0) >= up) { kept.Add(id); continue; }
                    var clean = new JsonObject { ["id"] = id, ["updated"] = up };
                    if ((bool?)n["deleted"] == true) clean["deleted"] = true;
                    else foreach (var k in new[] { "title", "body", "tags", "folder", "created", "pinned" }) if (n[k] != null) clean[k] = n[k].DeepClone();
                    Store.SaveNote(clean); saved.Add(id);
                }
                if (saved.Count > 0) Event?.Invoke(new JsonObject { ["type"] = "notes", ["count"] = saved.Count });
                return (200, new JsonObject { ["saved"] = saved, ["kept"] = kept });
            }
        }
        return (404, new JsonObject { ["error"] = "Not found." });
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

    public static JsonArray DeviceList() => new(Store.Devices.Select(d => (JsonNode)new JsonObject { ["id"] = (string)d["id"], ["name"] = (string)d["name"], ["paired"] = (string)d["paired"], ["lastSeen"] = (string)d["lastSeen"] }).ToArray());
    public static void Forget(string id) { Store.Devices.RemoveAll(d => (string)d["id"] == id); Store.SaveDevices(); }
}
