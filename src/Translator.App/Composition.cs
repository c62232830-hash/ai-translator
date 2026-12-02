using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;
using Translator.App.Services;
using Translator.App.ViewModels;
using Translator.Audio;
using Translator.Core.Audio;
using Translator.Core.History;
using Translator.Core.Pipeline;
using Translator.Core.Recognition;
using Translator.Core.Settings;
using Translator.Core.Translation;
using Translator.History;
using Translator.Overlay;
using Translator.Recognition;
using Translator.Settings;
using Translator.Translation;
using Translator.Updates;

namespace Translator.App;

/// <summary>Composition root: wires the concrete modules behind the Core contracts. Everything is a singleton
/// (one live session per process); must be built on the UI thread (HotkeyService / OverlayService create HWNDs).</summary>
public static class Composition
{
    public static ServiceProvider Build()
    {
        var s = new ServiceCollection();

        // ---- modules ----
        s.AddSingleton<ISettingsService>(_ =>
        {
            var settings = new JsonSettingsService();
            settings.Load();
            return settings;
        });
        s.AddSingleton(_ => new HttpClient { Timeout = TimeSpan.FromSeconds(60) });
        s.AddSingleton<IAudioDeviceService, AudioDeviceService>();
        s.AddSingleton<IAudioCaptureService, AudioCaptureService>();
        s.AddSingleton<ISpeechRecognizer, WhisperRecognizer>();
        s.AddSingleton<IModelManager>(_ => new ModelManager());
        s.AddSingleton<ITranslationService>(sp => new TranslationService(sp.GetRequiredService<ISettingsService>(), sp.GetRequiredService<HttpClient>()));
        s.AddSingleton<IHistoryRepository>(_ => new SqliteHistoryRepository());
        s.AddSingleton<ITranslationPipeline>(sp =>
        {
            var pipeline = new TranslationPipeline(
                sp.GetRequiredService<IAudioCaptureService>(),
                sp.GetRequiredService<ISpeechRecognizer>(),
                sp.GetRequiredService<IModelManager>(),
                sp.GetRequiredService<ITranslationService>(),
                sp.GetRequiredService<IHistoryRepository>(),
                sp.GetRequiredService<ISettingsService>());
            pipeline.Diagnostic += (_, message) => Log.Info("[pipeline] " + message);
            pipeline.StatusChanged += (_, st) => Log.Info($"[pipeline] state {st.State}: {st.Message}{(st.Error is null ? "" : " | " + st.Error)}");
            return pipeline;
        });
        s.AddSingleton(sp => new OverlayService(sp.GetRequiredService<ISettingsService>(), sp.GetRequiredService<ITranslationPipeline>()));
        s.AddSingleton(_ => new HotkeyService());
        s.AddSingleton(_ => new UpdateService());

        // ---- app services ----
        s.AddSingleton<ToastService>();
        s.AddSingleton<DialogService>();
        s.AddSingleton<NavigationService>();
        s.AddSingleton<OverlayController>();
        s.AddSingleton<SettingsSaver>();
        s.AddSingleton<HotkeyCoordinator>();
        s.AddSingleton<TrayService>();
        s.AddSingleton<RecognitionInfo>();

        // ---- view models ----
        s.AddSingleton<ModelsViewModel>();
        s.AddSingleton<SessionViewModel>();
        s.AddSingleton<LanguagesViewModel>();
        s.AddSingleton<AudioDevicesViewModel>();
        s.AddSingleton<OnboardingViewModel>();
        s.AddSingleton<MainViewModel>();
        s.AddSingleton<HomeViewModel>();
        s.AddSingleton<TranscriptViewModel>();
        s.AddSingleton<GamingViewModel>();
        s.AddSingleton<HistoryViewModel>();
        s.AddSingleton<SettingsViewModel>();
        s.AddSingleton<AboutViewModel>();
        s.AddSingleton<UpdatesViewModel>();

        return s.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = false });
    }
}
