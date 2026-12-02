using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Translator.App.Services;
using Translator.Core.Recognition;
using Translator.Core.Settings;

namespace Translator.App.ViewModels;

public static class Format
{
    public static string Size(long bytes)
    {
        if (bytes <= 0) return "—";
        double v = bytes;
        string[] units = ["Б", "КБ", "МБ", "ГБ"];
        int u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return u >= 2 ? $"{v:0.#} {units[u]}" : $"{v:0} {units[u]}";
    }

    public static string Speed(double bytesPerSecond) => bytesPerSecond <= 0 ? "" : $"{Size((long)bytesPerSecond)}/с";
}

/// <summary>One Whisper model in the catalog with download / verify / delete / select actions.</summary>
public sealed partial class ModelItemViewModel : ObservableObject
{
    private readonly ModelsViewModel _owner;
    private CancellationTokenSource? _cts;

    public ModelItemViewModel(WhisperModelInfo info, ModelsViewModel owner)
    {
        Info = info;
        _owner = owner;
    }

    public WhisperModelInfo Info { get; }
    public string Id => Info.Id;
    public string DisplayName => Info.DisplayName;
    public string Description => Info.Description;
    public bool Recommended => Info.Recommended;
    public string SizeText => Format.Size(Info.SizeBytes);

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StatusText), nameof(CanDownload))] private bool _isInstalled;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StatusText))] private bool _isActive;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StatusText), nameof(CanDownload), nameof(IsBusy))] private bool _isDownloading;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsBusy))] private bool _isVerifying;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _progressText = "";
    [ObservableProperty] private string _speedText = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(StatusText), nameof(HasError))] private string? _error;

    public bool HasError => Error != null;
    public bool IsBusy => IsDownloading || IsVerifying;
    public bool CanDownload => !IsInstalled && !IsDownloading;

    public string StatusText =>
        IsDownloading ? "Загрузка…"
        : IsVerifying ? "Проверка целостности…"
        : Error != null ? "Ошибка"
        : IsActive && IsInstalled ? "Активна"
        : IsInstalled ? "Установлена"
        : "Не установлена";

    [RelayCommand]
    private async Task DownloadAsync()
    {
        if (IsDownloading) return;
        Error = null;
        IsDownloading = true;
        Progress = 0;
        ProgressText = $"0 / {SizeText}";
        SpeedText = "";
        _cts = new CancellationTokenSource();
        var progress = new Progress<DownloadProgress>(p =>
        {
            Progress = p.Percent;
            var total = p.TotalBytes > 0 ? p.TotalBytes : Info.SizeBytes;
            ProgressText = $"{Format.Size(p.BytesReceived)} / {Format.Size(total)}  ·  {p.Percent:0}%";
            SpeedText = Format.Speed(p.BytesPerSecond);
        });
        try
        {
            Log.Info($"Model download started: {Id}");
            await Task.Run(() => _owner.Manager.DownloadAsync(Id, progress, _cts.Token));
            IsInstalled = true;
            Progress = 100;
            Log.Info($"Model download finished: {Id}");
            _owner.OnDownloaded(this);
        }
        catch (OperationCanceledException)
        {
            ProgressText = "Загрузка отменена — её можно продолжить";
            _owner.Toast.Info($"Загрузка «{DisplayName}» отменена");
        }
        catch (Exception ex)
        {
            Log.Error($"Model download failed: {Id}", ex);
            Error = ex.Message;
            _owner.Toast.Error($"Не удалось загрузить модель: {ex.Message}");
        }
        finally
        {
            IsDownloading = false;
            SpeedText = "";
            _cts?.Dispose();
            _cts = null;
            _owner.RaiseChanged();
        }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private async Task VerifyAsync()
    {
        if (!IsInstalled || IsBusy) return;
        Error = null;
        IsVerifying = true;
        Progress = 0;
        ProgressText = "Проверка SHA-256…";
        var progress = new Progress<double>(p =>
        {
            var pct = Math.Clamp(p, 0, 100);
            Progress = pct;
            ProgressText = $"Проверка SHA-256…  {pct:0}%";
        });
        try
        {
            bool ok = await Task.Run(() => _owner.Manager.VerifyAsync(Id, progress));
            if (ok)
            {
                ProgressText = "";
                _owner.Toast.Success($"Модель «{DisplayName}» в порядке");
            }
            else
            {
                Error = "Файл повреждён — удалите и загрузите заново";
                _owner.Toast.Error($"Модель «{DisplayName}» повреждена");
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Verify failed: {Id}", ex);
            Error = ex.Message;
        }
        finally
        {
            IsVerifying = false;
            Progress = 0;
        }
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (!IsInstalled || IsBusy) return;
        bool ok = await _owner.Dialogs.ConfirmAsync("Удалить модель?",
            $"Файл «{Info.FileName}» ({SizeText}) будет удалён с диска. Его можно будет скачать снова.",
            "Удалить", danger: true);
        if (!ok) return;
        try
        {
            _owner.Manager.Delete(Id);
            IsInstalled = _owner.Manager.IsInstalled(Id);
            Error = null;
            _owner.Toast.Info($"Модель «{DisplayName}» удалена");
        }
        catch (Exception ex)
        {
            Log.Error($"Delete failed: {Id}", ex);
            _owner.Toast.Error($"Не удалось удалить: {ex.Message}. Остановите перевод и повторите.");
        }
        _owner.RaiseChanged();
    }

    [RelayCommand]
    private void Select() => _owner.SelectModel(this);
}

/// <summary>Shared catalog of Whisper models (used by Settings and by the first-run onboarding).</summary>
public sealed partial class ModelsViewModel : ObservableObject
{
    private readonly ISettingsService _settings;

    public ModelsViewModel(IModelManager manager, ISettingsService settings, DialogService dialogs, ToastService toast)
    {
        Manager = manager;
        _settings = settings;
        Dialogs = dialogs;
        Toast = toast;
        foreach (var m in manager.Catalog) Items.Add(new ModelItemViewModel(m, this));
        Refresh();
    }

    internal IModelManager Manager { get; }
    internal DialogService Dialogs { get; }
    internal ToastService Toast { get; }

    public ObservableCollection<ModelItemViewModel> Items { get; } = [];

    public string ModelsDirectory => Manager.ModelsDirectory;

    public ModelItemViewModel? ActiveModel => Items.FirstOrDefault(i => i.Id == _settings.Current.Recognition.ModelId);
    public ModelItemViewModel? RecommendedModel => Items.FirstOrDefault(i => i.Recommended) ?? Items.FirstOrDefault();
    public bool IsActiveInstalled => ActiveModel?.IsInstalled == true;
    public string ActiveModelName => ActiveModel?.DisplayName ?? _settings.Current.Recognition.ModelId;
    public bool AnyDownloading => Items.Any(i => i.IsDownloading);

    /// <summary>Raised on the UI thread whenever installation/selection state changes.</summary>
    public event EventHandler? Changed;

    public void Refresh()
    {
        var active = _settings.Current.Recognition.ModelId;
        foreach (var i in Items)
        {
            if (!i.IsDownloading)
            {
                try { i.IsInstalled = Manager.IsInstalled(i.Id); }
                catch (Exception ex) { Log.Warn($"IsInstalled failed for {i.Id}", ex); i.IsInstalled = false; }
            }
            i.IsActive = i.Id == active;
        }
        RaiseChanged();
    }

    internal void RaiseChanged()
    {
        OnPropertyChanged(nameof(ActiveModel));
        OnPropertyChanged(nameof(IsActiveInstalled));
        OnPropertyChanged(nameof(ActiveModelName));
        OnPropertyChanged(nameof(AnyDownloading));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal void SelectModel(ModelItemViewModel item)
    {
        if (_settings.Current.Recognition.ModelId == item.Id) return;
        _settings.Current.Recognition.ModelId = item.Id;
        _settings.Save();
        foreach (var i in Items) i.IsActive = i.Id == item.Id;
        Toast.Success(item.IsInstalled ? $"Активная модель: {item.DisplayName}" : $"Выбрана «{item.DisplayName}» — загрузите её, чтобы начать");
        RaiseChanged();
    }

    internal void OnDownloaded(ModelItemViewModel item)
    {
        // Make the freshly downloaded model active when the current selection is not usable.
        if (!IsActiveInstalled || ActiveModel == null) SelectModel(item);
        Toast.Success($"Модель «{item.DisplayName}» загружена и проверена");
        RaiseChanged();
    }
}
