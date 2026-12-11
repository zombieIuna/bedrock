// Finds importable notes in files, folders and zips (Notesnook "Export notes", Notion "Export" (zip inside zip),
// Obsidian vaults, plain .md/.txt/.html). The page turns them into notes (front-matter, HTML -> Markdown).
// Nothing is written here - the texts go straight into the encrypted vault.
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;

namespace Bedrock;

public static class Importer {
    static readonly string[] Ext = { ".md", ".markdown", ".txt", ".html", ".htm" };
    const int MaxFiles = 20000; const long MaxBytes = 8 << 20;

    public static JsonObject Scan(IEnumerable<string> paths) {
        var files = new JsonArray(); int skipped = 0; var notes = new List<string>();
        void Add(string rel, string ext, Func<Stream> open, DateTime mtime, long len) {
            if (files.Count >= MaxFiles) { skipped++; return; }
            if (len > MaxBytes) { skipped++; return; }
            string text;
            using (var s = open()) using (var r = new StreamReader(s, Encoding.UTF8, true)) text = r.ReadToEnd();
            files.Add(new JsonObject { ["path"] = rel.Replace('\\', '/'), ["ext"] = ext, ["text"] = text, ["mtime"] = new DateTimeOffset(mtime).ToUnixTimeMilliseconds() });
        }
        void Zip(Stream zs, string prefix, int depth) {
            using var z = new ZipArchive(zs, ZipArchiveMode.Read);
            foreach (var e in z.Entries) {
                if (e.FullName.EndsWith('/')) continue;
                var ext = Path.GetExtension(e.Name).ToLowerInvariant();
                if (ext == ".zip" && depth < 2) { using var inner = e.Open(); var ms = new MemoryStream(); inner.CopyTo(ms); ms.Position = 0; Zip(ms, prefix + Path.GetFileNameWithoutExtension(e.Name) + "/", depth + 1); continue; }
                if (ext == ".nnbackup") { notes.Add("Notesnook .nnbackup files are encrypted by Notesnook - use Settings > Export notes (Markdown) in Notesnook instead."); skipped++; continue; }
                if (!Ext.Contains(ext)) { skipped++; continue; }
                Add(prefix + e.FullName, ext, () => e.Open(), e.LastWriteTime.DateTime, e.Length);
            }
        }
        foreach (var p in paths) {
            if (Directory.Exists(p)) {
                var root = Path.GetFileName(p.TrimEnd('\\', '/'));
                foreach (var f in Directory.EnumerateFiles(p, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })) {
                    var rel = root + "/" + Path.GetRelativePath(p, f);
                    if (rel.Split('/', '\\').Any(x => x.StartsWith('.'))) continue; // .obsidian, .trash, .git
                    var ext = Path.GetExtension(f).ToLowerInvariant();
                    if (ext == ".zip") { using var zs = File.OpenRead(f); Zip(zs, Path.GetFileNameWithoutExtension(f) + "/", 1); continue; }
                    if (!Ext.Contains(ext)) { skipped++; continue; }
                    var fi = new FileInfo(f); Add(rel, ext, () => File.OpenRead(f), fi.LastWriteTime, fi.Length);
                }
            } else if (File.Exists(p)) {
                var ext = Path.GetExtension(p).ToLowerInvariant();
                if (ext == ".zip") { using var zs = File.OpenRead(p); Zip(zs, "", 0); }
                else if (ext == ".nnbackup") notes.Add("Notesnook .nnbackup files are encrypted by Notesnook - use Settings > Export notes (Markdown) in Notesnook instead.");
                else if (Ext.Contains(ext)) { var fi = new FileInfo(p); Add(fi.Name, ext, () => File.OpenRead(p), fi.LastWriteTime, fi.Length); }
                else skipped++;
            }
        }
        return new JsonObject { ["files"] = files, ["skipped"] = skipped, ["notes"] = new JsonArray(notes.Distinct().Select(x => (JsonNode)x).ToArray()) };
    }
}
