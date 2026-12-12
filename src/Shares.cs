// Share links: a copy of a recording in one of your clouds, behind a public link that ends after a day, a
// week, a month or a year. Where the cloud supports expiring links the link itself expires; Bedrock also deletes
// the shared copy when the time is up (or right away with "Stop sharing"), so the link dies either way. If the
// PC is off at that moment, it's removed the next time Bedrock is unlocked.
using System.Text.Json.Nodes;

namespace Bedrock;

public static class Shares {
    static readonly object gate = new();
    static JsonArray L { get { if (Store.Settings["shares"] is not JsonArray a) Store.Settings["shares"] = a = new JsonArray(); return a; } }

    public static JsonArray List() { lock (gate) return (JsonArray)L.DeepClone(); }
    public static void Add(JsonObject s) { lock (gate) { L.Add(s.DeepClone()); Store.SaveSettings(); } }

    public static JsonArray Stop(string id) {
        JsonObject s;
        lock (gate) s = L.OfType<JsonObject>().FirstOrDefault(x => (string)x["id"] == id);
        if (s == null) return List();
        Cloud.Purge((string)s["remote"], (string)s["path"]); // the files go, so the link stops working
        lock (gate) { L.Remove(s); Store.SaveSettings(); }
        return List();
    }

    /// delete every shared copy whose time is up
    public static int Sweep() {
        if (!Vault.Unlocked) return 0;
        List<JsonObject> due;
        lock (gate) due = L.OfType<JsonObject>().Where(x => DateTime.TryParse((string)x["expires"], out var t) && t <= DateTime.Now).ToList();
        int n = 0;
        foreach (var s in due) {
            try { Cloud.Purge((string)s["remote"], (string)s["path"]); }
            catch (Exception e) { if (!e.Message.Contains("not found")) { Store.Log("share sweep: " + e.Message); continue; } } // offline: try again later
            lock (gate) { L.Remove(s); Store.SaveSettings(); } n++;
        }
        return n;
    }
}
