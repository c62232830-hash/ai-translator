using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Translator.App.Services;
using Translator.Core.Settings;

namespace Translator.App.ViewModels;

public sealed record HotkeyHint(string Title, string Gesture);

public sealed partial class GamingViewModel : ObservableObject, IPageViewModel
{
    private readonly ISettingsService _settings;
    private readonly SettingsSaver _saver;
    private bool _loading;

    public GamingViewModel(ISettingsService settings, SettingsSaver saver, OverlayController overlay, SessionViewModel session)
    {
        _settings = settings;
        _saver = saver;
        Overlay = overlay;
        Session = session;
        Overlay.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(OverlayController.IsGamingMode)) OnPropertyChanged(nameof(GamingEnabled));
        };
        Session.PropertyChanged += OnSessionChanged;
        Load();
    }

    public OverlayController Overlay { get; }
    public SessionViewModel Session { get; }

    public bool GamingEnabled
    {
        get => Overlay.IsGamingMode;
        set
        {
            if (value == Overlay.IsGamingMode) return;
            Overlay.SetGamingMode(value);
            OnPropertyChanged();
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBottomCenter), nameof(IsTopCenter), nameof(IsBottomLeft), nameof(IsBottomRight), nameof(IsCustom), nameof(PositionText))]
    private OverlayPosition _position;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(PreviewFontSize), nameof(PreviewOriginalFontSize))] private double _fontSize;
    [ObservableProperty] private double _opacity;
    [ObservableProperty] private bool _showOriginal;
    [ObservableProperty] private bool _clickThrough;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(FadeText))] private double _fadeAfterSeconds;
    [ObservableProperty] private double _maxLines;
    [ObservableProperty] private double _offsetY;

    public bool IsBottomCenter { get => Position == OverlayPosition.BottomCenter; set { if (value) Position = OverlayPosition.BottomCenter; } }
    public bool IsTopCenter { get => Position == OverlayPosition.TopCenter; set { if (value) Position = OverlayPosition.TopCenter; } }
    public bool IsBottomLeft { get => Position == OverlayPosition.BottomLeft; set { if (value) Position = OverlayPosition.BottomLeft; } }
    public bool IsBottomRight { get => Position == OverlayPosition.BottomRight; set { if (value) Position = OverlayPosition.BottomRight; } }
    public bool IsCustom { get => Position == OverlayPosition.Custom; set { if (value) Position = OverlayPosition.Custom; } }

    public string PositionText => Position switch
    {
        OverlayPosition.BottomCenter => "Снизу по центру",
        OverlayPosition.TopCenter => "Сверху по центру",
        OverlayPosition.BottomLeft => "Снизу слева",
        OverlayPosition.BottomRight => "Снизу справа",
        _ => "Свободная позиция (перетащите overlay)",
    };

    public string FadeText => FadeAfterSeconds <= 0 ? "Никогда" : $"{FadeAfterSeconds:0} с";

    // Preview is a scaled-down screen (~1/3 of a 1080p display).
    public double PreviewFontSize => Math.Max(8, FontSize * 0.42);
    public double PreviewOriginalFontSize => Math.Max(7, FontSize * 0.42 * 0.72);

    public string PreviewTranslation => Session.LastTranslation is { Length: > 0 } t ? t : "Держи позицию, я захожу с фланга!";
    public string PreviewOriginal => Session.LastOriginal is { Length: > 0 } o ? o : "Hold the position, I'm flanking from the left!";

    public IReadOnlyList<HotkeyHint> Hotkeys
    {
        get
        {
            var h = _settings.Current.Hotkeys;
            return HotkeyCoordinator.Actions
                .Select(a => new HotkeyHint(a.Title, string.IsNullOrWhiteSpace(a.Get(h)) ? "не назначено" : a.Get(h)))
                .ToList();
        }
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SessionViewModel.LastTranslation) or nameof(SessionViewModel.LastOriginal))
        {
            OnPropertyChanged(nameof(PreviewTranslation));
            OnPropertyChanged(nameof(PreviewOriginal));
        }
    }

    public void OnNavigatedTo()
    {
        Load();
        OnPropertyChanged(nameof(Hotkeys));
        OnPropertyChanged(nameof(GamingEnabled));
    }

    private void Load()
    {
        _loading = true;
        try
        {
            var g = _settings.Current.Gaming;
            Position = g.Position;
            FontSize = g.FontSize;
            Opacity = g.Opacity;
            ShowOriginal = g.ShowOriginal;
            ClickThrough = g.ClickThrough;
            FadeAfterSeconds = g.FadeAfterSeconds;
            MaxLines = g.MaxLines;
            OffsetY = g.OffsetY;
        }
        finally { _loading = false; }
    }

    [RelayCommand]
    private void SetPosition(string? value)
    {
        if (Enum.TryParse<OverlayPosition>(value, out var p)) Position = p;
    }

    [RelayCommand]
    private void ResetPosition()
    {
        Position = OverlayPosition.BottomCenter;
        Overlay.ResetPosition();
    }

    private void Save()
    {
        if (_loading) return;
        var g = _settings.Current.Gaming;
        g.Position = Position;
        g.FontSize = Math.Round(FontSize);
        g.Opacity = Math.Round(Opacity, 2);
        g.ShowOriginal = ShowOriginal;
        g.ClickThrough = ClickThrough;
        g.FadeAfterSeconds = (int)Math.Round(FadeAfterSeconds);
        g.MaxLines = (int)Math.Round(MaxLines);
        g.OffsetY = Math.Round(OffsetY);
        _saver.Schedule(SettingsImpact.Overlay);
    }

    partial void OnPositionChanged(OverlayPosition value) => Save();
    partial void OnFontSizeChanged(double value) => Save();
    partial void OnOpacityChanged(double value) => Save();
    partial void OnShowOriginalChanged(bool value) => Save();
    partial void OnClickThroughChanged(bool value) => Save();
    partial void OnFadeAfterSecondsChanged(double value) => Save();
    partial void OnMaxLinesChanged(double value) => Save();
    partial void OnOffsetYChanged(double value) => Save();
}
