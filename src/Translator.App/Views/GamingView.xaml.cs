using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Translator.App.ViewModels;
using Translator.Core.Settings;

namespace Translator.App.Views;

public partial class GamingView : UserControl
{
    private const double StackThreshold = 900;
    private GamingViewModel? _vm;

    public GamingView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Relayout();
        DataContextChanged += (_, _) =>
        {
            if (_vm != null) _vm.PropertyChanged -= OnVmChanged;
            _vm = DataContext as GamingViewModel;
            if (_vm != null) _vm.PropertyChanged += OnVmChanged;
            PlaceSubtitle(false);
        };
        Loaded += (_, _) => PlaceSubtitle(false);
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(GamingViewModel.Position) or nameof(GamingViewModel.OffsetY)) PlaceSubtitle(true);
    }

    /// <summary>Moves the preview subtitle on the mini screen (640x360 ≈ 1/3 of 1080p).</summary>
    private void PlaceSubtitle(bool animate)
    {
        if (_vm == null) return;
        double off = 12 + _vm.OffsetY / 3.0;
        (HorizontalAlignment h, VerticalAlignment v, Thickness m) = _vm.Position switch
        {
            OverlayPosition.TopCenter => (HorizontalAlignment.Center, VerticalAlignment.Top, new Thickness(0, off, 0, 0)),
            OverlayPosition.BottomLeft => (HorizontalAlignment.Left, VerticalAlignment.Bottom, new Thickness(24, 0, 0, off)),
            OverlayPosition.BottomRight => (HorizontalAlignment.Right, VerticalAlignment.Bottom, new Thickness(0, 0, 24, off)),
            OverlayPosition.Custom => (HorizontalAlignment.Center, VerticalAlignment.Center, new Thickness(0)),
            _ => (HorizontalAlignment.Center, VerticalAlignment.Bottom, new Thickness(0, 0, 0, off)),
        };
        Subtitle.HorizontalAlignment = h;
        Subtitle.VerticalAlignment = v;
        Subtitle.Margin = m;
        if (animate)
        {
            var tt = new TranslateTransform();
            Subtitle.RenderTransform = tt;
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(v == VerticalAlignment.Top ? -12 : 12, 0, TimeSpan.FromMilliseconds(260))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
        }
    }

    private void Relayout()
    {
        bool stack = ActualWidth < StackThreshold;
        PreviewCol.Width = new GridLength(stack ? 1 : 3, GridUnitType.Star);
        OptionsCol.Width = stack ? new GridLength(0) : new GridLength(2, GridUnitType.Star);
        Grid.SetColumn(Options, stack ? 0 : 1);
        Grid.SetRow(Options, stack ? 1 : 0);
        Options.Margin = stack ? new Thickness(0, 16, 0, 0) : new Thickness(0);
        PreviewCard.Margin = stack ? new Thickness(0) : new Thickness(0, 0, 16, 0);
    }
}
