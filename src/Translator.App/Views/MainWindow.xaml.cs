using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Translator.App.Services;
using Translator.App.ViewModels;
using Translator.Core.Pipeline;
using Translator.Core.Settings;

namespace Translator.App.Views;

public partial class MainWindow : Window
{
    private const double SidebarExpanded = 232;
    private const double SidebarCollapsed = 68;
    private const double NarrowThreshold = 1080;

    private readonly MainViewModel _vm;
    private readonly ISettingsService _settings;
    private bool _forceClose;
    private bool? _wasNarrow;

    private sealed record WindowPlacement(double Left, double Top, double Width, double Height, bool Maximized);
    private static string PlacementFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RealtimeTranslator", "window.json");

    public event EventHandler? CloseRequestedToTray;
    public event EventHandler? ExitRequested;

    public MainWindow(MainViewModel vm, ISettingsService settings)
    {
        InitializeComponent();
        _vm = vm;
        _settings = settings;
        DataContext = vm;
        RestorePlacement();

        SourceInitialized += (_, _) => ApplyBackdrop();
        StateChanged += (_, _) => UpdateMaximizeState();
        SizeChanged += (_, _) => OnSizeChanged();
        Loaded += (_, _) => { MoveIndicator(false); UpdateMaximizeState(); OnSizeChanged(); };
        PreviewKeyDown += OnPreviewKeyDown;

        vm.Navigation.PropertyChanged += OnNavigationChanged;
        vm.PropertyChanged += OnVmChanged;
        vm.Session.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SessionViewModel.State)) UpdateStatusDot(); };
        vm.Overlay.PropertyChanged += (_, _) => OverlayQuick.Opacity = vm.Overlay.IsVisible ? 1 : 0.55;
        OverlayQuick.Opacity = vm.Overlay.IsVisible ? 1 : 0.55;
        UpdateStatusDot();
    }

    // ---------------- backdrop / chrome ----------------

    private void ApplyBackdrop()
    {
        WindowEffects.ApplyDarkChrome(this);
        if (WindowEffects.TryApplyBackdrop(this, BackdropKind.Acrylic))
        {
            WindowEffects.HideSystemCaptionButtons(this);
            Background = Brushes.Transparent;
            BackdropLayer.Background = (Brush)FindResource("WindowTintBrush");
            Log.Info("System backdrop: Acrylic");
        }
        else
        {
            Background = (Brush)FindResource("WindowFallbackBrush");
            BackdropLayer.Background = Brushes.Transparent;
            Log.Info("System backdrop unavailable: using gradient fallback");
        }
    }

    private void UpdateMaximizeState()
    {
        // WindowChrome windows overflow the monitor by the resize border when maximized.
        Root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        MaxButton.Content = WindowState == WindowState.Maximized ? "" : "";
        MaxButton.ToolTip = WindowState == WindowState.Maximized ? "Восстановить" : "Развернуть";
    }

    private void OnSizeChanged()
    {
        Canvas.SetLeft(Blob2, ActualWidth - 420);
        Canvas.SetTop(Blob2, ActualHeight - 380);
        bool narrow = ActualWidth < NarrowThreshold;
        if (_wasNarrow != narrow)
        {
            _wasNarrow = narrow;
            _vm.IsNarrow = narrow;
            _vm.IsSidebarCollapsed = narrow;
        }
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsSidebarCollapsed)) AnimateSidebar(_vm.IsSidebarCollapsed);
    }

    private void AnimateSidebar(bool collapsed)
    {
        var anim = new DoubleAnimation(collapsed ? SidebarCollapsed : SidebarExpanded, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
        };
        anim.Completed += (_, _) => MoveIndicator(true);
        Sidebar.BeginAnimation(WidthProperty, anim);
        var fade = new DoubleAnimation(collapsed ? 0 : 1, TimeSpan.FromMilliseconds(collapsed ? 120 : 300));
        BrandText.BeginAnimation(OpacityProperty, fade);
        StatusText.BeginAnimation(OpacityProperty, fade);
        foreach (var item in _vm.NavItems)
        {
            if (Nav.ItemContainerGenerator.ContainerFromItem(item) is ListBoxItem c)
                c.ToolTip = collapsed ? item.Title : null;
        }
    }

    // ---------------- navigation ----------------

    private void OnNavigationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(NavigationService.CurrentPage)) return;
        var item = NavigationService.Items.FirstOrDefault(i => i.Key == _vm.Navigation.CurrentKey);
        PageTitle.Text = item?.Title ?? "";
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        PageHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
        PageShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(18, 0, TimeSpan.FromMilliseconds(340)) { EasingFunction = ease });
        MoveIndicator(true);
    }

    private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e) => MoveIndicator(true);

    private void MoveIndicator(bool animate)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (Nav.SelectedItem == null || Nav.ItemContainerGenerator.ContainerFromItem(Nav.SelectedItem) is not ListBoxItem c || !c.IsLoaded)
            {
                Indicator.Opacity = 0;
                return;
            }
            var p = c.TranslatePoint(new Point(0, 0), NavHost);
            double y = p.Y + (c.ActualHeight - Indicator.Height) / 2;
            Indicator.Opacity = 1;
            if (!animate)
            {
                IndicatorPos.BeginAnimation(TranslateTransform.YProperty, null);
                IndicatorPos.Y = y;
                return;
            }
            var anim = new DoubleAnimation(y, TimeSpan.FromMilliseconds(320)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 } };
            IndicatorPos.BeginAnimation(TranslateTransform.YProperty, anim);
            // stretch while moving
            var stretch = new DoubleAnimationUsingKeyFrames();
            stretch.KeyFrames.Add(new EasingDoubleKeyFrame(28, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(140))));
            stretch.KeyFrames.Add(new EasingDoubleKeyFrame(18, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(320))));
            Indicator.BeginAnimation(HeightProperty, stretch);
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Ctrl+1..6 switches pages
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key >= Key.D1 && e.Key <= Key.D6 && _vm.Dialogs.Current == null)
        {
            _vm.Navigation.Navigate((PageKey)(e.Key - Key.D1));
            e.Handled = true;
        }
        else if (e.Key == Key.System && e.SystemKey == Key.F4)
        {
            Close(); // system menu is removed, so handle Alt+F4 ourselves
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _vm.Dialogs.Current != null)
        {
            _vm.Dialogs.Current.CancelCommand.Execute(null);
            e.Handled = true;
        }
    }

    // ---------------- status ----------------

    private Storyboard? _haloPulse;

    private void UpdateStatusDot()
    {
        var s = _vm.Session.State;
        var color = s switch
        {
            PipelineState.Listening => (Color)FindResource("SuccessColor"),
            PipelineState.Recognizing or PipelineState.Translating => (Color)FindResource("InfoColor"),
            PipelineState.Loading => (Color)FindResource("WarningColor"),
            PipelineState.Error => (Color)FindResource("DangerColor"),
            _ => (Color)FindResource("TextTertiaryColor"),
        };
        StatusDot.Fill = new SolidColorBrush(color);
        StatusHalo.Fill = new SolidColorBrush(Color.FromArgb(0x30, color.R, color.G, color.B));

        bool pulse = _vm.Session.IsRunning;
        if (pulse && _haloPulse == null)
        {
            StatusHalo.RenderTransformOrigin = new Point(0.5, 0.5);
            StatusHalo.RenderTransform = new ScaleTransform(1, 1);
            _haloPulse = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
            foreach (var prop in new[] { "ScaleX", "ScaleY" })
            {
                var a = new DoubleAnimation(0.6, 1.1, TimeSpan.FromSeconds(1.2)) { AutoReverse = true, EasingFunction = new SineEase() };
                Storyboard.SetTarget(a, StatusHalo);
                Storyboard.SetTargetProperty(a, new PropertyPath($"RenderTransform.{prop}"));
                _haloPulse.Children.Add(a);
            }
            _haloPulse.Begin();
        }
        else if (!pulse && _haloPulse != null)
        {
            _haloPulse.Stop();
            _haloPulse = null;
            StatusHalo.RenderTransform = Transform.Identity;
        }
    }

    private void StatusCard_Click(object sender, MouseButtonEventArgs e) => _ = _vm.Session.ToggleAsync();

    // ---------------- caption buttons ----------------

    private void OverlayQuick_Click(object sender, RoutedEventArgs e) => _vm.Overlay.Toggle();
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Scrim_MouseDown(object sender, MouseButtonEventArgs e) => _vm.Dialogs.Current?.CancelCommand.Execute(null);

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_forceClose)
        {
            base.OnClosing(e);
            return;
        }
        e.Cancel = true;
        SaveWindowState();
        if (_settings.Current.General.MinimizeToTrayOnClose)
        {
            Hide();
            CloseRequestedToTray?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            ExitRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    public void ForceClose()
    {
        _forceClose = true;
        Close();
    }

    public void ShowFromTray()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;  // reliable bring-to-front
        Topmost = false;
        Focus();
    }

    // ---------------- placement persistence ----------------

    public void SaveWindowState()
    {
        try
        {
            var r = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            if (r.IsEmpty || r.Width < MinWidth) return;
            var p = new WindowPlacement(r.Left, r.Top, r.Width, r.Height, WindowState == WindowState.Maximized);
            Directory.CreateDirectory(Path.GetDirectoryName(PlacementFile)!);
            File.WriteAllText(PlacementFile, JsonSerializer.Serialize(p));
        }
        catch (Exception ex) { Log.Warn("Window placement save failed", ex); }
    }

    private void RestorePlacement()
    {
        try
        {
            if (!File.Exists(PlacementFile)) return;
            var p = JsonSerializer.Deserialize<WindowPlacement>(File.ReadAllText(PlacementFile));
            if (p == null) return;
            var vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            var r = new Rect(p.Left, p.Top, Math.Max(MinWidth, p.Width), Math.Max(MinHeight, p.Height));
            if (!vs.IntersectsWith(r) || r.Left < vs.Left - 50 || r.Top < vs.Top - 10) return; // off-screen (monitor removed)
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = r.Left; Top = r.Top; Width = r.Width; Height = r.Height;
            if (p.Maximized) WindowState = WindowState.Maximized;
        }
        catch (Exception ex) { Log.Warn("Window placement restore failed", ex); }
    }
}
