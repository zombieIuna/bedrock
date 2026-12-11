// Windows-only, user-mode hardening. Without a kernel driver nothing here stops an administrator or kernel
// malware; it does stop ordinary programs running as you from casually reading or injecting into Bedrock.
//  - process DACLs: other processes (even yours) can't open Bedrock or its WebView2 helpers for
//    memory read/write, thread injection or handle duplication; Task Manager can still end it
//  - DLL loading: system32 / app folder only, no network or low-integrity DLLs, no AppInit/global-hook
//    DLL injection (extension points off)
//  - optional: window excluded from screenshots/recording
//  - data folder: only you and SYSTEM (no inherited access)
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json.Nodes;

namespace Bedrock;

public static class Harden {
    public static readonly JsonObject Status = new();

    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetDllDirectory(string p);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetDefaultDllDirectories(uint f);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetProcessMitigationPolicy(int policy, ref uint buf, int size);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("advapi32.dll", SetLastError = true)] static extern uint SetSecurityInfo(IntPtr h, int type, uint info, IntPtr owner, IntPtr group, byte[] dacl, IntPtr sacl);
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint aff);
    [DllImport("kernel32.dll")] static extern bool IsDebuggerPresent();
    [DllImport("kernel32.dll")] static extern bool CheckRemoteDebuggerPresent(IntPtr h, ref bool present);

    // SYSTEM full; the owner (you) only: terminate, query-limited, synchronize, read-control.
    // An OWNER RIGHTS ace also removes the owner's implicit right to rewrite this DACL.
    const string ProcSddl = "D:P(A;;0x1FFFFF;;;SY)(A;;0x00121001;;;OW)";
    static byte[] procDacl;

    /// call first thing in Main
    public static void Early() {
        try { SetDllDirectory(""); SetDefaultDllDirectories(0x00001000); Status["dllSearch"] = true; } catch { Status["dllSearch"] = false; }
        // ProcessImageLoadPolicy (10): NoRemoteImages | NoLowMandatoryLabelImages | PreferSystem32Images
        Status["imageLoad"] = Policy(10, 0b111);
        // ProcessExtensionPointDisablePolicy (6): AppInit DLLs, global window hooks, Winsock LSPs, legacy IMEs
        Status["extensionPoints"] = Policy(6, 1);
        Status["selfDacl"] = Protect(GetCurrentProcess());
    }

    static bool Policy(int policy, uint flags) { try { return SetProcessMitigationPolicy(policy, ref flags, 4); } catch { return false; } }

    static bool Protect(IntPtr h) {
        try {
            if (procDacl == null) {
                // also name your account explicitly: if Bedrock was started from an elevated program its owner is
                // Administrators, and Task Manager (as you) still has to be able to end it
                var me = WindowsIdentity.GetCurrent().User.Value;
                var sd = new RawSecurityDescriptor(ProcSddl + $"(A;;0x00121001;;;{me})");
                procDacl = new byte[sd.DiscretionaryAcl.BinaryLength]; sd.DiscretionaryAcl.GetBinaryForm(procDacl, 0);
            }
            // SE_KERNEL_OBJECT = 6; DACL | PROTECTED_DACL
            return SetSecurityInfo(h, 6, 0x00000004 | 0x80000000, IntPtr.Zero, IntPtr.Zero, procDacl, IntPtr.Zero) == 0;
        } catch { return false; }
    }

    /// the WebView2 helpers hold what you type (passwords, notes) - give them the same lock-down
    static readonly HashSet<int> done = new();
    public static int ProtectPids(IEnumerable<int> pids) {
        lock (done) {
            var live = pids.ToHashSet();
            done.IntersectWith(live);
            foreach (var pid in live) {
                if (done.Contains(pid)) continue;
                var h = OpenProcess(0x00040000 /* WRITE_DAC */, false, pid);
                if (h == IntPtr.Zero) continue;
                if (Protect(h)) done.Add(pid);
                CloseHandle(h);
            }
            Status["webviewProtected"] = done.Count;
            return done.Count;
        }
    }

    // ---- every process under Bedrock (WebView2 browser, renderers, GPU, utility, crashpad) via a toolhelp snapshot
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PE32 { public uint dwSize, cntUsage, th32ProcessID; public IntPtr th32DefaultHeapID; public uint th32ModuleID, cntThreads, th32ParentProcessID; public int pcPriClassBase; public uint dwFlags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile; }
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint f, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr h, ref PE32 e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr h, ref PE32 e);
    public static List<int> Descendants() {
        var parent = new Dictionary<int, int>();
        var snap = CreateToolhelp32Snapshot(2, 0);
        try {
            var e = new PE32 { dwSize = (uint)Marshal.SizeOf<PE32>() };
            if (Process32FirstW(snap, ref e)) do { parent[(int)e.th32ProcessID] = (int)e.th32ParentProcessID; } while (Process32NextW(snap, ref e));
        } finally { CloseHandle(snap); }
        int me = Environment.ProcessId; var o = new List<int>();
        foreach (var (pid, _) in parent) {
            int cur = pid; for (int d = 0; d < 8 && parent.TryGetValue(cur, out var pp); d++) { if (pp == me) { o.Add(pid); break; } if (pp == cur) break; cur = pp; }
        }
        return o;
    }

    public static void CaptureShield(IntPtr hwnd, bool on) {
        // WDA_MONITOR: screenshots, screen recorders and streams (Bedrock's own recorder too) get a black box where
        // Bedrock is, so it's obvious something private was there rather than silently missing
        bool ok = SetWindowDisplayAffinity(hwnd, on ? 1u : 0u);
        Status["captureShield"] = on && ok;
    }

    public static void LockFolder(string dir) {
        try {
            var di = new DirectoryInfo(dir);
            var acl = new DirectorySecurity();
            acl.SetAccessRuleProtection(true, false);
            var me = WindowsIdentity.GetCurrent().User;
            var fl = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            acl.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.FullControl, fl, PropagationFlags.None, AccessControlType.Allow));
            acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, fl, PropagationFlags.None, AccessControlType.Allow));
            di.SetAccessControl(acl);
            Status["folderLocked"] = true;
        } catch { Status["folderLocked"] = false; }
    }

    // ---- WebView2 debug back doors: a policy or environment variable can add --remote-debugging-port to every
    // WebView2 app, which lets any local program attach and read the page (your decrypted notes). Bedrock checks
    // for it before anything is decrypted.
    const string PolicyKey = @"Software\Policies\Microsoft\Edge\WebView2\AdditionalBrowserArguments";
    static readonly string[] EnvKeys = { "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", "WEBVIEW2_BROWSER_EXECUTABLE_FOLDER", "WEBVIEW2_USER_DATA_FOLDER", "WEBVIEW2_RELEASE_CHANNEL_PREFERENCE" };
    static bool Debuggy(string a) => a != null && (a.Contains("remote-debugging", StringComparison.OrdinalIgnoreCase) || a.Contains("remote-allow-origins", StringComparison.OrdinalIgnoreCase) || a.Contains("--enable-logging", StringComparison.OrdinalIgnoreCase));

    /// clears WebView2 overrides from Bedrock's own environment (inherited from whatever launched it)
    public static void ScrubEnvironment() { foreach (var k in EnvKeys) Environment.SetEnvironmentVariable(k, null); }

    public sealed record Exposure(bool Exposed, string Hive, string Args, bool HasOverride);
    public static Exposure DebugExposure() {
        var exe = Path.GetFileName(Environment.ProcessPath ?? "Bedrock.exe");
        foreach (var (hive, root) in new[] { ("HKLM", Microsoft.Win32.Registry.LocalMachine), ("HKCU", Microsoft.Win32.Registry.CurrentUser) }) {
            using var k = root.OpenSubKey(PolicyKey);
            if (k == null) continue;
            var mine = k.GetValue(exe) as string; var all = k.GetValue("*") as string;
            var eff = mine ?? all;
            if (Debuggy(eff)) return new Exposure(true, hive, eff, mine != null);
            if (mine != null || all != null) return new Exposure(false, hive, eff, mine != null);
        }
        return new Exposure(false, null, null, false);
    }
    /// one UAC prompt: give Bedrock its own (harmless) entry, which takes the place of the "*" entry for Bedrock only
    public static bool WriteOverride(string hive) {
        var exe = Path.GetFileName(Environment.ProcessPath ?? "Bedrock.exe");
        return RegAdmin($"add \"{hive}\\{PolicyKey}\" /v \"{exe}\" /t REG_SZ /d \"--disable-background-networking\" /f");
    }
    public static bool RemoveGlobal(string hive) => RegAdmin($"delete \"{hive}\\{PolicyKey}\" /v \"*\" /f");
    static bool RegAdmin(string args) {
        try {
            var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("reg.exe", args) { UseShellExecute = true, Verb = "runas", WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden });
            p.WaitForExit(60000); return p.ExitCode == 0;
        } catch { return false; } // declined the UAC prompt
    }

    public static JsonObject Report() {
        bool remote = false;
        try { CheckRemoteDebuggerPresent(GetCurrentProcess(), ref remote); } catch { }
        var r = (JsonObject)Status.DeepClone();
        r["debugger"] = IsDebuggerPresent() || remote;
        var x = DebugExposure();
        r["debugPort"] = x.Exposed; r["debugPolicy"] = x.Args != null && !x.HasOverride && x.Args.Length > 0 ? x.Args : null;
        r["platform"] = "windows";
        return r;
    }
}
