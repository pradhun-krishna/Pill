using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using NotchWin.Core;
using NotchWin.Services;

namespace NotchWin.UI;

public partial class OnboardingWindow : Window
{
    private readonly AppSettings _settings;
    private readonly Action? _onComplete;
    private int _currentSlide = 1;

    public OnboardingWindow(AppSettings settings, Action? onComplete = null)
    {
        InitializeComponent();
        _settings = settings;
        _onComplete = onComplete;

        ChkOnboardingStartup.IsChecked = _settings.LaunchOnStartup;
        UpdateSlideUi();
    }

    private void Window_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void UpdateSlideUi()
    {
        Slide1.Visibility = _currentSlide == 1 ? Visibility.Visible : Visibility.Collapsed;
        Slide2.Visibility = _currentSlide == 2 ? Visibility.Visible : Visibility.Collapsed;
        Slide3.Visibility = _currentSlide == 3 ? Visibility.Visible : Visibility.Collapsed;
        Slide4.Visibility = _currentSlide == 4 ? Visibility.Visible : Visibility.Collapsed;

        BtnBack.Visibility = _currentSlide > 1 && _currentSlide < 4 ? Visibility.Visible : Visibility.Collapsed;
        BtnSkip.Visibility = _currentSlide < 4 ? Visibility.Visible : Visibility.Collapsed;
        BtnNext.Visibility = _currentSlide < 4 ? Visibility.Visible : Visibility.Collapsed;

        UpdateDot(Dot1, _currentSlide == 1);
        UpdateDot(Dot2, _currentSlide == 2);
        UpdateDot(Dot3, _currentSlide == 3);
        UpdateDot(Dot4, _currentSlide == 4);
    }

    private static void UpdateDot(System.Windows.Controls.Border dot, bool active)
    {
        dot.Width = active ? 20 : 6;
        dot.Background = active
            ? new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF))
            : new SolidColorBrush(Color.FromArgb(0x35, 0xFF, 0xFF, 0xFF));
    }

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        if (_currentSlide < 4)
        {
            _currentSlide++;
            UpdateSlideUi();
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_currentSlide > 1)
        {
            _currentSlide--;
            UpdateSlideUi();
        }
    }

    private void Skip_Click(object sender, RoutedEventArgs e)
    {
        _currentSlide = 4;
        UpdateSlideUi();
    }

    private void GetStarted_Click(object sender, RoutedEventArgs e)
    {
        bool startup = ChkOnboardingStartup.IsChecked == true;
        _settings.LaunchOnStartup = startup;
        StartupService.SetEnabled(startup);

        _settings.HasCompletedOnboarding = true;
        _settings.Save();

        _onComplete?.Invoke();
        Close();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        _settings.HasCompletedOnboarding = true;
        _settings.Save();
        Close();
    }
}
