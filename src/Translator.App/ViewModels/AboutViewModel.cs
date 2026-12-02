using System.Diagnostics;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Translator.App.Services;
using Translator.Core.Recognition;
using Translator.Core.Settings;

namespace Translator.App.ViewModels;

public sealed record TechItem(string Glyph, string Title, string Detail);

public sealed partial class AboutViewModel : ObservableObject, IPageViewModel
{
    private readonly ISettingsService _settings;
    private readonly IModelManager _models;
    private readonly ToastService _toast;

    public AboutViewModel(ISettingsService settings, IModelManager models, ToastService toast, UpdatesViewModel updates)
    {
        Updates = updates;
        _settings = settings;
        _models = models;
        _toast = toast;
    }

    public UpdatesViewModel Updates { get; }
    public string AppName => "AI Translator";
    public string Version
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v == null ? "1.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }
    public string Runtime => $".NET {Environment.Version} · {(Environment.Is64BitProcess ? "x64" : "x86")} · Windows {Environment.OSVersion.Version.Build}";

    public IReadOnlyList<TechItem> Stack { get; } =
    [
        new("", "C# / .NET 10", "Нативное приложение без Python и внешних сервисов распознавания"),
        new("", "WPF", "Интерфейс с Mica/Acrylic, анимациями и тёмной темой"),
        new("", "NAudio · WASAPI", "Захват системного звука (loopback) и микрофона"),
        new("", "Whisper.cpp · Whisper.net", "Локальное распознавание речи на GPU (CUDA / Vulkan) или CPU"),
        new("", "Провайдеры перевода", "Google, DeepL, OpenAI-совместимые, LibreTranslate"),
        new("", "SQLite", "Локальная история переводов с поиском"),
    ];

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

    public string LogsFolder => Log.LogsDirectory;
    public string ModelsFolder => _models.ModelsDirectory;
    public string SettingsFolder => _settings.SettingsDirectory;

    public void OnNavigatedTo()
    {
        OnPropertyChanged(nameof(Hotkeys));
        Updates.Refresh();
    }

    [RelayCommand] private void OpenLogs() => OpenFolder(LogsFolder);
    [RelayCommand] private void OpenModels() => OpenFolder(ModelsFolder);
    [RelayCommand] private void OpenSettings() => OpenFolder(SettingsFolder);

    private void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error($"Open folder failed: {path}", ex);
            _toast.Error("Не удалось открыть папку: " + ex.Message);
        }
    }
}
