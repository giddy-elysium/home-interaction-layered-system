namespace PCHealth.Core.Cleanup;

/// <summary>Who runs a category: the app itself (your own files) or the elevated helper (system folders).</summary>
public enum CleanupScope
{
    User,
    Machine,
}

/// <summary>How a category finds what to remove.</summary>
public enum CleanupKind
{
    /// <summary>Files under fixed folders, matched by <see cref="CleanupRule"/>s.</summary>
    Files,
    RecycleBin,
    DeliveryOptimization,
    WindowsUpdateComponents,
    WindowsOld,
}

/// <summary>Files under <paramref name="Root"/> matching <paramref name="Pattern"/>, at least <paramref name="MinAgeHours"/> old.</summary>
public sealed record CleanupRule(string Root, string Pattern = "*", bool Recursive = true, int MinAgeHours = 0);

public sealed record CleanupCategory(
    string Id,
    string Name,
    string Description,
    CleanupScope Scope,
    CleanupKind Kind,
    bool DefaultSelected,
    IReadOnlyList<CleanupRule> Rules,
    string? Warning = null,
    /// <summary>System-level change: a restore point is created first.</summary>
    bool NeedsRestorePoint = false);

/// <summary>The folders the catalog resolves against. Separate so tests can use fake paths.</summary>
public sealed record KnownPaths(
    string UserProfile,
    string LocalAppData,
    string Temp,
    string Windows,
    string ProgramData,
    string SystemDrive)
{
    public static KnownPaths Current => new(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Path.GetTempPath().TrimEnd('\\'),
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\");
}

/// <summary>
/// Every cleanup PC Health offers. Only known-safe caches and temp locations: never
/// documents, pictures, downloads or other personal files, and never browser passwords,
/// cookies or history.
/// </summary>
public static class CleanupCatalog
{
    public const string UserTemp = "user-temp";
    public const string RecycleBin = "recycle-bin";
    public const string EdgeCache = "edge-cache";
    public const string ChromeCache = "chrome-cache";
    public const string FirefoxCache = "firefox-cache";
    public const string Thumbnails = "thumbnails";
    public const string UserCrashDumps = "user-crash-dumps";
    public const string UserErrorReports = "user-error-reports";
    public const string WindowsTemp = "windows-temp";
    public const string SystemCrashDumps = "system-crash-dumps";
    public const string SystemErrorReports = "system-error-reports";
    public const string DeliveryOptimization = "delivery-optimization";
    public const string WindowsUpdate = "windows-update";
    public const string WindowsOld = "windows-old";

    /// <summary>Chromium cache folders inside each profile. Cookies, history, passwords live elsewhere and are never touched.</summary>
    public static readonly IReadOnlyList<string> ChromiumProfileCacheFolders =
        ["Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache"];

    /// <summary>Chromium cache folders directly under "User Data".</summary>
    public static readonly IReadOnlyList<string> ChromiumSharedCacheFolders = ["GrShaderCache", "ShaderCache", "GraphiteDawnCache"];

    public static IReadOnlyList<CleanupCategory> All(KnownPaths p)
    {
        string edge = Path.Combine(p.LocalAppData, "Microsoft", "Edge", "User Data");
        string chrome = Path.Combine(p.LocalAppData, "Google", "Chrome", "User Data");
        string userWer = Path.Combine(p.LocalAppData, "Microsoft", "Windows", "WER");
        string machineWer = Path.Combine(p.ProgramData, "Microsoft", "Windows", "WER");

        return
        [
            new(UserTemp, "Your temporary files",
                "Leftovers that apps put in your temp folder and didn't clean up. Files from the last 24 hours are kept in case an installer is still using them.",
                CleanupScope.User, CleanupKind.Files, true,
                [new(p.Temp, MinAgeHours: 24)]),

            new(RecycleBin, "Recycle Bin (all drives)",
                "Files you've already deleted. Emptying the Recycle Bin removes them for good.",
                CleanupScope.User, CleanupKind.RecycleBin, false, [],
                Warning: "You can't get these files back afterwards. Check the Recycle Bin first if you're not sure."),

            new(EdgeCache, "Microsoft Edge cache",
                "Copies of web pages and images Edge keeps to load sites faster. Edge rebuilds it as you browse. Passwords, cookies, and history are not touched.",
                CleanupScope.User, CleanupKind.Files, true, ChromiumRules(edge)),

            new(ChromeCache, "Google Chrome cache",
                "Copies of web pages and images Chrome keeps to load sites faster. Chrome rebuilds it as you browse. Passwords, cookies, and history are not touched.",
                CleanupScope.User, CleanupKind.Files, true, ChromiumRules(chrome)),

            new(FirefoxCache, "Firefox cache",
                "Copies of web pages and images Firefox keeps to load sites faster. Passwords, cookies, and history are not touched.",
                CleanupScope.User, CleanupKind.Files, true,
                []),

            new(Thumbnails, "Thumbnail cache",
                "Small preview pictures File Explorer saves. Windows recreates them when you open a folder. Files Explorer is using right now are skipped.",
                CleanupScope.User, CleanupKind.Files, true,
                [new(Path.Combine(p.LocalAppData, "Microsoft", "Windows", "Explorer"), "thumbcache_*.db", Recursive: false)]),

            new(UserCrashDumps, "App crash dumps",
                "Memory snapshots saved when an app crashed. Only useful to developers debugging that crash.",
                CleanupScope.User, CleanupKind.Files, true,
                [new(Path.Combine(p.LocalAppData, "CrashDumps"), "*.dmp")]),

            new(UserErrorReports, "Your old error reports",
                "Problem reports Windows collected about crashing apps. Already sent or no longer needed.",
                CleanupScope.User, CleanupKind.Files, true,
                [new(Path.Combine(userWer, "ReportArchive")), new(Path.Combine(userWer, "ReportQueue"))]),

            new(WindowsTemp, "Windows temporary files",
                "Leftovers in Windows' own temp folder from updates and installers. Files from the last 24 hours are kept.",
                CleanupScope.Machine, CleanupKind.Files, true,
                [new(Path.Combine(p.Windows, "Temp"), MinAgeHours: 24)]),

            new(SystemCrashDumps, "System crash dumps",
                "Memory snapshots Windows saved after blue screens or driver hiccups. They can be several GB each. Only needed if you're investigating a crash with support.",
                CleanupScope.Machine, CleanupKind.Files, true,
                [
                    new(Path.Combine(p.Windows, "Minidump"), "*.dmp"),
                    new(p.Windows, "MEMORY.DMP", Recursive: false),
                    new(Path.Combine(p.Windows, "LiveKernelReports"), "*.dmp"),
                ]),

            new(SystemErrorReports, "System error reports",
                "Problem reports Windows collected for all users. Already sent or no longer needed.",
                CleanupScope.Machine, CleanupKind.Files, true,
                [new(Path.Combine(machineWer, "ReportArchive")), new(Path.Combine(machineWer, "ReportQueue"))]),

            new(DeliveryOptimization, "Delivery Optimization cache",
                "Update pieces Windows kept to share with other PCs. Safe to clear; Windows downloads what it needs again.",
                CleanupScope.Machine, CleanupKind.DeliveryOptimization, true, []),

            new(WindowsUpdate, "Old Windows Update files",
                "Superseded versions of system components left behind by updates (DISM StartComponentCleanup). Takes a few minutes. Afterwards, already-installed updates can't be uninstalled.",
                CleanupScope.Machine, CleanupKind.WindowsUpdateComponents, false, [],
                Warning: "After this, you can't uninstall updates that are already installed.",
                NeedsRestorePoint: true),

            new(WindowsOld, "Previous Windows installation (Windows.old)",
                "A copy of your old Windows kept after a major upgrade, so you can go back. Windows removes it automatically after about 10 days.",
                CleanupScope.Machine, CleanupKind.WindowsOld, false, [],
                Warning: "Removing it means you can no longer go back to the previous version of Windows.",
                NeedsRestorePoint: true),
        ];
    }

    private static IReadOnlyList<CleanupRule> ChromiumRules(string userData) =>
        [.. ChromiumSharedCacheFolders.Select(f => new CleanupRule(Path.Combine(userData, f)))];

    /// <summary>
    /// Chromium keeps one folder per profile ("Default", "Profile 1", …). The per-profile cache
    /// folders are only known once profiles are listed, so this expands them.
    /// </summary>
    public static IEnumerable<CleanupRule> ExpandChromiumProfiles(string userData, IEnumerable<string> profileDirectories) =>
        profileDirectories.SelectMany(profile =>
            ChromiumProfileCacheFolders.Select(f => new CleanupRule(Path.Combine(userData, Path.GetFileName(profile), f))));

    /// <summary>Firefox keeps its disk cache in "cache2" inside each local profile folder.</summary>
    public static IEnumerable<CleanupRule> ExpandFirefoxProfiles(IEnumerable<string> profileDirectories) =>
        profileDirectories.Select(profile => new CleanupRule(Path.Combine(profile, "cache2")));

    /// <summary>Where each browser keeps its profiles, so the per-profile cache rules can be expanded.</summary>
    public static string? BrowserProfileRoot(string categoryId, KnownPaths p) => categoryId switch
    {
        EdgeCache => Path.Combine(p.LocalAppData, "Microsoft", "Edge", "User Data"),
        ChromeCache => Path.Combine(p.LocalAppData, "Google", "Chrome", "User Data"),
        FirefoxCache => Path.Combine(p.LocalAppData, "Mozilla", "Firefox", "Profiles"),
        _ => null,
    };

    public static bool IsChromiumProfileName(string name) =>
        name == "Default" || name == "Guest Profile" || name.StartsWith("Profile ", StringComparison.Ordinal);
}
