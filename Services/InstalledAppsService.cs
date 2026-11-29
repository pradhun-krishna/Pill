using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;
using Windows.Management.Deployment;

namespace NotchWin.Services;

public sealed record InstalledAppEntry(string DisplayName, string ProcessName, string Source);

/// <summary>
/// Discovers installed Windows desktop apps (Start Menu shortcuts, Registry App Paths,
/// Microsoft Store / MSIX packages) and currently running apps for instant search dropdowns.
/// </summary>
public static class InstalledAppsService
{
    private static List<InstalledAppEntry>? _cached;
    private static readonly object _lock = new();

    private static readonly string[] NoiseWords =
    {
        "uninstall", "uninstaller", "setup", "install", "readme", "release notes",
        "documentation", "manual", "license", "changelog", "troubleshoot", "repair", "modify"
    };

    private static readonly HashSet<string> SkipProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Pill", "NotchWin", "explorer", "cmd", "powershell", "pwsh", "conhost",
        "msiexec", "rundll32", "regedit", "taskmgr", "ApplicationFrameHost"
    };

    public static async Task<IReadOnlyList<InstalledAppEntry>> GetInstalledAppsAsync()
    {
        lock (_lock)
        {
            if (_cached != null) return MergeWithRunning(_cached);
        }

        var discovered = await Task.Run(ScanInstalledApps);
        lock (_lock)
        {
            _cached ??= discovered;
            return MergeWithRunning(_cached);
        }
    }

    public static IReadOnlyList<InstalledAppEntry> Filter(IReadOnlyList<InstalledAppEntry> all, string? query, int maxResults = 30)
    {
        if (string.IsNullOrWhiteSpace(query))
            return all.Take(maxResults).ToList();

        string q = query.Trim();
        return all
            .Where(a => a.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        a.ProcessName.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(a => a.DisplayName.StartsWith(q, StringComparison.OrdinalIgnoreCase) ||
                                    a.ProcessName.StartsWith(q, StringComparison.OrdinalIgnoreCase))
            .ThenBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Take(maxResults)
            .ToList();
    }

    private static List<InstalledAppEntry> MergeWithRunning(List<InstalledAppEntry> baseList)
    {
        var map = new Dictionary<string, InstalledAppEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in baseList)
            map.TryAdd(item.ProcessName, item);

        foreach (var proc in FocusBlockerService.GetRunningAppNames())
        {
            if (!SkipProcesses.Contains(proc) && !map.ContainsKey(proc))
                map[proc] = new InstalledAppEntry(proc, proc, "Running");
        }

        return map.Values
            .OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<InstalledAppEntry> ScanInstalledApps()
    {
        var map = new Dictionary<string, InstalledAppEntry>(StringComparer.OrdinalIgnoreCase);

        void Add(string display, string proc, string source)
        {
            string cleanProc = FocusBlockerService.NormalizeAppName(proc);
            string cleanDisplay = display.Trim();
            if (string.IsNullOrWhiteSpace(cleanProc) || string.IsNullOrWhiteSpace(cleanDisplay)) return;
            if (SkipProcesses.Contains(cleanProc)) return;
            if (NoiseWords.Any(w => cleanDisplay.Contains(w, StringComparison.OrdinalIgnoreCase))) return;

            if (!map.TryGetValue(cleanProc, out var existing) ||
                (existing.Source != "App" && source == "App"))
            {
                map[cleanProc] = new InstalledAppEntry(cleanDisplay, cleanProc, source);
            }
        }

        // 1. Start Menu shortcuts (.lnk)
        string[] startDirs =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs")
        };

        foreach (var dir in startDirs)
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                foreach (var lnk in Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories))
                {
                    if (TryResolveShortcut(lnk, out string? targetPath, out string? args) && !string.IsNullOrEmpty(targetPath))
                    {
                        if (!targetPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;

                        string display = Path.GetFileNameWithoutExtension(lnk);
                        string proc = Path.GetFileNameWithoutExtension(targetPath);

                        // Handle Electron / Squirrel Update.exe --processStart Foo.exe shortcuts (Discord, Slack, Postman, etc.)
                        if (proc.Equals("Update", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(args))
                        {
                            var m = Regex.Match(args, @"--processStart(?:Wait)?\s+[""']?([^""'\s]+\.exe)[""']?", RegexOptions.IgnoreCase);
                            if (m.Success)
                                proc = Path.GetFileNameWithoutExtension(m.Groups[1].Value);
                        }

                        Add(display, proc, "App");
                    }
                }
            }
            catch { }
        }

        // 2. Microsoft Store / MSIX Apps (WhatsApp, Spotify, Calculator, Netflix, etc.)
        try
        {
            var pm = new PackageManager();
            foreach (var pkg in pm.FindPackagesForUser(""))
            {
                if (pkg.IsFramework || pkg.IsResourcePackage) continue;
                string? installPath = null;
                try { installPath = pkg.InstalledPath; } catch { }
                if (string.IsNullOrEmpty(installPath)) continue;

                string manifestPath = Path.Combine(installPath, "AppxManifest.xml");
                if (!File.Exists(manifestPath)) continue;

                try
                {
                    var doc = XDocument.Load(manifestPath);
                    var apps = doc.Descendants().Where(e => e.Name.LocalName == "Application");
                    foreach (var app in apps)
                    {
                        string? exe = app.Attribute("Executable")?.Value;
                        if (string.IsNullOrWhiteSpace(exe) || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            continue;

                        string? veDisplay = app.Elements()
                            .FirstOrDefault(e => e.Name.LocalName == "VisualElements")
                            ?.Attribute("DisplayName")?.Value;

                        string display = !string.IsNullOrWhiteSpace(veDisplay) && !veDisplay.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)
                            ? veDisplay
                            : (!string.IsNullOrWhiteSpace(pkg.DisplayName) && !pkg.DisplayName.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)
                                ? pkg.DisplayName
                                : Path.GetFileNameWithoutExtension(exe));

                        string proc = Path.GetFileNameWithoutExtension(exe);
                        Add(display, proc, "Store");
                    }
                }
                catch { }
            }
        }
        catch { }

        // 3. Registry App Paths
        ScanAppPathsKey(Registry.LocalMachine, Add);
        ScanAppPathsKey(Registry.CurrentUser, Add);

        return map.Values.OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void ScanAppPathsKey(RegistryKey root, Action<string, string, string> add)
    {
        try
        {
            using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths");
            if (key == null) return;
            foreach (var subName in key.GetSubKeyNames())
            {
                if (!subName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                using var sub = key.OpenSubKey(subName);
                string? val = sub?.GetValue(null) as string;
                if (string.IsNullOrWhiteSpace(val)) continue;
                val = val.Trim().Trim('"');
                if (File.Exists(val))
                {
                    string proc = Path.GetFileNameWithoutExtension(val);
                    add(proc, proc, "Installed");
                }
            }
        }
        catch { }
    }

    private static bool TryResolveShortcut(string lnkPath, out string? targetPath, out string? arguments)
    {
        targetPath = null;
        arguments = null;
        try
        {
            var link = (IShellLinkW)new ShellLink();
            ((IPersistFile)link).Load(lnkPath, 0);

            var pathBuf = new StringBuilder(260);
            link.GetPath(pathBuf, pathBuf.Capacity, IntPtr.Zero, 0);
            targetPath = Environment.ExpandEnvironmentVariables(pathBuf.ToString());

            var argsBuf = new StringBuilder(512);
            link.GetArguments(argsBuf, argsBuf.Capacity);
            arguments = argsBuf.ToString();
            return !string.IsNullOrWhiteSpace(targetPath);
        }
        catch
        {
            return false;
        }
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, int fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(IntPtr hwnd, int fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }
}