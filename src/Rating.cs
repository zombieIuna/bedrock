// Honest chain rating. The question it answers: how long would a well-funded attacker (1,000 high-end GPUs)
// need to guess the key, and is anything in the chain weak? More layers do NOT add much once one strong
// cipher is in - the key and the key stretching decide almost everything.
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Bedrock;

public static class Rating {
    const double Gpus = 1000;
    static readonly string[] Common = { "password", "123456", "qwerty", "letmein", "minecraft", "roblox", "bedwars", "iloveyou", "dragon", "monkey", "football", "abc123", "admin", "welcome", "princess", "sunshine", "master", "shadow", "superman", "batman", "pokemon", "trustno1" };

    /// Rough guessing entropy of a password, in bits. Deliberately pessimistic.
    public static double PasswordBits(string pw) {
        if (string.IsNullOrEmpty(pw)) return 0;
        var low = pw.ToLowerInvariant();
        if (Common.Any(c => low.Contains(c)) && pw.Length < 14) return Math.Min(20, pw.Length * 2);
        // looks like a passphrase: words separated by spaces/dashes
        var words = Regex.Split(pw.Trim(), @"[\s\-_.]+").Where(w => w.Length > 0).ToArray();
        double wordBits = words.Length >= 3 && words.All(w => w.All(char.IsLetter)) ? words.Length * 12.9 : double.MaxValue;
        int pool = 0;
        if (pw.Any(char.IsLower)) pool += 26;
        if (pw.Any(char.IsUpper)) pool += 26;
        if (pw.Any(char.IsDigit)) pool += 10;
        if (pw.Any(c => c < 128 && !char.IsLetterOrDigit(c))) pool += 33;
        if (pw.Any(c => c >= 128)) pool += 100;
        double bits = pw.Length * Math.Log2(Math.Max(pool, 2));
        // repeats and keyboard/number runs make it far easier
        int distinct = pw.Distinct().Count();
        if (distinct < pw.Length / 2.0) bits *= 0.55;
        if (Regex.IsMatch(low, "(0123|1234|2345|3456|4567|5678|6789|abcd|qwer|asdf|zxcv)")) bits -= 12;
        if (Regex.IsMatch(pw, @"^[A-Z]?[a-z]+\d{1,4}[!.?]?$")) bits = Math.Min(bits, 30); // "Word1234!"
        return Math.Max(0, Math.Min(bits, wordBits));
    }

    /// Guesses per second for one high-end GPU against one KDF step (ballpark figures, on purpose generous to the attacker).
    static double StepGps(KdfStep k) => k.Algo switch {
        "argon2id" => 1e12 / (2.0 * k.MemoryMiB * 1048576.0 * k.Iterations),
        "pbkdf2-sha512" => 4.3e9 / k.Iterations,
        "pbkdf2-streebog512" => 2e8 / k.Iterations,
        "scrypt" => 1e12 / (4.0 * 128 * k.R * Math.Pow(2, k.LogN)),
        _ => 1e9
    };

    public static double Gps(Recipe r) => 1.0 / r.Kdf.Sum(k => 1.0 / StepGps(k));

    /// Unlock time on THIS PC (from the measured benchmark), seconds.
    public static double UnlockSeconds(Recipe r, JsonObject bench) {
        double s = 0;
        foreach (var k in r.Kdf) {
            s += k.Algo switch {
                "argon2id" => k.MemoryMiB * k.Iterations * ((double?)bench?["argon2MsPerMiB"] ?? 7) / 1000,
                "pbkdf2-sha512" => k.Iterations * ((double?)bench?["pbkdf2ShaMsPerIter"] ?? 0.004) / 1000,
                "pbkdf2-streebog512" => k.Iterations * ((double?)bench?["pbkdf2GostMsPerIter"] ?? 0.04) / 1000,
                "scrypt" => Math.Pow(2, k.LogN) * k.R / 8 * ((double?)bench?["scryptMsPerN"] ?? 0.005) / 1000,
                _ => 0
            };
        }
        return s;
    }

    public static string Human(double sec) {
        if (double.IsInfinity(sec) || sec > 1e30) return "longer than the universe will exist, many times over";
        if (sec < 1) return "under a second";
        if (sec < 120) return $"{sec:F0} seconds";
        if (sec < 7200) return $"{sec / 60:F0} minutes";
        if (sec < 172800) return $"{sec / 3600:F0} hours";
        double y = sec / 31557600;
        if (sec < 31557600 * 2) return $"{sec / 86400:F0} days";
        if (y < 1e3) return $"{y:F0} years";
        if (y < 1e6) return $"{y / 1e3:F0} thousand years";
        if (y < 1e9) return $"{y / 1e6:F0} million years";
        if (y < 1e12) return $"{y / 1e9:F0} billion years";
        return $"10^{Math.Log10(y):F0} years";
    }

    /// pwBits < 0 = no password typed yet: rate the chain itself with a sample password.
    public static JsonObject Rate(Recipe r, double pwBits, int keyfiles, bool chainKeptApart, JsonObject bench) {
        var f = new JsonArray();
        void Add(string level, string text) => f.Add(new JsonObject { ["level"] = level, ["text"] = text });
        try { r.Validate(); } catch (BedrockError e) { return new JsonObject { ["score"] = 0, ["label"] = "Invalid", ["findings"] = new JsonArray(new JsonObject { ["level"] = "bad", ["text"] = e.Message }) }; }

        bool sample = pwBits < 0;
        double bits = 0;
        if (r.NeedPassword) bits += sample ? 60 : pwBits;
        if (keyfiles > 0 || r.NeedKeyfiles > 0) bits += 256;
        if (r.Pepper != null && chainKeptApart) bits += 256;
        bits = Math.Min(bits, 512);
        double gps = Gps(r) * Gpus;
        double sec = Math.Pow(2, Math.Min(bits, 1000) - 1) / gps;
        double years = sec / 31557600;

        // ---- key ----
        if (sample) Add("info", "Rated with a sample 60-bit password (like a random 10-character one or a 5-word passphrase). Type your real password when encrypting for a real rating.");
        else if (r.NeedPassword) {
            if (pwBits < 35) Add("bad", $"The password is weak (~{pwBits:F0} bits). Use a 6+ word passphrase or a long random password.");
            else if (pwBits < 60) Add("warn", $"The password is ~{pwBits:F0} bits - okay, but key stretching is doing a lot of the work.");
            else Add("good", $"Strong password (~{pwBits:F0} bits, rough estimate).");
        }
        if (keyfiles > 0 || r.NeedKeyfiles > 0) Add("good", "A keyfile makes guessing impossible - as long as the keyfile itself stays private. Lose it and the data is gone.");
        if (r.Pepper != null) Add(chainKeptApart ? "good" : "warn", chainKeptApart
            ? "The .chain file holds a 256-bit secret. Kept apart from the .rock files (USB, phone), it's a second factor."
            : "The .chain file holds a 256-bit secret, but it only helps if you keep it somewhere other than next to the .rock files.");

        // ---- KDF ----
        foreach (var k in r.Kdf) {
            switch (k.Algo) {
                case "argon2id":
                    if (k.MemoryMiB >= 256 && k.Iterations >= 3) Add("good", $"Argon2id {k.MemoryMiB} MiB x{k.Iterations}: memory-hard, the best defence against GPU guessing.");
                    else if (k.MemoryMiB >= 64) Add("good", $"Argon2id {k.MemoryMiB} MiB x{k.Iterations}: solid.");
                    else Add("warn", $"Argon2id with only {k.MemoryMiB} MiB is light; 256 MiB or more is better.");
                    break;
                case "pbkdf2-sha512": case "pbkdf2-streebog512":
                    if (k.Iterations < 200_000) Add("warn", $"{k.Algo} at {k.Iterations:N0} iterations is cheap for GPUs; it isn't memory-hard. Put Argon2id first.");
                    else Add("info", $"{k.Algo} {k.Iterations:N0} iterations: fine as an extra step, but it isn't memory-hard.");
                    break;
                case "scrypt":
                    Add(k.LogN >= 17 ? "good" : "warn", $"scrypt N=2^{k.LogN}, r={k.R}: memory-hard ({128L * k.R * (1L << k.LogN) / 1048576} MiB).");
                    break;
            }
        }
        if (r.Kdf.Count > 1) Add("info", "Stacked key stretching: the attacker pays for every step on every guess.");

        // ---- ciphers ----
        var ids = r.Layers;
        bool strong128 = ids.Any(i => i != "magma");
        if (!strong128) Add("warn", "Magma alone: 64-bit block, the oldest design here. Bedrock re-keys it per chunk, but pair it with Kuznyechik, AES or Serpent.");
        foreach (var i in ids.Distinct()) {
            var c = Ciphers.All[i];
            Add(i == "magma" ? "info" : "good", $"{c.Name} ({c.Origin}): {c.Note}");
        }
        if (ids.Count != ids.Distinct().Count()) Add("warn", "The same cipher twice adds no real strength (each layer has its own key, but the design is the same).");
        if (ids.Distinct().Count() >= 2) Add("good", "Cascade of different designs: a future break of one cipher alone doesn't expose the data.");
        if (ids.Count > 3) Add("info", "More than 3 layers: slower, with no meaningful extra security.");

        Add("good", $"{Macs.All[r.Mac]} checks every {r.ChunkKiB} KiB chunk: any change, swap or cut in the file is caught before data is written.");
        Add(r.Padding == "padme" ? "good" : "info", r.Padding == "padme" ? "Padmé padding hides the exact size (costs at most ~12% extra)." : "No padding: the exact file size can be read from the .rock size.");
        Add(r.Detached ? "good" : "info", r.Detached ? "Detached chain: the .rock reveals nothing about how it was made. Keep a backup of the .chain - without it the file can't be opened." : "The .rock shows its key-stretching settings (not the cipher layers). That's normal and safe - security never relies on hiding the recipe.");
        Add("info", "Your own design, made of tested parts: the arrangement is yours, every building block is a published, analysed standard. Inventing new ciphers is how encryption gets broken - Bedrock doesn't let you, on purpose.");

        // ---- score ----
        double lg = years <= 0 ? -10 : Math.Log10(years);
        double score = lg < -3 ? 5 : lg < 0 ? 5 + (lg + 3) / 3 * 25 : lg < 6 ? 30 + lg / 6 * 40 : lg < 15 ? 70 + (lg - 6) / 9 * 22 : 92 + Math.Min(8, (lg - 15) / 10 * 8);
        if (!strong128) score = Math.Min(score - 8, 80);
        if (r.Kdf.All(k => k.Algo.StartsWith("pbkdf2")) && r.Kdf.Sum(k => k.Iterations) < 200_000) score -= 8;
        score = Math.Clamp(score, 0, 100);
        string label = score < 25 ? "Unsafe" : score < 50 ? "Weak" : score < 70 ? "Okay" : score < 90 ? "Strong" : "Fortress";

        // ---- speed on this PC ----
        double sp = 0;
        foreach (var l in ids) sp += 1.0 / Math.Max(1, (double?)bench?["cipher"]?[l] ?? 50);
        sp += 1.0 / Math.Max(1, (double?)bench?["mac"]?[r.Mac] ?? 20);
        double cores = Math.Min(Environment.ProcessorCount, 8) * 0.3; // measured: ~41 MB/s real vs 80 estimated at 0.6
        double mbs = cores / sp;

        return new JsonObject {
            ["score"] = Math.Round(score), ["label"] = label, ["crack"] = Human(sec), ["bits"] = Math.Round(bits),
            ["attacker"] = "1,000 high-end GPUs guessing non-stop", ["findings"] = f,
            ["speedMBs"] = Math.Round(mbs), ["unlockSec"] = Math.Round(UnlockSeconds(r, bench), 1),
        };
    }

    public static JsonObject Bench() {
        var key = Entropy.Get(32);
        var buf = new byte[1 << 20]; Random.Shared.NextBytes(buf);
        var c = new JsonObject(); var m = new JsonObject();
        foreach (var (id, info) in Ciphers.All) {
            var l = Ciphers.Make(id, key, Entropy.Get(info.IvBytes));
            var w = System.Diagnostics.Stopwatch.StartNew(); ulong i = 1;
            while (w.ElapsedMilliseconds < 120) l.Xor(buf.AsSpan(0, 65536), i++); // let the JIT finish optimising first
            var sw = System.Diagnostics.Stopwatch.StartNew(); long n = 0;
            while (sw.ElapsedMilliseconds < 250) { l.Xor(buf, i++); n += buf.Length; }
            c[id] = Math.Round(n / 1e6 / sw.Elapsed.TotalSeconds);
        }
        foreach (var id in Macs.All.Keys) {
            var mac = Macs.Make(id, key);
            var w = System.Diagnostics.Stopwatch.StartNew(); while (w.ElapsedMilliseconds < 80) mac.BlockUpdate(buf, 0, 65536);
            var sw = System.Diagnostics.Stopwatch.StartNew(); long n = 0;
            while (sw.ElapsedMilliseconds < 200) { mac.BlockUpdate(buf, 0, buf.Length); n += buf.Length; }
            m[id] = Math.Round(n / 1e6 / sw.Elapsed.TotalSeconds);
        }
        var o = new JsonObject { ["cipher"] = c, ["mac"] = m };
        var t = System.Diagnostics.Stopwatch.StartNew();
        Kdf.Run(new Recipe { Kdf = new() { new KdfStep { Algo = "argon2id", MemoryMiB = 32, Iterations = 1, Parallelism = 4 } } }, key, key);
        o["argon2MsPerMiB"] = Math.Round(t.Elapsed.TotalMilliseconds / 32, 2);
        t.Restart(); Kdf.Run(new Recipe { Kdf = new() { new KdfStep { Algo = "pbkdf2-streebog512", Iterations = 5000 } } }, key, key);
        o["pbkdf2GostMsPerIter"] = Math.Round(t.Elapsed.TotalMilliseconds / 5000, 4);
        t.Restart(); Kdf.Run(new Recipe { Kdf = new() { new KdfStep { Algo = "pbkdf2-sha512", Iterations = 50000 } } }, key, key);
        o["pbkdf2ShaMsPerIter"] = Math.Round(t.Elapsed.TotalMilliseconds / 50000, 5);
        t.Restart(); Kdf.Run(new Recipe { Kdf = new() { new KdfStep { Algo = "scrypt", LogN = 14, R = 8 } } }, key, key);
        o["scryptMsPerN"] = Math.Round(t.Elapsed.TotalMilliseconds / 16384, 5);
        o["when"] = DateTime.Now.ToString("s");
        return o;
    }
}
