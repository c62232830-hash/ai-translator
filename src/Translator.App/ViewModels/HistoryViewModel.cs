using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Translator.App.Services;
using Translator.Core;
using Translator.Core.History;
using Translator.Core.Settings;

namespace Translator.App.ViewModels;

public sealed partial class HistoryItemViewModel : ObservableObject
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
    private readonly HistoryViewModel _owner;

    public HistoryItemViewModel(HistoryEntry entry, HistoryViewModel owner)
    {
        Entry = entry;
        _owner = owner;
    }

    public HistoryEntry Entry { get; }
    public long Id => Entry.Id;
    public string Original => Entry.OriginalText;
    public string Translation => Entry.TranslatedText;
    public DateTime Local => Entry.TimestampUtc.ToLocalTime();
    public string DateText
    {
        get
        {
            var d = Local.Date;
            if (d == DateTime.Today) return "Сегодня";
            if (d == DateTime.Today.AddDays(-1)) return "Вчера";
            return Local.ToString(d.Year == DateTime.Today.Year ? "d MMMM" : "d MMMM yyyy", Ru);
        }
    }
    public string TimeText => Local.ToString("HH:mm:ss");
    public string LanguagePair => $"{Languages.DisplayName(Entry.SourceLanguage)} → {Languages.DisplayName(Entry.TargetLanguage)}";
    public string SourceGlyph => Entry.AudioSource.Contains("Micro", StringComparison.OrdinalIgnoreCase) ? "" : "";
    public string Meta => string.IsNullOrWhiteSpace(Entry.Provider) ? LanguagePair : $"{LanguagePair}  ·  {Entry.Provider}";

    [RelayCommand]
    private async Task CopyAsync()
    {
        if (await ClipboardHelper.TrySetTextAsync(Translation)) _owner.Toast.Success("Перевод скопирован");
        else _owner.Toast.Error("Буфер обмена занят другим приложением");
    }

    [RelayCommand]
    private async Task CopyBothAsync()
    {
        if (await ClipboardHelper.TrySetTextAsync($"{Original}\n{Translation}")) _owner.Toast.Success("Оригинал и перевод скопированы");
        else _owner.Toast.Error("Буфер обмена занят другим приложением");
    }

    [RelayCommand]
    private Task DeleteAsync() => _owner.DeleteAsync(this);
}

public sealed partial class HistoryViewModel : ObservableObject, IPageViewModel
{
    private const int PageSize = 50;
    private readonly IHistoryRepository _repo;
    private readonly ISettingsService _settings;
    private readonly SettingsSaver _saver;
    private readonly DialogService _dialogs;
    private readonly DispatcherTimer _searchDebounce;
    private readonly DispatcherTimer _liveRefresh;
    private CancellationTokenSource? _loadCts;
    private bool _isVisible;
    private bool _hasMore = true;

    public HistoryViewModel(IHistoryRepository repo, ISettingsService settings, SettingsSaver saver, DialogService dialogs,
        ToastService toast, SessionViewModel session)
    {
        _repo = repo;
        _settings = settings;
        _saver = saver;
        _dialogs = dialogs;
        Toast = toast;
        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _searchDebounce.Tick += async (_, _) => { _searchDebounce.Stop(); await ReloadAsync(); };
        _liveRefresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _liveRefresh.Tick += async (_, _) => { _liveRefresh.Stop(); await ReloadAsync(); };
        session.PropertyChanged += OnSessionChanged;
        _saveHistory = settings.Current.General.SaveHistory;
    }

    internal ToastService Toast { get; }

    public ObservableCollection<HistoryItemViewModel> Items { get; } = [];

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(CountText))] private int _totalCount;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsEmpty))] private bool _isLoading;
    [ObservableProperty] private bool _saveHistory;

    public bool IsEmpty => !IsLoading && Items.Count == 0;
    public bool IsSearching => !string.IsNullOrWhiteSpace(SearchText);
    public string EmptyTitle => IsSearching ? "Ничего не найдено" : "История пуста";
    public string EmptyText => IsSearching
        ? "Попробуйте изменить запрос — поиск идёт по оригиналу и переводу."
        : SaveHistory ? "Здесь появятся все переведённые фразы. Начните перевод на главной странице."
                      : "Сохранение истории выключено. Включите переключатель выше, чтобы фразы сохранялись.";
    public string CountText => TotalCount == 0 ? "" : IsSearching ? $"Найдено: {TotalCount}" : $"Всего записей: {TotalCount}";

    public void OnNavigatedTo()
    {
        _isVisible = true;
        SaveHistory = _settings.Current.General.SaveHistory;
        _ = ReloadAsync();
    }

    public void OnNavigatedFrom() => _isVisible = false;

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        // New final lines are saved by the pipeline; refresh the first page when the user looks at it.
        if (e.PropertyName == nameof(SessionViewModel.LastTime) && _isVisible && Items.Count <= PageSize && SaveHistory)
        {
            _liveRefresh.Stop();
            _liveRefresh.Start();
        }
    }

    partial void OnSearchTextChanged(string value)
    {
        OnPropertyChanged(nameof(IsSearching));
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    partial void OnSaveHistoryChanged(bool value)
    {
        OnPropertyChanged(nameof(EmptyText));
        if (_settings.Current.General.SaveHistory == value) return;
        _settings.Current.General.SaveHistory = value;
        _saver.Schedule();
        Toast.Info(value ? "История будет сохраняться" : "Новые фразы больше не сохраняются в историю");
    }

    public async Task ReloadAsync()
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        IsLoading = true;
        try
        {
            var q = string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim();
            var countTask = _repo.CountAsync(q, cts.Token);
            var pageTask = _repo.SearchAsync(q, 0, PageSize, cts.Token);
            await Task.WhenAll(countTask, pageTask);
            if (cts.IsCancellationRequested) return;
            Items.Clear();
            foreach (var e in pageTask.Result) Items.Add(new HistoryItemViewModel(e, this));
            TotalCount = countTask.Result;
            _hasMore = Items.Count < TotalCount;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error("History load failed", ex);
            Toast.Error("Не удалось загрузить историю: " + ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts)) IsLoading = false;
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(EmptyTitle));
            OnPropertyChanged(nameof(EmptyText));
        }
    }

    [RelayCommand]
    public async Task LoadMoreAsync()
    {
        if (IsLoading || !_hasMore) return;
        IsLoading = true;
        try
        {
            var q = string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim();
            var page = await _repo.SearchAsync(q, Items.Count, PageSize);
            var known = Items.Select(i => i.Id).ToHashSet();
            foreach (var e in page) if (known.Add(e.Id)) Items.Add(new HistoryItemViewModel(e, this));
            _hasMore = page.Count == PageSize;
        }
        catch (Exception ex)
        {
            Log.Error("History paging failed", ex);
        }
        finally { IsLoading = false; }
    }

    [RelayCommand]
    private void ClearSearch() => SearchText = "";

    internal async Task DeleteAsync(HistoryItemViewModel item)
    {
        try
        {
            await _repo.DeleteAsync(item.Id);
            Items.Remove(item);
            TotalCount = Math.Max(0, TotalCount - 1);
            Toast.Info("Запись удалена");
        }
        catch (Exception ex)
        {
            Log.Error("History delete failed", ex);
            Toast.Error("Не удалось удалить запись: " + ex.Message);
        }
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand]
    private async Task ClearAllAsync()
    {
        if (TotalCount == 0 && Items.Count == 0) { Toast.Info("История уже пуста"); return; }
        var ok = await _dialogs.ConfirmAsync("Очистить всю историю?",
            $"Будут безвозвратно удалены все сохранённые переводы ({TotalCount}). Это действие нельзя отменить.",
            "Очистить всё", danger: true);
        if (!ok) return;
        try
        {
            await _repo.ClearAsync();
            Items.Clear();
            TotalCount = 0;
            Toast.Success("История очищена");
        }
        catch (Exception ex)
        {
            Log.Error("History clear failed", ex);
            Toast.Error("Не удалось очистить историю: " + ex.Message);
        }
        OnPropertyChanged(nameof(IsEmpty));
    }
}
