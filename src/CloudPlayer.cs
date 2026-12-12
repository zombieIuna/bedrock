// Playing a recording that lives in a cloud without downloading it first.
//
// The .rock is made of separately sealed 1 MiB pieces, so any part of the video can be fetched on its own: the
// player asks for a byte range, Bedrock downloads just the pieces that cover it (rclone cat --offset/--count),
// checks each piece's tag, decrypts it in memory and hands the bytes to the player. Nothing decrypted is written
// to disk. A window ahead of where you're watching is kept filled, and playback only starts once the first
// stretch is in memory, so it doesn't stutter. Served to the page through WebView2's request hook - there is no
// local web server and no open port.
using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace Bedrock;

public sealed class CloudPlayer : IDisposable {
    static readonly ConcurrentDictionary<string, CloudPlayer> open = new();

    public readonly string RockId, Remote, Path;
    public long Size => u.Size;
    public double Bitrate; // bytes per second of video (for how far ahead to keep)
    readonly RockPeek peek; readonly Rock.Unlocked u;
    readonly long chunks; readonly int chunk;
    readonly Dictionary<long, byte[]> cache = new(); readonly LinkedList<long> lru = new();
    readonly HashSet<long> loading = new();
    readonly object gate = new();
    readonly CancellationTokenSource cts = new();
    long playhead; DateTime used = DateTime.Now;
    const long CacheMax = 320L << 20;     // decrypted bytes kept in memory
    const int Batch = 8;                  // pieces per cloud request (8 MiB)

    CloudPlayer(string rockId, string remote, string path, RockPeek p, Rock.Unlocked un) {
        RockId = rockId; Remote = remote; Path = path; peek = p; u = un; chunk = u.Chunk; chunks = Rock.ChunkCount(u);
        new Thread(Ahead) { IsBackground = true, Name = "cloud-play" }.Start();
    }

    public static CloudPlayer Get(string rockId) { if (open.TryGetValue(rockId, out var p)) { p.used = DateTime.Now; return p; } return null; }

    /// unlock the .rock (header only, a few KB) and load the first stretch into memory
    public static CloudPlayer Open(string rockId, string remote, string path, Func<RockPeek, Rock.Unlocked> unlock, long prebuffer, double bitrate, Action<long, long> progress, CancellationToken ct) {
        if (open.TryGetValue(rockId, out var have)) { have.used = DateTime.Now; have.Fill(0, prebuffer, progress, ct); return have; }
        RockPeek p = null;
        foreach (var n in new[] { 256L << 10, 4L << 20, 32L << 20 }) {
            var head = Cloud.Range(remote, path, 0, n, ct);
            try { p = Rock.Peek(new MemoryStream(head)); break; } catch (BedrockError e) when (e.Message.Contains("cut short") && head.Length == n) { }
        }
        if (p == null) throw new BedrockError("Couldn't read the start of the file in the cloud.");
        var un = unlock(p);
        var cp = new CloudPlayer(rockId, remote, path, p, un) { Bitrate = bitrate };
        open[rockId] = cp;
        cp.Fill(0, prebuffer, progress, ct);
        return cp;
    }

    /// bytes [pos, pos+max) as far as one response goes; waits for the pieces if they aren't in memory yet
    public byte[] Read(long pos, int max) {
        used = DateTime.Now;
        if (pos >= Size) return Array.Empty<byte>();
        lock (gate) playhead = pos;
        long first = pos / chunk;
        var c = Piece(first, cts.Token);
        int off = (int)(pos - first * chunk);
        int n = Math.Min(max, c.Length - off);
        var outb = new byte[Math.Max(0, n)];
        Buffer.BlockCopy(c, off, outb, 0, outb.Length);
        return outb;
    }

    void Fill(long pos, long bytes, Action<long, long> progress, CancellationToken ct) {
        long first = pos / chunk, last = Math.Min(chunks - 1, (pos + Math.Max(bytes, 1) - 1) / chunk);
        long total = last - first + 1, done = 0;
        for (long i = first; i <= last; i += Batch) {
            ct.ThrowIfCancellationRequested();
            Load(i, (int)Math.Min(Batch, last - i + 1), ct);
            done = Math.Min(total, i - first + Batch);
            progress?.Invoke(done, total);
        }
    }

    byte[] Piece(long idx, CancellationToken ct) {
        for (int tries = 0; ; tries++) {
            lock (gate) {
                if (cache.TryGetValue(idx, out var b)) { lru.Remove(idx); lru.AddFirst(idx); return b; }
                if (!loading.Contains(idx)) break;
            }
            if (tries > 1200) throw new BedrockError("The cloud is too slow right now.");
            Thread.Sleep(25); // someone is already fetching it
        }
        Load(idx, Batch, ct);
        lock (gate) return cache.TryGetValue(idx, out var b) ? b : throw new BedrockError("Couldn't get that part of the video.");
    }

    /// one cloud request for pieces [idx, idx+count), each checked and decrypted
    void Load(long idx, int count, CancellationToken ct) {
        lock (gate) {
            // skip pieces already here or on their way
            while (count > 0 && (cache.ContainsKey(idx) || loading.Contains(idx))) { idx++; count--; }
            if (count <= 0 || idx >= chunks) return;
            count = (int)Math.Min(count, chunks - idx);
            int k = 0; while (k < count && !cache.ContainsKey(idx + k) && !loading.Contains(idx + k)) k++;
            count = k;
            for (int i = 0; i < count; i++) loading.Add(idx + i);
        }
        try {
            long start = Rock.StoredPos(peek, u, idx), len = 0;
            for (int i = 0; i < count; i++) len += Rock.StoredLen(u, idx + i);
            byte[] data = null;
            for (int attempt = 0; attempt < 3 && data == null; attempt++) {
                try { data = Cloud.Range(Remote, Path, start, len, ct); if (data.Length != len) { data = null; throw new BedrockError("The cloud sent a short piece."); } }
                catch (OperationCanceledException) { throw; }
                catch when (attempt < 2) { Thread.Sleep(400 * (attempt + 1)); }
            }
            int off = 0;
            for (int i = 0; i < count; i++) {
                int sl = Rock.StoredLen(u, idx + i);
                var plain = Rock.OpenChunk(u, idx + i, data.AsSpan(off, sl)); off += sl;
                lock (gate) { cache[idx + i] = plain; lru.AddFirst(idx + i); Trim(); }
            }
        } finally { lock (gate) for (int i = 0; i < count; i++) loading.Remove(idx + i); }
    }
    void Trim() {
        while ((long)cache.Count * chunk > CacheMax && lru.Count > 0) {
            var old = lru.Last.Value; lru.RemoveLast();
            if (Math.Abs(old - playhead / chunk) < 4) { lru.AddFirst(old); break; } // never what's playing now
            if (cache.Remove(old, out var b)) Array.Clear(b);
        }
    }

    /// keeps about 40 s (at least 48 MiB) ahead of where you're watching in memory, two requests at a time
    void Ahead() {
        while (!cts.IsCancellationRequested) {
            try {
                if (DateTime.Now - used > TimeSpan.FromMinutes(4)) { Dispose(); return; } // closed the page
                long ph; lock (gate) ph = playhead;
                long want = (long)Math.Max(48L << 20, Bitrate * 40);
                long first = ph / chunk, last = Math.Min(chunks - 1, (ph + want) / chunk);
                var todo = new List<long>();
                lock (gate) for (long i = first; i <= last && todo.Count < 2; i++) if (!cache.ContainsKey(i) && !loading.Contains(i)) { todo.Add(i); i += Batch - 1; }
                if (todo.Count == 0) { Thread.Sleep(300); continue; }
                Parallel.ForEach(todo, i => { try { Load(i, Batch, cts.Token); } catch (Exception e) when (e is not OperationCanceledException) { Store.Log("cloud play: " + e.Message); Thread.Sleep(1500); } });
            } catch (OperationCanceledException) { return; }
            catch (Exception e) { Store.Log("cloud play: " + e.Message); Thread.Sleep(2000); }
        }
    }

    public JsonObject State() { lock (gate) return new JsonObject { ["size"] = Size, ["cached"] = (long)cache.Count * chunk, ["playhead"] = playhead }; }

    public void Dispose() {
        open.TryRemove(RockId, out _);
        cts.Cancel();
        lock (gate) { foreach (var b in cache.Values) Array.Clear(b); cache.Clear(); lru.Clear(); }
    }
    public static void CloseAll() { foreach (var p in open.Values.ToList()) p.Dispose(); }
}
