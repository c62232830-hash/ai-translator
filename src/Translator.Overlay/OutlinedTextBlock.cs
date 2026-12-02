using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Translator.Overlay;

/// <summary>
/// Text drawn as geometry with an outer outline and a soft offset shadow: readable over any game
/// background without a DropShadowEffect. Geometry is rebuilt only when text, font or width changes.
/// </summary>
public sealed class OutlinedTextBlock : FrameworkElement
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(OutlinedTextBlock),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, OnGeometryPropertyChanged));

    public static readonly DependencyProperty FontSizeProperty = DependencyProperty.Register(
        nameof(FontSize), typeof(double), typeof(OutlinedTextBlock),
        new FrameworkPropertyMetadata(24.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, OnGeometryPropertyChanged));

    public static readonly DependencyProperty FontFamilyProperty = DependencyProperty.Register(
        nameof(FontFamily), typeof(FontFamily), typeof(OutlinedTextBlock),
        new FrameworkPropertyMetadata(new FontFamily("Segoe UI Variable Display, Segoe UI"), FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, OnGeometryPropertyChanged));

    public static readonly DependencyProperty FontWeightProperty = DependencyProperty.Register(
        nameof(FontWeight), typeof(FontWeight), typeof(OutlinedTextBlock),
        new FrameworkPropertyMetadata(FontWeights.SemiBold, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, OnGeometryPropertyChanged));

    public static readonly DependencyProperty FontStyleProperty = DependencyProperty.Register(
        nameof(FontStyle), typeof(FontStyle), typeof(OutlinedTextBlock),
        new FrameworkPropertyMetadata(FontStyles.Normal, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, OnGeometryPropertyChanged));

    public static readonly DependencyProperty TextAlignmentProperty = DependencyProperty.Register(
        nameof(TextAlignment), typeof(TextAlignment), typeof(OutlinedTextBlock),
        new FrameworkPropertyMetadata(TextAlignment.Center, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, OnGeometryPropertyChanged));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(OutlinedTextBlock),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(OutlinedTextBlock),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender, OnPenPropertyChanged));

    public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
        nameof(StrokeThickness), typeof(double), typeof(OutlinedTextBlock),
        new FrameworkPropertyMetadata(3.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, OnPenPropertyChanged));

    public static readonly DependencyProperty ShadowOpacityProperty = DependencyProperty.Register(
        nameof(ShadowOpacity), typeof(double), typeof(OutlinedTextBlock),
        new FrameworkPropertyMetadata(0.55, FrameworkPropertyMetadataOptions.AffectsRender, OnPenPropertyChanged));

    private Geometry? _geometry;
    private Pen? _pen;
    private Pen? _shadowPen;
    private Brush? _shadowBrush;
    private double _geometryWidthKey = double.NaN;

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public double FontSize { get => (double)GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public FontFamily FontFamily { get => (FontFamily)GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }
    public FontWeight FontWeight { get => (FontWeight)GetValue(FontWeightProperty); set => SetValue(FontWeightProperty, value); }
    public FontStyle FontStyle { get => (FontStyle)GetValue(FontStyleProperty); set => SetValue(FontStyleProperty, value); }
    public TextAlignment TextAlignment { get => (TextAlignment)GetValue(TextAlignmentProperty); set => SetValue(TextAlignmentProperty, value); }
    public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public double StrokeThickness { get => (double)GetValue(StrokeThicknessProperty); set => SetValue(StrokeThicknessProperty, value); }
    public double ShadowOpacity { get => (double)GetValue(ShadowOpacityProperty); set => SetValue(ShadowOpacityProperty, value); }

    private static void OnGeometryPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var self = (OutlinedTextBlock)d;
        self._geometry = null;
        self._geometryWidthKey = double.NaN;
    }

    private static void OnPenPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var self = (OutlinedTextBlock)d;
        self._pen = null;
        self._shadowPen = null;
        self._shadowBrush = null;
    }

    private double Pad => Math.Ceiling(StrokeThickness / 2 + 1);
    private double ShadowOffset => Math.Max(1, Math.Round(FontSize / 14));

    protected override Size MeasureOverride(Size availableSize)
    {
        double maxWidth = double.IsInfinity(availableSize.Width) ? double.PositiveInfinity : Math.Max(1, availableSize.Width - 2 * Pad);
        EnsureGeometry(maxWidth);
        if (_geometry is null || _geometry.IsEmpty()) return new Size(0, 0);
        var bounds = _layoutSize;
        return new Size(bounds.Width + 2 * Pad, bounds.Height + 2 * Pad + ShadowOffset);
    }

    private Size _layoutSize;

    private void EnsureGeometry(double maxWidth)
    {
        if (_geometry is not null && _geometryWidthKey.Equals(maxWidth)) return;
        _geometryWidthKey = maxWidth;

        string text = Text ?? string.Empty;
        if (text.Length == 0)
        {
            _geometry = Geometry.Empty;
            _layoutSize = default;
            return;
        }

        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var typeface = new Typeface(FontFamily, FontStyle, FontWeight, FontStretches.Normal);

        // Pass 1: natural wrapped width. Pass 2: align lines inside that width.
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, FontSize, Brushes.White, pixelsPerDip)
        {
            Trimming = TextTrimming.None,
        };
        if (!double.IsInfinity(maxWidth)) ft.MaxTextWidth = maxWidth;
        double width = Math.Min(Math.Ceiling(ft.WidthIncludingTrailingWhitespace), double.IsInfinity(maxWidth) ? double.MaxValue : maxWidth);
        ft.MaxTextWidth = Math.Max(1, width);
        ft.TextAlignment = TextAlignment;

        _layoutSize = new Size(width, Math.Ceiling(ft.Height));
        var geometry = ft.BuildGeometry(new Point(Pad, Pad));
        geometry.Freeze();
        _geometry = geometry;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_geometry is null) EnsureGeometry(double.IsNaN(_geometryWidthKey) ? double.PositiveInfinity : _geometryWidthKey);
        if (_geometry is null || _geometry.IsEmpty()) return;

        if (ShadowOpacity > 0)
        {
            _shadowBrush ??= Freeze(new SolidColorBrush(Color.FromArgb((byte)(255 * Math.Clamp(ShadowOpacity, 0, 1)), 0, 0, 0)));
            _shadowPen ??= Freeze(new Pen(_shadowBrush, StrokeThickness) { LineJoin = PenLineJoin.Round });
            dc.PushTransform(new TranslateTransform(0, ShadowOffset));
            dc.DrawGeometry(_shadowBrush, StrokeThickness > 0 ? _shadowPen : null, _geometry);
            dc.Pop();
        }

        if (StrokeThickness > 0)
        {
            _pen ??= Freeze(new Pen(Stroke, StrokeThickness) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
            dc.DrawGeometry(null, _pen, _geometry);
        }
        dc.DrawGeometry(Fill, null, _geometry);
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        if (freezable.CanFreeze) freezable.Freeze();
        return freezable;
    }
}
