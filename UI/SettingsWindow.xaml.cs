using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using NotchWin.Core;
using NotchWin.Services;

namespace NotchWin.UI;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly LauncherService _launcher;
    private readonly Action _onChanged;
    private readonly Action _onQuit;
    private readonly Action? _onTestToast;
    private bool _hydrating;
    private IReadOnlyList<InstalledAppEntry> _installedApps = Array.Empty<InstalledAppEntry>();

    public SettingsWindow(AppSettings settings, LauncherService launcher, Action onChanged, Action onQuit, Action? onTestToast = null, string initialPage = "Appearance")
    {
        // Assign fields & set _hydrating = true BEFORE InitializeComponent() so
        // Slider.Minimum coercion during XAML parsing never dereferences null!
        _hydrating = true;
        _settings = settings;
        _launcher = launcher;
        _onChanged = onChanged;
        _onQuit = onQuit;
        _onTestToast = onTestToast;

        InitializeComponent();

        SideAppearanceIco.Data = Icons.Palette;
        SideRestingIco.Data = Icons.Timer;
        SideBehaviorIco.Data = Icons.Sliders;
        SideFocusIco.Data = Icons.Shield;
        SideShortcutsIco.Data = Icons.Grid;
        SideSystemIco.Data = Icons.Settings;

        HydrateControls();
        SelectPage(initialPage);
        UpdateRamBadge();
        _ = LoadInstalledAppsAsync();
    }

    private async Task LoadInstalledAppsAsync()
    {
        _installedApps = await InstalledAppsService.GetInstalledAppsAsync();
    }

    public void NavigateToPage(string tag) => SelectPage(tag);

    private void UpdateRamBadge()
    {
        try
        {
            using var p = Process.GetCurrentProcess();
            double mb = p.WorkingSet64 / (1024.0 * 1024.0);
            RamBadgeLbl.Text = $"RAM: {mb:0.0} MB";
        }
        catch { }
    }

    private void HydrateControls()
    {
        _hydrating = true;

        RadiusSlider.Value = _settings.ExpandedCornerRadius;
        RadiusValLbl.Text = $"{(int)_settings.ExpandedCornerRadius} px";

        MarginSlider.Value = _settings.IslandTopMargin;
        MarginValLbl.Text = $"{(int)_settings.IslandTopMargin} px (Floating Island mode)";

        HoverDelaySlider.Value = _settings.HoverDelayMs;
        HoverDelayLbl.Text = _settings.HoverDelayMs == 0
            ? "0 ms (instant on touch)"
            : $"{_settings.HoverDelayMs} ms (prevents accidental tab-switch opens)";

        ChkNotchOutline.IsChecked = _settings.ShowNotchOutline;
        ChkAlbumGlow.IsChecked = _settings.ShowAlbumGlow;
        ChkPrivacyDots.IsChecked = _settings.ShowPrivacyDots;
        ChkSlim.IsChecked = _settings.SlimOnFullscreenOrMaximized;
        ChkGameStrip.IsChecked = _settings.GameStripOnFullscreen;
        ChkFocusBlock.IsChecked = _settings.FocusBlockEnabled;
        ChkFocusCloseApp.IsChecked = _settings.FocusCloseBlockedApps;
        ChkVolumeHud.IsChecked = _settings.ShowVolumeHud;
        ChkDeviceHuds.IsChecked = _settings.ShowDeviceHuds;
        ChkLockKeyHuds.IsChecked = _settings.ShowLockKeyHuds;
        ChkTrackChangeHud.IsChecked = _settings.ShowTrackChangeHud;
        ChkClipboardHud.IsChecked = _settings.ShowClipboardHud;
        ChkStartup.IsChecked = _settings.LaunchOnStartup;

        HighlightShapeCards();
        HighlightThemeSwatches();
        HighlightRestingFaces();
        HighlightFsHideModeCards();
        RebuildFsAppsSection();
        RebuildFocusBlockerSections();
        RebuildMonitors();
        RebuildAppsList();

        _hydrating = false;
    }

    private void SelectPage(string tag)
    {
        PageAppearance.Visibility = tag == "Appearance" ? Visibility.Visible : Visibility.Collapsed;
        PageResting.Visibility = tag == "Resting" ? Visibility.Visible : Visibility.Collapsed;
        PageBehavior.Visibility = tag == "Behavior" ? Visibility.Visible : Visibility.Collapsed;
        PageFocus.Visibility = tag == "Focus" ? Visibility.Visible : Visibility.Collapsed;
        PageShortcuts.Visibility = tag == "Shortcuts" ? Visibility.Visible : Visibility.Collapsed;
        PageSystem.Visibility = tag == "System" ? Visibility.Visible : Visibility.Collapsed;

        PageTitleLbl.Text = tag switch
        {
            "Appearance" => "Appearance",
            "Resting" => "Resting Face",
            "Behavior" => "Behavior & Display",
            "Focus" => "Focus Mode Blocker",
            "Shortcuts" => "Shortcuts & Apps",
            "System" => "System",
            _ => "Settings"
        };

        StyleSideBtn(NavAppearance, tag == "Appearance");
        StyleSideBtn(NavResting, tag == "Resting");
        StyleSideBtn(NavBehavior, tag == "Behavior");
        StyleSideBtn(NavFocus, tag == "Focus");
        StyleSideBtn(NavShortcuts, tag == "Shortcuts");
        StyleSideBtn(NavSystem, tag == "System");
        if (tag is "Behavior" or "Focus") RebuildRunningAppsPickers();
        UpdateRamBadge();
    }

    private static void StyleSideBtn(Button btn, bool active)
    {
        btn.Background = active ? new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF)) : Brushes.Transparent;
        btn.Foreground = active ? Brushes.White : new SolidColorBrush(Color.FromArgb(0x96, 0xFF, 0xFF, 0xFF));
    }

    private static void StyleSelectionCard(Button btn, bool active)
    {
        btn.BorderBrush = active
            ? new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF))
            : new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
        btn.Background = active
            ? new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF))
            : new SolidColorBrush(Color.FromArgb(0x0B, 0xFF, 0xFF, 0xFF));
    }

    private void HighlightShapeCards()
    {
        StyleSelectionCard(CardShapeNotch, _settings.Shape == NotchShape.Notch);
        StyleSelectionCard(CardShapeIsland, _settings.Shape == NotchShape.Island);
    }

    private void HighlightThemeSwatches()
    {
        StyleSelectionCard(SwatchAlbumSync, _settings.Theme == NotchTheme.AlbumSync);
        StyleSelectionCard(SwatchLiquid, _settings.Theme == NotchTheme.LiquidGlass);
        StyleSelectionCard(SwatchObsidian, _settings.Theme == NotchTheme.Obsidian);
        StyleSelectionCard(SwatchGraphite, _settings.Theme == NotchTheme.Graphite);
        StyleSelectionCard(SwatchMidnight, _settings.Theme == NotchTheme.Midnight);
        StyleSelectionCard(SwatchCandy, _settings.Theme == NotchTheme.CandyRose);
        StyleSelectionCard(SwatchFrost, _settings.Theme == NotchTheme.Frost);
        StyleSelectionCard(SwatchSweetheart, _settings.Theme == NotchTheme.Sweetheart);
        StyleSelectionCard(SwatchCyberpunk, _settings.Theme == NotchTheme.Cyberpunk);
        StyleSelectionCard(SwatchAurora, _settings.Theme == NotchTheme.EmeraldAurora);
        StyleSelectionCard(SwatchSunset, _settings.Theme == NotchTheme.SunsetMirage);
    }

    private void HighlightRestingFaces()
    {
        StyleSelectionCard(FaceClockWeather, _settings.RestingFace == RestingFace.ClockWeather);
        StyleSelectionCard(FaceClockOnly, _settings.RestingFace == RestingFace.ClockOnly);
        StyleSelectionCard(FaceClockDate, _settings.RestingFace == RestingFace.ClockDate);
        StyleSelectionCard(FaceSystemStats, _settings.RestingFace == RestingFace.SystemStats);
        StyleSelectionCard(FaceBattery, _settings.RestingFace == RestingFace.Battery);
        StyleSelectionCard(FaceMinimal, _settings.RestingFace == RestingFace.Minimal);
    }

    private void RebuildMonitors()
    {
        MonitorListStack.Children.Clear();
        var monitors = MonitorService.GetMonitors();
        foreach (var m in monitors)
        {
            bool active = _settings.MonitorIndex == m.Index || (_settings.MonitorIndex >= monitors.Count && m.Index == 0);
            var btn = new Button
            {
                Style = (Style)FindResource("PillBtn"),
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(4, 0, 0, 0),
                Background = active ? Brushes.White : new SolidColorBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)),
                Content = new TextBlock
                {
                    Text = $"Display {m.Index + 1}",
                    FontSize = 11,
                    Foreground = active ? Brushes.Black : Brushes.White
                },
                ToolTip = m.Label
            };
            int idx = m.Index;
            btn.Click += (_, _) =>
            {
                _settings.MonitorIndex = idx;
                SaveAndNotify();
                RebuildMonitors();
            };
            MonitorListStack.Children.Add(btn);
        }
    }

    private void RebuildAppsList()
    {
        SettingsAppsList.Children.Clear();
        if (_launcher.Apps.Count == 0)
        {
            SettingsAppsList.Children.Add(new TextBlock
            {
                Text = "No pinned apps yet. Click '+ Add Application' above.",
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF)),
                Margin = new Thickness(4)
            });
            return;
        }

        for (int i = 0; i < _launcher.Apps.Count; i++)
        {
            int idx = i;
            var app = _launcher.Apps[i];
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            if (app.Icon != null)
            {
                var img = new Image { Source = app.Icon, Width = 20, Height = 20, HorizontalAlignment = HorizontalAlignment.Left };
                row.Children.Add(img);
            }

            var nameLbl = new TextBlock
            {
                Text = app.Name,
                FontSize = 12,
                Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(nameLbl, 1);
            row.Children.Add(nameLbl);

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(0, 0, 8, 0),
                Child = new TextBlock { Text = $"Ctrl+Alt+{i + 1}", FontSize = 10, Foreground = new SolidColorBrush(Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF)) }
            });
            var rem = new Button
            {
                Style = (Style)FindResource("PillBtn"),
                Background = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0x45, 0x3A)),
                Padding = new Thickness(8, 3, 8, 3),
                Content = new TextBlock { Text = "Remove", FontSize = 10, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x69, 0x61)) }
            };
            rem.Click += (_, _) => { _launcher.RemoveAt(idx); RebuildAppsList(); };
            right.Children.Add(rem);
            Grid.SetColumn(right, 2);
            row.Children.Add(right);

            SettingsAppsList.Children.Add(row);
        }
    }

    private void SaveAndNotify()
    {
        _settings.Save();
        _onChanged();
    }

    private void Header_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Nav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string tag) SelectPage(tag);
    }

    private void ShapeNotch_Click(object sender, RoutedEventArgs e)
    {
        _settings.Shape = NotchShape.Notch;
        HighlightShapeCards();
        SaveAndNotify();
    }

    private void ShapeIsland_Click(object sender, RoutedEventArgs e)
    {
        _settings.Shape = NotchShape.Island;
        HighlightShapeCards();
        SaveAndNotify();
    }

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string s && Enum.TryParse<NotchTheme>(s, out var theme))
        {
            _settings.Theme = theme;
            HighlightThemeSwatches();
            SaveAndNotify();
        }
    }

    private void Face_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string s && Enum.TryParse<RestingFace>(s, out var face))
        {
            _settings.RestingFace = face;
            HighlightRestingFaces();
            SaveAndNotify();
        }
    }

    private void RadiusSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_hydrating) return;
        _settings.ExpandedCornerRadius = Math.Round(e.NewValue);
        RadiusValLbl.Text = $"{(int)_settings.ExpandedCornerRadius} px";
        SaveAndNotify();
    }

    private void MarginSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_hydrating) return;
        _settings.IslandTopMargin = Math.Round(e.NewValue);
        MarginValLbl.Text = $"{(int)_settings.IslandTopMargin} px (Floating Island mode)";
        SaveAndNotify();
    }

    private void HoverDelaySlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_hydrating) return;
        _settings.HoverDelayMs = (int)(Math.Round(e.NewValue / 10.0) * 10);
        HoverDelayLbl.Text = _settings.HoverDelayMs == 0
            ? "0 ms (instant on touch)"
            : $"{_settings.HoverDelayMs} ms (prevents accidental tab-switch opens)";
        SaveAndNotify();
    }

    private void ToggleSetting_Click(object sender, RoutedEventArgs e)
    {
        if (_hydrating) return;
        _settings.ShowNotchOutline = ChkNotchOutline.IsChecked == true;
        _settings.ShowAlbumGlow = ChkAlbumGlow.IsChecked == true;
        _settings.ShowPrivacyDots = ChkPrivacyDots.IsChecked == true;
        _settings.SlimOnFullscreenOrMaximized = ChkSlim.IsChecked == true;
        _settings.GameStripOnFullscreen = ChkGameStrip.IsChecked == true;
        _settings.FocusBlockEnabled = ChkFocusBlock.IsChecked == true;
        _settings.FocusCloseBlockedApps = ChkFocusCloseApp.IsChecked == true;
        _settings.ShowVolumeHud = ChkVolumeHud.IsChecked == true;
        _settings.ShowDeviceHuds = ChkDeviceHuds.IsChecked == true;
        _settings.ShowLockKeyHuds = ChkLockKeyHuds.IsChecked == true;
        _settings.ShowTrackChangeHud = ChkTrackChangeHud.IsChecked == true;
        _settings.ShowClipboardHud = ChkClipboardHud.IsChecked == true;
        bool startup = ChkStartup.IsChecked == true;
        if (startup != _settings.LaunchOnStartup)
        {
            _settings.LaunchOnStartup = startup;
            StartupService.SetEnabled(startup);
        }
        SaveAndNotify();
    }

    private void AddApp_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Pin an application to Pill",
            Filter = "Applications (*.exe;*.lnk)|*.exe;*.lnk|All files (*.*)|*.*"
        };
        if (dlg.ShowDialog() == true)
        {
            _launcher.AddApp(dlg.FileName);
            RebuildAppsList();
        }
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        var def = new AppSettings();
        _settings.Shape = def.Shape;
        _settings.Theme = def.Theme;
        _settings.RestingFace = def.RestingFace;
        _settings.ExpandedCornerRadius = def.ExpandedCornerRadius;
        _settings.IslandTopMargin = def.IslandTopMargin;
        _settings.HoverDelayMs = def.HoverDelayMs;
        _settings.SlimOnFullscreenOrMaximized = def.SlimOnFullscreenOrMaximized;
        _settings.GameStripOnFullscreen = def.GameStripOnFullscreen;
        _settings.FullscreenHideMode = def.FullscreenHideMode;
        _settings.FullscreenAppExceptions = new();
        _settings.FocusBlockEnabled = def.FocusBlockEnabled;
        _settings.FocusCloseBlockedApps = def.FocusCloseBlockedApps;
        _settings.FocusBlockedApps = new();
        _settings.FocusBlockedSites = new();
        _settings.ShowVolumeHud = def.ShowVolumeHud;
        _settings.ShowDeviceHuds = def.ShowDeviceHuds;
        _settings.ShowLockKeyHuds = def.ShowLockKeyHuds;
        _settings.ShowTrackChangeHud = def.ShowTrackChangeHud;
        _settings.ShowClipboardHud = def.ShowClipboardHud;
        _settings.ShowNotchOutline = def.ShowNotchOutline;
        _settings.ShowAlbumGlow = def.ShowAlbumGlow;
        _settings.ShowPrivacyDots = def.ShowPrivacyDots;
        HydrateControls();
        SaveAndNotify();
    }

    private static readonly string[] CommonDistractingSites =
    {
        "youtube.com", "reddit.com", "x.com", "instagram.com", "tiktok.com", "twitch.tv", "netflix.com"
    };

    private void HighlightFsHideModeCards()
    {
        StyleSelectionCard(FsNeverHideCard, _settings.FullscreenHideMode == FullscreenHideMode.NeverHide);
        StyleSelectionCard(FsAlwaysHideCard, _settings.FullscreenHideMode == FullscreenHideMode.AlwaysHide);
        StyleSelectionCard(FsHideExceptCard, _settings.FullscreenHideMode == FullscreenHideMode.HideExceptSelected);
        StyleSelectionCard(FsShowExceptCard, _settings.FullscreenHideMode == FullscreenHideMode.HideOnlySelected);

        bool showApps = _settings.FullscreenHideMode is FullscreenHideMode.HideExceptSelected or FullscreenHideMode.HideOnlySelected;
        FsAppsSection.Visibility = showApps ? Visibility.Visible : Visibility.Collapsed;
        FsAppsHeaderLbl.Text = _settings.FullscreenHideMode == FullscreenHideMode.HideExceptSelected
            ? "APPS WHERE NOTCH STAYS VISIBLE IN FULLSCREEN"
            : "APPS THAT HIDE THE NOTCH IN FULLSCREEN";
    }

    private void FsHideMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string s && Enum.TryParse<FullscreenHideMode>(s, out var mode))
        {
            _settings.FullscreenHideMode = mode;
            HighlightFsHideModeCards();
            RebuildFsAppsSection();
            SaveAndNotify();
        }
    }

    private void RebuildFsAppsSection()
    {
        FsSelectedAppsWrap.Children.Clear();
        if (_settings.FullscreenAppExceptions.Count == 0)
        {
            FsSelectedAppsWrap.Children.Add(new TextBlock
            {
                Text = "No apps selected yet. Add an app below or pick from running apps.",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromArgb(0x6E, 0xFF, 0xFF, 0xFF)),
                Margin = new Thickness(0, 2, 0, 4)
            });
        }
        else
        {
            foreach (var app in _settings.FullscreenAppExceptions.ToList())
            {
                AddChip(FsSelectedAppsWrap, $"{app}  ✕", Color.FromArgb(0x22, 0xFF, 0x45, 0x3A), Color.FromRgb(0xFF, 0x7A, 0x72), () =>
                {
                    _settings.FullscreenAppExceptions.RemoveAll(x => string.Equals(x, app, StringComparison.OrdinalIgnoreCase));
                    RebuildFsAppsSection();
                    RebuildRunningAppsPickers();
                    SaveAndNotify();
                });
            }
        }
        RebuildRunningAppsPickers();
    }

    private void RebuildFocusBlockerSections()
    {
        FocusBlockedSitesWrap.Children.Clear();
        if (_settings.FocusBlockedSites.Count == 0)
        {
            FocusBlockedSitesWrap.Children.Add(new TextBlock
            {
                Text = "No websites blocked yet. Add a domain above or click a quick preset.",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromArgb(0x6E, 0xFF, 0xFF, 0xFF)),
                Margin = new Thickness(0, 2, 0, 4)
            });
        }
        else
        {
            foreach (var site in _settings.FocusBlockedSites.ToList())
            {
                AddChip(FocusBlockedSitesWrap, $"{site}  ✕", Color.FromArgb(0x28, 0xBF, 0x5A, 0xF2), Color.FromRgb(0xD8, 0x9B, 0xFF), () =>
                {
                    _settings.FocusBlockedSites.RemoveAll(x => string.Equals(x, site, StringComparison.OrdinalIgnoreCase));
                    RebuildFocusBlockerSections();
                    SaveAndNotify();
                });
            }
        }

        FocusQuickSitesWrap.Children.Clear();
        foreach (var site in CommonDistractingSites)
        {
            if (_settings.FocusBlockedSites.Any(s => string.Equals(s, site, StringComparison.OrdinalIgnoreCase))) continue;
            AddChip(FocusQuickSitesWrap, $"+ {site}", Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF), Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF), () =>
            {
                AddBlockedSite(site);
            });
        }

        FocusBlockedAppsWrap.Children.Clear();
        if (_settings.FocusBlockedApps.Count == 0)
        {
            FocusBlockedAppsWrap.Children.Add(new TextBlock
            {
                Text = "No apps blocked yet. Type a process name, browse an .exe, or pick a running app.",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromArgb(0x6E, 0xFF, 0xFF, 0xFF)),
                Margin = new Thickness(0, 2, 0, 4)
            });
        }
        else
        {
            foreach (var app in _settings.FocusBlockedApps.ToList())
            {
                AddChip(FocusBlockedAppsWrap, $"{app}  ✕", Color.FromArgb(0x28, 0xBF, 0x5A, 0xF2), Color.FromRgb(0xD8, 0x9B, 0xFF), () =>
                {
                    _settings.FocusBlockedApps.RemoveAll(x => string.Equals(x, app, StringComparison.OrdinalIgnoreCase));
                    RebuildFocusBlockerSections();
                    RebuildRunningAppsPickers();
                    SaveAndNotify();
                });
            }
        }

        RebuildRunningAppsPickers();
    }

    private void RebuildRunningAppsPickers()
    {
        var running = FocusBlockerService.GetRunningAppNames();

        FsRunningAppsWrap.Children.Clear();
        foreach (var proc in running)
        {
            if (_settings.FullscreenAppExceptions.Any(x => string.Equals(x, proc, StringComparison.OrdinalIgnoreCase))) continue;
            AddChip(FsRunningAppsWrap, $"+ {proc}", Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF), Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF), () =>
            {
                AddFullscreenApp(proc);
            });
        }

        FocusRunningAppsWrap.Children.Clear();
        foreach (var proc in running)
        {
            if (_settings.FocusBlockedApps.Any(x => string.Equals(x, proc, StringComparison.OrdinalIgnoreCase))) continue;
            AddChip(FocusRunningAppsWrap, $"+ {proc}", Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF), Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF), () =>
            {
                AddBlockedApp(proc);
            });
        }
    }

    private void AddChip(WrapPanel panel, string text, Color bg, Color fg, Action onClick)
    {
        var btn = new Button
        {
            Style = (Style)FindResource("PillBtn"),
            Background = new SolidColorBrush(bg),
            Padding = new Thickness(9, 4, 9, 4),
            Margin = new Thickness(0, 0, 6, 6),
            Content = new TextBlock { Text = text, FontSize = 10.5, Foreground = new SolidColorBrush(fg) }
        };
        btn.Click += (_, _) => onClick();
        panel.Children.Add(btn);
    }

    private void AddFullscreenApp(string raw)
    {
        string norm = FocusBlockerService.NormalizeAppName(raw);
        if (string.IsNullOrWhiteSpace(norm)) return;
        if (!_settings.FullscreenAppExceptions.Any(x => string.Equals(x, norm, StringComparison.OrdinalIgnoreCase)))
        {
            _settings.FullscreenAppExceptions.Add(norm);
            RebuildFsAppsSection();
            SaveAndNotify();
        }
    }

    private void AddBlockedSite(string raw)
    {
        string domain = FocusBlockerService.NormalizeDomain(raw);
        if (string.IsNullOrWhiteSpace(domain)) return;
        if (!_settings.FocusBlockedSites.Any(x => string.Equals(x, domain, StringComparison.OrdinalIgnoreCase)))
        {
            _settings.FocusBlockedSites.Add(domain);
            RebuildFocusBlockerSections();
            SaveAndNotify();
        }
    }

    private void AddBlockedApp(string raw)
    {
        string norm = FocusBlockerService.NormalizeAppName(raw);
        if (string.IsNullOrWhiteSpace(norm)) return;
        if (!_settings.FocusBlockedApps.Any(x => string.Equals(x, norm, StringComparison.OrdinalIgnoreCase)))
        {
            _settings.FocusBlockedApps.Add(norm);
            RebuildFocusBlockerSections();
            SaveAndNotify();
        }
    }

    private string? BrowseExeProcessName(string title)
    {
        var dlg = new OpenFileDialog
        {
            Title = title,
            Filter = "Applications (*.exe)|*.exe|All files (*.*)|*.*"
        };
        return dlg.ShowDialog() == true ? Path.GetFileNameWithoutExtension(dlg.FileName) : null;
    }

    private string ResolveAppInputToProcess(string raw)
    {
        string trimmed = raw.Trim();
        if (string.IsNullOrEmpty(trimmed)) return "";

        var exact = _installedApps.FirstOrDefault(a =>
            string.Equals(a.DisplayName, trimmed, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a.ProcessName, trimmed, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return exact.ProcessName;

        var prefix = _installedApps.Where(a => a.DisplayName.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        if (prefix.Count == 1) return prefix[0].ProcessName;

        return trimmed;
    }

    private void ShowAppSuggestions(Popup popup, StackPanel stack, string query, List<string> selected, Action<InstalledAppEntry> onPick)
    {
        if (_installedApps.Count == 0)
        {
            _ = LoadInstalledAppsAsync();
            return;
        }

        var matches = InstalledAppsService.Filter(_installedApps, query, 28)
            .Where(a => !selected.Any(s => string.Equals(FocusBlockerService.NormalizeAppName(s), a.ProcessName, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        stack.Children.Clear();
        if (matches.Count == 0)
        {
            stack.Children.Add(new TextBlock
            {
                Text = "No matching installed apps — press Enter to add custom name",
                FontSize = 10.5,
                Foreground = new SolidColorBrush(Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF)),
                Margin = new Thickness(8, 6, 8, 6)
            });
            popup.IsOpen = true;
            return;
        }

        foreach (var entry in matches)
        {
            var rowGrid = new Grid();
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameLbl = new TextBlock
            {
                Text = entry.DisplayName,
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF)),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(nameLbl, 0);

            var procTag = new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)),
                Padding = new Thickness(6, 1.5, 6, 1.5),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = $"{entry.ProcessName}.exe",
                    FontSize = 9.5,
                    Foreground = new SolidColorBrush(Color.FromArgb(0x9A, 0xFF, 0xFF, 0xFF))
                }
            };
            Grid.SetColumn(procTag, 1);

            rowGrid.Children.Add(nameLbl);
            rowGrid.Children.Add(procTag);

            var itemBtn = new Button
            {
                Style = (Style)FindResource("CardBtn"),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 1, 0, 1),
                Content = rowGrid
            };
            var captured = entry;
            itemBtn.Click += (_, _) => onPick(captured);
            stack.Children.Add(itemBtn);
        }

        popup.IsOpen = true;
    }

    private void FsAppInput_GotFocus(object sender, RoutedEventArgs e)
    {
        ShowAppSuggestions(FsAppPopup, FsAppSuggestStack, FsAppInput.Text, _settings.FullscreenAppExceptions, entry =>
        {
            AddFullscreenApp(entry.ProcessName);
            FsAppInput.Clear();
            FsAppPopup.IsOpen = false;
        });
    }

    private void FsAppInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        FsAppPlaceholder.Visibility = string.IsNullOrEmpty(FsAppInput.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (!FsAppInput.IsKeyboardFocused) return;
        ShowAppSuggestions(FsAppPopup, FsAppSuggestStack, FsAppInput.Text, _settings.FullscreenAppExceptions, entry =>
        {
            AddFullscreenApp(entry.ProcessName);
            FsAppInput.Clear();
            FsAppPopup.IsOpen = false;
        });
    }

    private void FsAddApp_Click(object sender, RoutedEventArgs e)
    {
        AddFullscreenApp(ResolveAppInputToProcess(FsAppInput.Text));
        FsAppInput.Clear();
        FsAppPopup.IsOpen = false;
    }

    private void FsAppInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { FsAddApp_Click(sender, e); e.Handled = true; }
        else if (e.Key == Key.Escape) { FsAppPopup.IsOpen = false; }
    }

    private void FsBrowseApp_Click(object sender, RoutedEventArgs e)
    {
        var name = BrowseExeProcessName("Select application for fullscreen exception");
        if (!string.IsNullOrEmpty(name)) AddFullscreenApp(name);
    }

    private void FocusAddSite_Click(object sender, RoutedEventArgs e)
    {
        AddBlockedSite(FocusSiteInput.Text);
        FocusSiteInput.Clear();
    }

    private void FocusSiteInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { FocusAddSite_Click(sender, e); e.Handled = true; }
    }

    private void FocusAppInput_GotFocus(object sender, RoutedEventArgs e)
    {
        ShowAppSuggestions(FocusAppPopup, FocusAppSuggestStack, FocusAppInput.Text, _settings.FocusBlockedApps, entry =>
        {
            AddBlockedApp(entry.ProcessName);
            FocusAppInput.Clear();
            FocusAppPopup.IsOpen = false;
        });
    }

    private void FocusAppInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        FocusAppPlaceholder.Visibility = string.IsNullOrEmpty(FocusAppInput.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (!FocusAppInput.IsKeyboardFocused) return;
        ShowAppSuggestions(FocusAppPopup, FocusAppSuggestStack, FocusAppInput.Text, _settings.FocusBlockedApps, entry =>
        {
            AddBlockedApp(entry.ProcessName);
            FocusAppInput.Clear();
            FocusAppPopup.IsOpen = false;
        });
    }

    private void FocusAddApp_Click(object sender, RoutedEventArgs e)
    {
        AddBlockedApp(ResolveAppInputToProcess(FocusAppInput.Text));
        FocusAppInput.Clear();
        FocusAppPopup.IsOpen = false;
    }

    private void FocusAppInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { FocusAddApp_Click(sender, e); e.Handled = true; }
        else if (e.Key == Key.Escape) { FocusAppPopup.IsOpen = false; }
    }

    private void FocusBrowseApp_Click(object sender, RoutedEventArgs e)
    {
        var name = BrowseExeProcessName("Select application to block during Focus Mode");
        if (!string.IsNullOrEmpty(name)) AddBlockedApp(name);
    }

    private void RefreshRunningApps_Click(object sender, RoutedEventArgs e)
    {
        RebuildRunningAppsPickers();
        _ = LoadInstalledAppsAsync();
    }

    private void ReplayGuide_Click(object sender, RoutedEventArgs e)
    {
        var guide = new OnboardingWindow(_settings);
        guide.Owner = this;
        guide.ShowDialog();
    }

    private void TestNotification_Click(object sender, RoutedEventArgs e) => _onTestToast?.Invoke();

    private void QuitApp_Click(object sender, RoutedEventArgs e)
    {
        Close();
        _onQuit();
    }
}
