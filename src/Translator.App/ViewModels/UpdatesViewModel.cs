using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Translator.App.Services;
using Translator.Core.Recognition;
using Translator.Core.Settings;
using Translator.Updates;

namespace Translator.App.ViewModels;

public enum UpdatePhase { None, Available, Downloading, ReadyToInstall, Installing }

/// <summary>Auto-update UI state shared by the main-window banner, the sidebar badge, the tray and the "О программе" page.
/// All members are used on the UI thread.</summary>
public sealed partial class UpdatesViewModel : ObservableObject
{
    private readonly UpdateService _service;
    private readonly ISettingsService _settings;
    private readonly SettingsSaver _saver;
    private readonly ToastService _toast;
    private readonly DialogService _dialogs;
    private readonly TrayService _tray;
    private CancellationTokenSource? _downloadCts;
    private string? _installerPath;

    public UpdatesViewModel(UpdateService service, ISettingsService settings, SettingsSaver saver, ToastService toast,
        DialogService dialogs, TrayService tray)
    {
        _service = service;
        _settings = settings;
        _saver = saver;
        _toast = toast;
        _dialogs = dialogs;
        _tray = tray;
        _tray.UpdateBalloonClicked += (_, _) => IsBannerVisible = Available != null;
    }

    public string CurrentVersion => Format(_service.CurrentVersion);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate), nameof(AvailableVersion), nameof(ReleaseNotes), nameof(ReleaseDateText),
        nameof(SizeText), nameof(BannerTitle))]
    private UpdateInfo? _available;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAvailablePhase), nameof(IsDownloading), nameof(IsReadyToInstall), nameof(IsBusy), nameof(BannerTitle))]
    private UpdatePhase _phase;

    [ObservableProperty] private bool _isBannerVisible;
    [ObservableProperty] private bool _isNotesExpanded;
    [ObservableProperty] private bool _isChecking;
    [ObservableProperty] private double _downloadPercent;
    [ObservableProperty] private string _downloadDetail = "";
    /// <summary>Result line of the last check on the "О программе" page.</summary>
    [ObservableProperty] private string _checkStatus = "";

    public bool HasUpdate => Available != null;
    public bool IsAvailablePhase => Phase == UpdatePhase.Available;
    public bool IsDownloading => Phase == UpdatePhase.Downloading;
    public bool IsReadyToInstall => Phase == UpdatePhase.ReadyToInstall;
    public bool IsBusy => Phase is UpdatePhase.Downloading or UpdatePhase.Installing;

    public string AvailableVersion => Available == null ? "" : Format(Available.Version);
    public string BannerTitle => Phase switch
    {
        UpdatePhase.Downloading => $"Загрузка версии {AvailableVersion}…",
        UpdatePhase.ReadyToInstall => $"Версия {AvailableVersion} загружена и готова к установке",
        UpdatePhase.Installing => "Запуск установщика…",
        _ => $"Доступна версия {AvailableVersion}",
    };
    public string ReleaseNotes => Available == null ? "" : CleanMarkdown(Available.ReleaseNotes);
    public string ReleaseDateText => Available == null ? "" :
        "Опубликовано " + Available.PublishedAt.ToLocalTime().ToString("d MMMM yyyy", Ru);
    public string SizeText => Available is { Size: > 0 } a ? $"{a.Size / 1048576.0:0.#} МБ" : "";

    public bool AutoCheck
    {
        get => _settings.Current.General.CheckForUpdates;
        set
        {
            if (_settings.Current.General.CheckForUpdates == value) return;
            _settings.Current.General.CheckForUpdates = value;
            _saver.Schedule();
            OnPropertyChanged();
        }
    }

    public string LastCheckText
    {
        get
        {
            var last = _settings.Current.General.LastUpdateCheckUtc;
            if (last == null) return "Проверка ещё не выполнялась";
            var local = DateTime.SpecifyKind(last.Value, DateTimeKind.Utc).ToLocalTime();
            var day = local.Date == DateTime.Today ? "сегодня" : local.Date == DateTime.Today.AddDays(-1) ? "вчера" : local.ToString("d MMMM", Ru);
            return $"Последняя проверка: {day} в {local:HH:mm}";
        }
    }

    /// <summary>Called when the UI settings are reloaded elsewhere (e.g. after a reset).</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(AutoCheck));
        OnPropertyChanged(nameof(LastCheckText));
    }

    // ---------------- checking ----------------

    /// <summary>Background check on startup: silent on errors, respects the interval and the skipped version.</summary>
    public async Task StartupCheckAsync(TimeSpan delay)
    {
        try
        {
            await Task.Delay(delay);
            try { await Task.Run(_service.CleanupOldDownloads); }
            catch (Exception ex) { Log.Warn("Update cleanup failed", ex); }

            if (!UpdateService.ShouldAutoCheck(_settings.Current.General, DateTime.UtcNow)) return;
            var info = await CheckCoreAsync();
            if (info == null) return;
            if (string.Equals(_settings.Current.General.SkippedUpdateVersion, Format(info.Version), StringComparison.OrdinalIgnoreCase) ||
                string.Equals(_settings.Current.General.SkippedUpdateVersion, info.Tag, StringComparison.OrdinalIgnoreCase))
            {
                Log.Info($"Update {info.Tag} available but skipped by the user");
                return;
            }
            Offer(info, notifyTray: true);
        }
        catch (Exception ex)
        {
            Log.Warn("Automatic update check failed", ex);
        }
    }

    [RelayCommand]
    private async Task CheckNowAsync()
    {
        if (IsChecking || IsBusy) return;
        CheckStatus = "Проверка…";
        try
        {
            var info = await CheckCoreAsync();
            if (info == null)
            {
                CheckStatus = "Установлена последняя версия";
                _toast.Success($"Установлена последняя версия ({CurrentVersion})");
                if (Phase == UpdatePhase.Available) { Phase = UpdatePhase.None; Available = null; IsBannerVisible = false; }
                return;
            }
            CheckStatus = $"Доступна версия {Format(info.Version)}";
            Offer(info, notifyTray: false); // a manual check ignores SkippedUpdateVersion
        }
        catch (Exception ex)
        {
            Log.Warn("Manual update check failed", ex);
            CheckStatus = "Не удалось проверить обновления";
            _toast.Show(Message(ex), ToastKind.Error, "Проверка обновлений", "Повторить", () => _ = CheckNowAsync());
        }
    }

    private async Task<UpdateInfo?> CheckCoreAsync()
    {
        IsChecking = true;
        try
        {
            var info = await _service.CheckAsync();
            _settings.Current.General.LastUpdateCheckUtc = DateTime.UtcNow;
            _saver.Schedule();
            OnPropertyChanged(nameof(LastCheckText));
            Log.Info(info == null ? "Update check: up to date" : $"Update check: {info.Tag} available");
            return info;
        }
        finally { IsChecking = false; }
    }

    private void Offer(UpdateInfo info, bool notifyTray)
    {
        if (IsBusy) return;
        if (Available?.Version != info.Version) { _installerPath = null; Phase = UpdatePhase.Available; }
        else if (Phase == UpdatePhase.None) Phase = UpdatePhase.Available;
        Available = info;
        IsNotesExpanded = false;
        IsBannerVisible = true;

        if (notifyTray && Application.Current?.MainWindow is { } w && (!w.IsVisible || w.WindowState == WindowState.Minimized))
            _tray.NotifyUpdate(AvailableVersion);
    }

    // ---------------- banner actions ----------------

    [RelayCommand] private void ToggleNotes() => IsNotesExpanded = !IsNotesExpanded;

    [RelayCommand] private void DismissBanner() => IsBannerVisible = false;

    [RelayCommand] private void ShowBanner() { if (Available != null) IsBannerVisible = true; }

    [RelayCommand]
    private void SkipVersion()
    {
        if (Available == null || IsBusy) return;
        _settings.Current.General.SkippedUpdateVersion = AvailableVersion;
        _saver.Schedule();
        _toast.Info($"Версия {AvailableVersion} пропущена. Её можно установить позже через «О программе».");
        IsBannerVisible = false;
        Available = null;
        Phase = UpdatePhase.None;
        _installerPath = null;
    }

    [RelayCommand]
    private void OpenReleasePage()
    {
        if (Available == null) return;
        try { Process.Start(new ProcessStartInfo(Available.ReleasePage.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) { _toast.Error("Не удалось открыть страницу: " + ex.Message); }
    }

    // ---------------- download & install ----------------

    [RelayCommand]
    private async Task UpdateAsync()
    {
        if (Available == null || IsBusy) return;
        if (Phase == UpdatePhase.ReadyToInstall && _installerPath != null && File.Exists(_installerPath))
        {
            await ConfirmInstallAsync();
            return;
        }

        var info = Available;
        _downloadCts?.Dispose();
        _downloadCts = new CancellationTokenSource();
        DownloadPercent = 0;
        DownloadDetail = SizeText.Length > 0 ? $"0 из {SizeText}" : "Подключение…";
        Phase = UpdatePhase.Downloading;
        IsBannerVisible = true;
        var progress = new Progress<DownloadProgress>(p =>
        {
            DownloadPercent = Math.Clamp(p.Percent, 0, 100);
            var total = p.TotalBytes > 0 ? p.TotalBytes : info.Size;
            var done = $"{p.BytesReceived / 1048576.0:0.0} из {total / 1048576.0:0.0} МБ";
            DownloadDetail = p.BytesPerSecond > 0 ? $"{done} · {FormatSpeed(p.BytesPerSecond)}" : done;
        });
        try
        {
            _installerPath = await _service.DownloadAsync(info, progress, _downloadCts.Token);
            Log.Info($"Update {info.Tag} downloaded to {_installerPath}");
            Phase = UpdatePhase.ReadyToInstall;
            await ConfirmInstallAsync();
        }
        catch (OperationCanceledException) when (_downloadCts.IsCancellationRequested)
        {
            Phase = UpdatePhase.Available;
            _toast.Info("Загрузка обновления отменена");
        }
        catch (Exception ex)
        {
            Log.Error("Update download failed", ex);
            Phase = UpdatePhase.Available;
            _toast.Show(Message(ex), ToastKind.Error, "Не удалось загрузить обновление", "Повторить", () => _ = UpdateAsync());
        }
    }

    [RelayCommand]
    private void CancelDownload() => _downloadCts?.Cancel();

    private async Task ConfirmInstallAsync()
    {
        if (_installerPath == null) return;
        bool ok = await _dialogs.ConfirmAsync(
            "Установить сейчас?",
            $"Программа перезапустится: AI Translator закроется, установится версия {AvailableVersion} и запустится снова. " +
            "Windows может запросить разрешение на установку.",
            "Установить сейчас", "Позже", glyph: "");
        if (!ok)
        {
            Phase = UpdatePhase.ReadyToInstall;
            return;
        }

        Phase = UpdatePhase.Installing;
        try
        {
            UpdateService.StartInstaller(_installerPath);
        }
        catch (OperationCanceledException ex)
        {
            Phase = UpdatePhase.ReadyToInstall;
            _toast.Warning(Message(ex), "Установка отменена");
            return;
        }
        catch (Exception ex)
        {
            Log.Error("Starting the installer failed", ex);
            Phase = UpdatePhase.ReadyToInstall;
            _toast.Show(Message(ex), ToastKind.Error, "Не удалось запустить установщик", "Повторить", () => _ = ConfirmInstallAsync());
            return;
        }

        Log.Info($"Installer for {Available?.Tag} started; shutting down for the update");
        // The installer relaunches the new version itself: stop the pipeline, flush settings, dispose tray/overlay, exit.
        if (Application.Current is App app) await app.ExitAsync();
        else Application.Current?.Shutdown();
    }

    /// <summary>Diagnostics only (<c>--screenshot-tour</c>): shows the banner for a sample release without
    /// downloading anything. Never called in normal runs.</summary>
    internal void ShowPreview(UpdateInfo sample, bool expandNotes)
    {
        Available = sample;
        Phase = UpdatePhase.Available;
        IsNotesExpanded = expandNotes;
        IsBannerVisible = true;
    }

    internal void ClearPreview()
    {
        IsBannerVisible = false;
        IsNotesExpanded = false;
        Available = null;
        Phase = UpdatePhase.None;
    }

    // ---------------- helpers ----------------

    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    private static string Format(Version v) => $"{v.Major}.{v.Minor}.{Math.Max(v.Build, 0)}";

    private static string FormatSpeed(double bps) =>
        bps >= 1048576 ? $"{bps / 1048576:0.0} МБ/с" : $"{bps / 1024:0} КБ/с";

    private static string Message(Exception ex) =>
        string.IsNullOrWhiteSpace(ex.Message) ? "Неизвестная ошибка" : ex.Message;

    /// <summary>Release notes are GitHub markdown; the banner shows them as plain readable text.</summary>
    internal static string CleanMarkdown(string? md)
    {
        if (string.IsNullOrWhiteSpace(md)) return "Описание изменений не опубликовано.";
        var lines = md.Replace("\r\n", "\n").Split('\n').Select(l =>
        {
            var s = l.TrimEnd();
            s = Regex.Replace(s, @"^\s{0,3}#{1,6}\s*", "");                 // headings
            s = Regex.Replace(s, @"^(\s*)[-*+]\s+", "$1• ");                 // bullets
            s = Regex.Replace(s, @"!\[[^\]]*\]\([^)]*\)", "");               // images
            s = Regex.Replace(s, @"\[([^\]]+)\]\([^)]*\)", "$1");            // links
            s = Regex.Replace(s, @"(\*\*|__)(.+?)\1", "$2");                 // bold
            s = Regex.Replace(s, @"(?<![\w*])[*_](?!\s)(.+?)(?<!\s)[*_](?![\w*])", "$1"); // italic
            s = s.Replace("`", "");
            return s;
        });
        var text = Regex.Replace(string.Join("\n", lines), @"\n{3,}", "\n\n").Trim();
        return text.Length > 4000 ? text[..4000] + "…" : text;
    }
}
