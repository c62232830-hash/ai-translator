using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Translator.App.ViewModels;

namespace Translator.App.Views;

/// <summary>Auto-scroll that pauses while the user reads older lines; "к последнему" resumes it.</summary>
public partial class TranscriptView : UserControl
{
    private TranscriptViewModel? _vm;
    private ScrollViewer? _scroller;

    public TranscriptView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach();
        Loaded += (_, _) =>
        {
            _scroller ??= FindScroller(List);
            if (_scroller != null)
            {
                _scroller.ScrollChanged -= OnScrollChanged;
                _scroller.ScrollChanged += OnScrollChanged;
            }
            Attach();
            if (_vm != null) { _vm.IsFollowing = true; ScrollToEnd(); }
        };
        Unloaded += (_, _) => Detach();
    }

    private void Attach()
    {
        Detach();
        _vm = DataContext as TranscriptViewModel;
        if (_vm == null) return;
        _vm.Session.LineAdded += OnLineAdded;
        _vm.Session.PropertyChanged += OnSessionChanged;
        UpdateToggle();
    }

    private void Detach()
    {
        if (_vm == null) return;
        _vm.Session.LineAdded -= OnLineAdded;
        _vm.Session.PropertyChanged -= OnSessionChanged;
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SessionViewModel.IsRunning) || e.PropertyName == nameof(SessionViewModel.State))
            UpdateToggle();
    }

    private void UpdateToggle()
    {
        bool running = _vm?.Session.IsRunning == true;
        ToggleGlyph.Text = running ? "\uE71A" : "\uE768";
        ToggleRun.Style = (Style)FindResource(running ? "DangerButton" : "AccentButton");
    }

    private void OnLineAdded(object? sender, TranscriptLineViewModel e)
    {
        if (_vm?.IsFollowing == true) Dispatcher.BeginInvoke(ScrollToEnd, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_vm == null || _scroller == null) return;
        if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0)
        {
            // Content grew (new line or partial got longer): keep pinned to the bottom while following.
            if (_vm.IsFollowing) _scroller.ScrollToEnd();
            return;
        }
        if (e.VerticalChange != 0)
            _vm.IsFollowing = _scroller.VerticalOffset >= _scroller.ScrollableHeight - 8;
    }

    private void ScrollToEnd()
    {
        _scroller ??= FindScroller(List);
        _scroller?.ScrollToEnd();
    }

    private void Jump_Click(object sender, RoutedEventArgs e)
    {
        if (_vm != null) _vm.IsFollowing = true;
        ScrollToEnd();
    }

    private static ScrollViewer? FindScroller(DependencyObject root)
    {
        if (root is ScrollViewer sv) return sv;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var r = FindScroller(VisualTreeHelper.GetChild(root, i));
            if (r != null) return r;
        }
        return null;
    }
}
