using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Translator.App.ViewModels;

namespace Translator.App.Views;

public partial class SettingsView : UserControl
{
    private SettingsViewModel? _vm;

    public SettingsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_vm != null) _vm.AnchorRequested -= OnAnchor;
            _vm = DataContext as SettingsViewModel;
            if (_vm != null) _vm.AnchorRequested += OnAnchor;
        };
        SizeChanged += (_, _) => UpdateProviderColumns();
        Loaded += (_, _) => UpdateProviderColumns();
    }

    private void UpdateProviderColumns()
    {
        var grid = FindChild<UniformGrid>(Sections);
        if (grid != null) grid.Columns = ActualWidth < 760 ? 1 : ActualWidth < 1250 ? 2 : 3;
    }

    private void Anchor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string anchor }) OnAnchor(this, anchor);
    }

    private void OnAnchor(object? sender, string anchor)
    {
        FrameworkElement? target = anchor switch
        {
            "translation" => SecTranslation,
            "audio" => SecAudio,
            "models" => SecModels,
            "overlay" => SecOverlay,
            "hotkeys" => SecHotkeys,
            "general" => SecGeneral,
            _ => null,
        };
        if (target == null) return;
        Dispatcher.BeginInvoke(() =>
        {
            var y = target.TransformToAncestor(Sections).Transform(new Point(0, 0)).Y - 8;
            AnimateScroll(Math.Clamp(y, 0, Scroller.ScrollableHeight));
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    // ScrollViewer offsets are not animatable directly: drive them from a helper dependency property.
    private static readonly DependencyProperty ScrollOffsetProperty = DependencyProperty.Register(
        "ScrollOffset", typeof(double), typeof(SettingsView),
        new PropertyMetadata(0.0, (d, e) => ((SettingsView)d).Scroller.ScrollToVerticalOffset((double)e.NewValue)));

    private void AnimateScroll(double to)
    {
        BeginAnimation(ScrollOffsetProperty, null);
        SetValue(ScrollOffsetProperty, Scroller.VerticalOffset);
        BeginAnimation(ScrollOffsetProperty, new DoubleAnimation(Scroller.VerticalOffset, to, TimeSpan.FromMilliseconds(450))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
            FillBehavior = FillBehavior.Stop,
        });
    }

    private void Hotkey_RecordingStarted(object sender, RoutedEventArgs e) => _vm?.SuspendHotkeys();
    private void Hotkey_RecordingEnded(object sender, RoutedEventArgs e) => _vm?.ResumeHotkeys();

    private void GeminiLink_Click(object sender, MouseButtonEventArgs e) => _vm?.OpenGeminiKeyPageCommand.Execute(null);

    private static T? FindChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) return t;
            var r = FindChild<T>(c);
            if (r != null) return r;
        }
        return null;
    }
}
