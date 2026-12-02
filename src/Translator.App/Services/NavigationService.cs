using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Translator.App.ViewModels;

namespace Translator.App.Services;

public enum PageKey { Home, Transcript, Gaming, History, Settings, About }

public interface IPageViewModel
{
    /// <summary>Called on the UI thread each time the page becomes visible.</summary>
    void OnNavigatedTo() { }
    void OnNavigatedFrom() { }
}

public sealed record NavItem(PageKey Key, string Title, string Glyph);

/// <summary>Resolves page view models from DI and tracks the current page; the view animates the transition.</summary>
public sealed partial class NavigationService(IServiceProvider services) : ObservableObject
{
    public static readonly IReadOnlyList<NavItem> Items =
    [
        new(PageKey.Home, "Главная", ""),
        new(PageKey.Transcript, "Переводчик", ""),
        new(PageKey.Gaming, "Gaming Mode", ""),
        new(PageKey.History, "История", ""),
        new(PageKey.Settings, "Настройки", ""),
        new(PageKey.About, "О программе", ""),
    ];

    [ObservableProperty] private PageKey _currentKey = (PageKey)(-1);
    [ObservableProperty] private object? _currentPage;

    /// <summary>Optional sub-section to scroll to (e.g. "models" on the settings page).</summary>
    public string? PendingAnchor { get; set; }

    public void Navigate(PageKey key, string? anchor = null)
    {
        PendingAnchor = anchor;
        if (key == CurrentKey && CurrentPage != null)
        {
            if (anchor != null && CurrentPage is SettingsViewModel s) s.ScrollToAnchor(anchor);
            return;
        }
        (CurrentPage as IPageViewModel)?.OnNavigatedFrom();
        object page = key switch
        {
            PageKey.Home => services.GetRequiredService<HomeViewModel>(),
            PageKey.Transcript => services.GetRequiredService<TranscriptViewModel>(),
            PageKey.Gaming => services.GetRequiredService<GamingViewModel>(),
            PageKey.History => services.GetRequiredService<HistoryViewModel>(),
            PageKey.Settings => services.GetRequiredService<SettingsViewModel>(),
            PageKey.About => services.GetRequiredService<AboutViewModel>(),
            _ => throw new ArgumentOutOfRangeException(nameof(key)),
        };
        CurrentKey = key;
        CurrentPage = page;
        (page as IPageViewModel)?.OnNavigatedTo();
    }
}
