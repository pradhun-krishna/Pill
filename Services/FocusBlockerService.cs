using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Threading;
using NotchWin.Core;

namespace NotchWin.Services;

/// <summary>
/// Enforces Focus Mode app and website blocking while a Focus session is active.
/// Consumes 0% CPU when Focus Mode is inactive. Uses Win32 process inspection +
/// shallow UI Automation URL bar inspection (zero admin rights or hosts edits needed).
/// </summary>
public sealed class FocusBlockerService : IDisposable
{
    private readonly AppSettings _settings;
    private readonly IntPtr _selfHwnd;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<string, DateTime> _toastCooldown = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(IntPtr Hwnd, string Domain), DateTime> _tabCloseCooldown = new();

    private bool _active;
    private int _siteCheckInFlight;

    public event Action<bool, string>? BlockedTriggered; // (isSite, nameOrDomain)

    private static readonly HashSet<string> BrowserProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "brave", "firefox", "opera", "opera_gx",
        "vivaldi", "arc", "zen", "waterfox", "librewolf", "thorium"
    };

    private static readonly HashSet<string> ProtectedSystemProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "SearchHost", "StartMenuExperienceHost", "ShellExperienceHost",
        "LockApp", "Taskmgr", "SystemSettings", "Pill", "NotchWin"
    };

    public FocusBlockerService(AppSettings settings, IntPtr selfHwnd, Dispatcher dispatcher)
    {
        _settings = settings;
        _selfHwnd = selfHwnd;
        _dispatcher = dispatcher;
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(650)
        };
        _timer.Tick += (_, _) => EvaluateNow();
    }

    public void SetActive(bool focusRunning)
    {
        bool shouldRun = focusRunning && _settings.FocusBlockEnabled;
        if (shouldRun == _active) return;
        _active = shouldRun;

        if (_active)
        {
            ScanAndEnforceOpenApps();
            EvaluateNow();
            _timer.Start();
        }
        else
        {
            _timer.Stop();
        }
    }

    public void RefreshState(bool focusRunning)
    {
        bool shouldRun = focusRunning && _settings.FocusBlockEnabled;
        if (!shouldRun)
        {
            SetActive(false);
            return;
        }
        if (!_active) SetActive(true);
        else
        {
            ScanAndEnforceOpenApps();
            EvaluateNow();
        }
    }

    public void EvaluateNow()
    {
        if (!_active || !_settings.FocusBlockEnabled) return;

        IntPtr hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero || hwnd == _selfHwnd) return;
        if (NativeMethods.IsIconic(hwnd)) return;

        string? procName = ResolveEffectiveProcessName(hwnd);
        if (string.IsNullOrEmpty(procName) || ProtectedSystemProcesses.Contains(procName)) return;

        string title = GetWindowTitle(hwnd);

        // 1. Check blocked apps
        if (_settings.FocusBlockedApps.Count > 0 && IsBlockedApp(procName, title, out string matchedName))
        {
            EnforceBlockedApp(hwnd, matchedName);
            return;
        }

        // 2. Check blocked websites if foreground window is a browser
        if (_settings.FocusBlockedSites.Count > 0 && BrowserProcesses.Contains(procName))
        {
            ScheduleBrowserSiteCheck(hwnd, procName);
        }
    }

    private void ScanAndEnforceOpenApps()
    {
        if (_settings.FocusBlockedApps.Count == 0) return;
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (hwnd == _selfHwnd || !NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd))
                return true;

            string? procName = ResolveEffectiveProcessName(hwnd);
            if (!string.IsNullOrEmpty(procName) && !ProtectedSystemProcesses.Contains(procName))
            {
                string title = GetWindowTitle(hwnd);
                if (IsBlockedApp(procName, title, out string matchedName))
                    EnforceBlockedApp(hwnd, matchedName, silentToast: false);
            }
            return true;
        }, IntPtr.Zero);
    }

    private void EnforceBlockedApp(IntPtr hwnd, string procName, bool silentToast = false)
    {
        NativeMethods.ShowWindowAsync(hwnd, NativeMethods.SW_MINIMIZE);
        NativeMethods.PostMessage(hwnd, NativeMethods.WM_SYSCOMMAND, NativeMethods.SC_MINIMIZE, 0);

        if (_settings.FocusCloseBlockedApps)
        {
            NativeMethods.PostMessage(hwnd, NativeMethods.WM_CLOSE, 0, 0);
            try
            {
                NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid != 0)
                {
                    using var proc = Process.GetProcessById((int)pid);
                    if (!string.Equals(proc.ProcessName, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
                        proc.CloseMainWindow();
                }
            }
            catch { }
        }

        if (!silentToast) RaiseThrottledToast(false, procName);
    }

    private void ScheduleBrowserSiteCheck(IntPtr hwnd, string procName)
    {
        if (Interlocked.CompareExchange(ref _siteCheckInFlight, 1, 0) != 0) return;

        var blockedSnapshot = _settings.FocusBlockedSites.ToList();
        Task.Run(() =>
        {
            try
            {
                string? matchedDomain = DetectBlockedSiteInWindow(hwnd, blockedSnapshot);
                if (matchedDomain != null)
                {
                    _dispatcher.BeginInvoke(() => EnforceBlockedSite(hwnd, matchedDomain));
                }
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _siteCheckInFlight, 0);
            }
        });
    }

    private void EnforceBlockedSite(IntPtr hwnd, string domain)
    {
        if (!_active || !_settings.FocusBlockEnabled) return;
        if (NativeMethods.GetForegroundWindow() != hwnd) return;

        var key = (hwnd, domain);
        if (_tabCloseCooldown.TryGetValue(key, out var until) && DateTime.UtcNow < until) return;
        _tabCloseCooldown[key] = DateTime.UtcNow.AddMilliseconds(1500);

        SendCtrlW();
        RaiseThrottledToast(true, domain);
    }

    private void RaiseThrottledToast(bool isSite, string target)
    {
        string key = $"{(isSite ? "site" : "app")}:{target}";
        if (_toastCooldown.TryGetValue(key, out var until) && DateTime.UtcNow < until) return;
        _toastCooldown[key] = DateTime.UtcNow.AddSeconds(2.5);
        BlockedTriggered?.Invoke(isSite, target);
    }

    private bool IsBlockedApp(string procName, string windowTitle, out string matchedName)
    {
        matchedName = procName;
        string norm = NormalizeAppName(procName);
        bool isUwpHost = string.Equals(norm, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase);

        foreach (var entry in _settings.FocusBlockedApps)
        {
            string normEntry = NormalizeAppName(entry);
            if (string.IsNullOrEmpty(normEntry)) continue;

            if (!isUwpHost)
            {
                if (string.Equals(norm, normEntry, StringComparison.OrdinalIgnoreCase) ||
                    norm.StartsWith(normEntry + ".", StringComparison.OrdinalIgnoreCase) ||
                    normEntry.StartsWith(norm + ".", StringComparison.OrdinalIgnoreCase))
                {
                    matchedName = norm;
                    return true;
                }
            }
            else if (!string.IsNullOrWhiteSpace(windowTitle))
            {
                if (string.Equals(windowTitle.Trim(), normEntry, StringComparison.OrdinalIgnoreCase) ||
                    windowTitle.Contains(" - " + normEntry, StringComparison.OrdinalIgnoreCase) ||
                    windowTitle.StartsWith(normEntry + " ", StringComparison.OrdinalIgnoreCase))
                {
                    matchedName = normEntry;
                    return true;
                }
            }
        }
        return false;
    }

    private static string? DetectBlockedSiteInWindow(IntPtr hwnd, List<string> blockedSites)
    {
        string? url = TryReadAddressBarUrl(hwnd);
        if (!string.IsNullOrWhiteSpace(url))
        {
            string? host = ExtractHost(url);
            if (!string.IsNullOrEmpty(host))
            {
                foreach (var site in blockedSites)
                {
                    string domain = NormalizeDomain(site);
                    if (string.IsNullOrEmpty(domain)) continue;
                    if (host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
                        host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase))
                    {
                        return domain;
                    }
                }
            }
            return null;
        }

        // Fallback if UIA cannot read the address bar (e.g., localized browser or non-standard chrome):
        string title = GetWindowTitle(hwnd);
        if (string.IsNullOrWhiteSpace(title)) return null;

        foreach (var site in blockedSites)
        {
            string domain = NormalizeDomain(site);
            if (string.IsNullOrEmpty(domain)) continue;
            string brand = DomainToBrandKeyword(domain);
            if (TitleMatchesSite(title, domain, brand))
                return domain;
        }

        return null;
    }

    private static string? TryReadAddressBarUrl(IntPtr hwnd)
    {
        try
        {
            var root = AutomationElement.FromHandle(hwnd);
            if (root == null) return null;

            var walker = TreeWalker.ControlViewWalker;
            return FindAddressBarUrlRecursive(root, walker, 0);
        }
        catch
        {
            return null;
        }
    }

    private static string? FindAddressBarUrlRecursive(AutomationElement node, TreeWalker walker, int depth)
    {
        if (depth > 7) return null;

        ControlType? type = null;
        try { type = node.Current.ControlType; }
        catch { return null; }

        // Never descend into web page DOM content
        if (type == ControlType.Document) return null;

        if (type == ControlType.Edit)
        {
            try
            {
                string name = node.Current.Name ?? "";
                string aid = node.Current.AutomationId ?? "";
                if (aid.Contains("urlbar", StringComparison.OrdinalIgnoreCase) ||
                    aid.Contains("omnibox", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("address", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("search or enter", StringComparison.OrdinalIgnoreCase))
                {
                    if (node.TryGetCurrentPattern(ValuePattern.Pattern, out object? pat) && pat is ValuePattern vp)
                    {
                        string val = vp.Current.Value ?? "";
                        if (!string.IsNullOrWhiteSpace(val)) return val;
                    }
                }

                // Generic edit in top toolbar holding a URL-like value
                if (node.TryGetCurrentPattern(ValuePattern.Pattern, out object? gpat) && gpat is ValuePattern gvp)
                {
                    string val = gvp.Current.Value ?? "";
                    if (LooksLikeUrl(val)) return val;
                }
            }
            catch { }
        }

        AutomationElement? child;
        try { child = walker.GetFirstChild(node); }
        catch { return null; }

        int siblings = 0;
        while (child != null && siblings++ < 28)
        {
            string? found = FindAddressBarUrlRecursive(child, walker, depth + 1);
            if (!string.IsNullOrEmpty(found)) return found;
            try { child = walker.GetNextSibling(child); }
            catch { break; }
        }
        return null;
    }

    private static bool LooksLikeUrl(string val)
    {
        string s = val.Trim();
        if (s.Length < 4 || s.Contains(' ')) return false;
        return s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
               s.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
               (s.Contains('.') && !s.StartsWith('.'));
    }

    private static string? ExtractHost(string rawUrl)
    {
        string s = rawUrl.Trim();
        if (string.IsNullOrEmpty(s) || s.Contains(' ')) return null;
        if (!s.Contains("://", StringComparison.Ordinal)) s = "https://" + s;
        if (Uri.TryCreate(s, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
            return uri.Host.TrimStart('w', '.').Length > 0 && uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
                ? uri.Host[4..]
                : uri.Host;
        return null;
    }

    private static bool TitleMatchesSite(string title, string domain, string brand)
    {
        if (title.Contains(domain, StringComparison.OrdinalIgnoreCase)) return true;
        if (domain.Equals("x.com", StringComparison.OrdinalIgnoreCase) || domain.Equals("twitter.com", StringComparison.OrdinalIgnoreCase))
            return title.Contains(" / X", StringComparison.Ordinal) || title.StartsWith("X ", StringComparison.Ordinal) || title.Contains("Twitter", StringComparison.OrdinalIgnoreCase);
        if (brand.Length < 3) return false;

        return title.Equals(brand, StringComparison.OrdinalIgnoreCase) ||
               title.StartsWith(brand + " ", StringComparison.OrdinalIgnoreCase) ||
               title.Contains(" - " + brand, StringComparison.OrdinalIgnoreCase) ||
               title.Contains(brand + " - ", StringComparison.OrdinalIgnoreCase) ||
               title.Contains(" | " + brand, StringComparison.OrdinalIgnoreCase);
    }

    private static string DomainToBrandKeyword(string domain)
    {
        int dot = domain.IndexOf('.');
        return dot > 0 ? domain[..dot] : domain;
    }

    public static string NormalizeDomain(string raw)
    {
        string s = raw.Trim().ToLowerInvariant();
        if (s.StartsWith("http://")) s = s[7..];
        else if (s.StartsWith("https://")) s = s[8..];
        if (s.StartsWith("www.")) s = s[4..];
        int slash = s.IndexOfAny(new[] { '/', '?', '#' });
        if (slash >= 0) s = s[..slash];
        int colon = s.IndexOf(':');
        if (colon >= 0) s = s[..colon];
        return s.Trim();
    }

    public static string NormalizeAppName(string raw)
    {
        string s = raw.Trim();
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            s = s[..^4];
        return s;
    }

    private static void SendCtrlW()
    {
        var inputs = new NativeMethods.INPUT[4];
        inputs[0] = MakeKeyInput(NativeMethods.VK_CONTROL, keyUp: false);
        inputs[1] = MakeKeyInput(NativeMethods.VK_W, keyUp: false);
        inputs[2] = MakeKeyInput(NativeMethods.VK_W, keyUp: true);
        inputs[3] = MakeKeyInput(NativeMethods.VK_CONTROL, keyUp: true);
        NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
    }

    private static NativeMethods.INPUT MakeKeyInput(ushort vk, bool keyUp) => new()
    {
        type = NativeMethods.INPUT_KEYBOARD,
        U = new NativeMethods.InputUnion
        {
            ki = new NativeMethods.KEYBDINPUT
            {
                wVk = vk,
                dwFlags = keyUp ? NativeMethods.KEYEVENTF_KEYUP : 0
            }
        }
    };

    public static string? ResolveEffectiveProcessName(IntPtr hwnd)
    {
        string? outer = TryGetProcessName(hwnd);
        if (!string.Equals(outer, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
            return outer;

        NativeMethods.GetWindowThreadProcessId(hwnd, out uint outerPid);
        string? innerProc = null;
        NativeMethods.EnumChildWindows(hwnd, (child, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(child, out uint childPid);
            if (childPid != 0 && childPid != outerPid)
            {
                string? name = TryGetProcessName(child);
                if (!string.IsNullOrEmpty(name) &&
                    !string.Equals(name, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
                {
                    innerProc = name;
                    return false;
                }
            }
            return true;
        }, IntPtr.Zero);

        return innerProc ?? outer;
    }

    private static string? TryGetProcessName(IntPtr hwnd)
    {
        try
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return null;
            using var proc = Process.GetProcessById((int)pid);
            return proc.ProcessName;
        }
        catch { return null; }
    }

    private static string GetWindowTitle(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    /// <summary>
    /// Returns distinct process names of currently visible windowed applications for quick selection in Settings.
    /// </summary>
    public static List<string> GetRunningAppNames()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(hwnd)) return true;
            var title = GetWindowTitle(hwnd);
            if (string.IsNullOrWhiteSpace(title)) return true;

            string? name = ResolveEffectiveProcessName(hwnd);
            if (!string.IsNullOrWhiteSpace(name) &&
                !ProtectedSystemProcesses.Contains(name) &&
                !string.Equals(name, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
                set.Add(name);
            return true;
        }, IntPtr.Zero);

        return set.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public void Dispose() => _timer.Stop();
}