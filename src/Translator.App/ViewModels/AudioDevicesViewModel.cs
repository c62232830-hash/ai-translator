using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Translator.App.Services;
using Translator.Core.Audio;
using Translator.Core.Settings;

namespace Translator.App.ViewModels;

/// <summary>A device choice; Id == null means "system default device".</summary>
public sealed record DeviceOption(string? Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>Shared audio source + device selection (Home and Settings bind to the same instance).</summary>
public sealed partial class AudioDevicesViewModel : ObservableObject
{
    private readonly IAudioDeviceService _devices;
    private readonly ISettingsService _settings;
    private readonly SettingsSaver _saver;
    private readonly ToastService _toast;
    private bool _loading;

    public AudioDevicesViewModel(IAudioDeviceService devices, ISettingsService settings, SettingsSaver saver, ToastService toast)
    {
        _devices = devices;
        _settings = settings;
        _saver = saver;
        _toast = toast;
        _devices.DevicesChanged += (_, _) => Application.Current?.Dispatcher.BeginInvoke(() => Refresh());
        Refresh();
    }

    public ObservableCollection<DeviceOption> Microphones { get; } = [];
    public ObservableCollection<DeviceOption> Loopbacks { get; } = [];

    [ObservableProperty] private DeviceOption? _selectedMicrophone;
    [ObservableProperty] private DeviceOption? _selectedLoopback;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsSystem), nameof(IsMicrophone), nameof(IsBoth), nameof(UsesMicrophone), nameof(UsesLoopback), nameof(SourceText))]
    private CaptureSource _source;

    public bool IsSystem { get => Source == CaptureSource.System; set { if (value) Source = CaptureSource.System; } }
    public bool IsMicrophone { get => Source == CaptureSource.Microphone; set { if (value) Source = CaptureSource.Microphone; } }
    public bool IsBoth { get => Source == CaptureSource.Both; set { if (value) Source = CaptureSource.Both; } }
    public bool UsesMicrophone => Source != CaptureSource.System;
    public bool UsesLoopback => Source != CaptureSource.Microphone;

    public string SourceText => Source switch
    {
        CaptureSource.System => "Системный звук",
        CaptureSource.Microphone => "Микрофон",
        _ => "Системный звук + микрофон",
    };

    public string ActiveDeviceText
    {
        get
        {
            var parts = new List<string>();
            if (UsesLoopback) parts.Add(SelectedLoopback?.Id == null ? (_devices.GetDefault(AudioDeviceKind.SystemLoopback)?.Name ?? "Устройство вывода по умолчанию") : SelectedLoopback.Name);
            if (UsesMicrophone) parts.Add(SelectedMicrophone?.Id == null ? (_devices.GetDefault(AudioDeviceKind.Microphone)?.Name ?? "Микрофон по умолчанию") : SelectedMicrophone.Name);
            return string.Join(" + ", parts);
        }
    }

    public void Refresh()
    {
        _loading = true;
        try
        {
            var a = _settings.Current.Audio;
            Source = a.Source;
            Fill(Microphones, AudioDeviceKind.Microphone, "Микрофон по умолчанию");
            Fill(Loopbacks, AudioDeviceKind.SystemLoopback, "Динамики по умолчанию");
            SelectedMicrophone = Microphones.FirstOrDefault(d => d.Id == a.MicrophoneDeviceId) ?? Microphones.FirstOrDefault();
            SelectedLoopback = Loopbacks.FirstOrDefault(d => d.Id == a.LoopbackDeviceId) ?? Loopbacks.FirstOrDefault();
        }
        finally { _loading = false; }
        OnPropertyChanged(nameof(ActiveDeviceText));
    }

    private void Fill(ObservableCollection<DeviceOption> target, AudioDeviceKind kind, string defaultLabel)
    {
        IReadOnlyList<AudioDeviceInfo> list;
        AudioDeviceInfo? def;
        try
        {
            list = _devices.GetDevices(kind);
            def = _devices.GetDefault(kind);
        }
        catch (Exception ex)
        {
            Log.Error($"Device enumeration failed ({kind})", ex);
            list = [];
            def = null;
        }
        target.Clear();
        target.Add(new DeviceOption(null, def != null ? $"{defaultLabel} ({def.Name})" : defaultLabel));
        foreach (var d in list) target.Add(new DeviceOption(d.Id, d.Name));
    }

    [RelayCommand]
    private void RefreshDevices()
    {
        Refresh();
        _toast.Info($"Найдено устройств: {Microphones.Count - 1} микрофон(ов), {Loopbacks.Count - 1} вывод(ов)");
    }

    partial void OnSourceChanged(CaptureSource value)
    {
        OnPropertyChanged(nameof(ActiveDeviceText));
        if (_loading) return;
        _settings.Current.Audio.Source = value;
        _saver.Schedule(SettingsImpact.Pipeline);
    }

    partial void OnSelectedMicrophoneChanged(DeviceOption? value)
    {
        OnPropertyChanged(nameof(ActiveDeviceText));
        if (_loading || value == null) return;
        _settings.Current.Audio.MicrophoneDeviceId = value.Id;
        _saver.Schedule(SettingsImpact.Pipeline);
    }

    partial void OnSelectedLoopbackChanged(DeviceOption? value)
    {
        OnPropertyChanged(nameof(ActiveDeviceText));
        if (_loading || value == null) return;
        _settings.Current.Audio.LoopbackDeviceId = value.Id;
        _saver.Schedule(SettingsImpact.Pipeline);
    }
}
