using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Translator.App.Services;

namespace Translator.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    public MainViewModel(NavigationService navigation, SessionViewModel session, ToastService toasts, DialogService dialogs,
        OnboardingViewModel onboarding, OverlayController overlay, UpdatesViewModel updates)
    {
        Navigation = navigation;
        Session = session;
        Toasts = toasts;
        Dialogs = dialogs;
        Onboarding = onboarding;
        Overlay = overlay;
        Updates = updates;
        Session.OnboardingRequested += (_, _) => Onboarding.Open();
        navigation.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(NavigationService.CurrentKey))
            {
                var item = NavigationService.Items.FirstOrDefault(i => i.Key == navigation.CurrentKey);
                if (!Equals(SelectedNav, item)) SelectedNav = item;
            }
        };
    }

    public NavigationService Navigation { get; }
    public SessionViewModel Session { get; }
    public ToastService Toasts { get; }
    public DialogService Dialogs { get; }
    public OnboardingViewModel Onboarding { get; }
    public OverlayController Overlay { get; }
    public UpdatesViewModel Updates { get; }
    public IReadOnlyList<NavItem> NavItems => NavigationService.Items;

    [ObservableProperty] private NavItem? _selectedNav;
    [ObservableProperty] private bool _isSidebarCollapsed;
    /// <summary>Set by the window when it is too narrow for the full sidebar.</summary>
    [ObservableProperty] private bool _isNarrow;

    partial void OnSelectedNavChanged(NavItem? value)
    {
        if (value != null) Navigation.Navigate(value.Key);
    }

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarCollapsed = !IsSidebarCollapsed;

    [RelayCommand]
    private void Navigate(PageKey key) => Navigation.Navigate(key);
}
