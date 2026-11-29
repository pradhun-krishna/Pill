using System.IO;
using System.Text.Json;

namespace NotchWin.Core;

public enum NotchShape
{
    Notch,
    Island
}

public enum NotchTheme
{
    LiquidGlass,
    AlbumSync,
    Obsidian,
    Graphite,
    Midnight,
    CandyRose,
    Frost,
    Sweetheart,
    Cyberpunk,
    EmeraldAurora,
    SunsetMirage
}

public enum RestingFace
{
    ClockWeather,
    ClockOnly,
    ClockDate,
    SystemStats,
    Battery,
    Minimal
}

public enum FullscreenHideMode
{
    NeverHide,
    AlwaysHide,
    HideExceptSelected,
    HideOnlySelected
}

public sealed class AppSettings
{
    public NotchShape Shape { get; set; } = NotchShape.Notch;
    public NotchTheme Theme { get; set; } = NotchTheme.LiquidGlass;
    public RestingFace RestingFace { get; set; } = RestingFace.ClockWeather;
    public double ExpandedCornerRadius { get; set; } = 26;
    public double IslandTopMargin { get; set; } = 8;
    public double SlimBarHeight { get; set; } = 5;
    public int HoverDelayMs { get; set; } = 60;
    public int MonitorIndex { get; set; } = 0;

    public bool SlimOnFullscreenOrMaximized { get; set; } = true;
    public bool GameStripOnFullscreen { get; set; } = false;
    public FullscreenHideMode FullscreenHideMode { get; set; } = FullscreenHideMode.NeverHide;
    public List<string> FullscreenAppExceptions { get; set; } = new();

    public bool FocusBlockEnabled { get; set; } = true;
    public bool FocusCloseBlockedApps { get; set; } = false;
    public List<string> FocusBlockedApps { get; set; } = new();
    public List<string> FocusBlockedSites { get; set; } = new();

    public bool ShowVolumeHud { get; set; } = true;
    public bool ShowDeviceHuds { get; set; } = true;
    public bool ShowLockKeyHuds { get; set; } = true;
    public bool ShowTrackChangeHud { get; set; } = true;
    public bool ShowClipboardHud { get; set; } = true;
    public bool ShowNotchOutline { get; set; } = true;
    public bool ShowAlbumGlow { get; set; } = true;
    public bool ShowPrivacyDots { get; set; } = true;
    public bool LaunchOnStartup { get; set; } = true;
    public bool HasCompletedOnboarding { get; set; } = false;

    private static readonly string ConfigDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pill");
    private static readonly string ConfigPath = Path.Combine(ConfigDir, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
                loaded.FullscreenAppExceptions ??= new();
                loaded.FocusBlockedApps ??= new();
                loaded.FocusBlockedSites ??= new();
                return loaded;
            }
        }
        catch { }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(ConfigDir);
            var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(ConfigPath, json);
        }
        catch { }
    }
}
