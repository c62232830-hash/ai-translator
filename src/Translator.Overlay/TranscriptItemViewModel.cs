using System.ComponentModel;
using System.Runtime.CompilerServices;
using Translator.Core.Pipeline;

namespace Translator.Overlay;

/// <summary>
/// One transcript line in the overlay. Partials and the final result share <see cref="Id"/> and are
/// applied in place through <see cref="Update"/>; only properties whose value changed raise notifications.
/// </summary>
public sealed class TranscriptItemViewModel : INotifyPropertyChanged
{
    private string _mainText = string.Empty;
    private string? _secondaryText;
    private string? _errorText;
    private bool _isTranslating;
    private bool _isFinal;
    private bool _isLowConfidence;
    private bool _isCurrent;

    public TranscriptItemViewModel(TranscriptLine line)
    {
        Id = line.Id;
        Update(line);
    }

    public long Id { get; }

    /// <summary>Translation when available, otherwise the recognized original.</summary>
    public string MainText { get => _mainText; private set => Set(ref _mainText, value); }

    /// <summary>The original text, present only when <see cref="MainText"/> shows a translation.</summary>
    public string? SecondaryText
    {
        get => _secondaryText;
        private set { if (Set(ref _secondaryText, value)) OnPropertyChanged(nameof(HasSecondary)); }
    }

    public bool HasSecondary => !string.IsNullOrEmpty(_secondaryText);

    public string? ErrorText
    {
        get => _errorText;
        private set { if (Set(ref _errorText, value)) OnPropertyChanged(nameof(HasError)); }
    }

    public bool HasError => !string.IsNullOrEmpty(_errorText);

    public bool IsTranslating { get => _isTranslating; private set => Set(ref _isTranslating, value); }
    public bool IsFinal { get => _isFinal; private set => Set(ref _isFinal, value); }
    public bool IsLowConfidence { get => _isLowConfidence; private set => Set(ref _isLowConfidence, value); }

    /// <summary>The newest line in the view; highlighted while older ones are dimmed.</summary>
    public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }

    public void Update(TranscriptLine line)
    {
        bool hasTranslation = !string.IsNullOrWhiteSpace(line.Translation);
        MainText = hasTranslation ? line.Translation!.Trim() : line.Original.Trim();
        SecondaryText = hasTranslation ? line.Original.Trim() : null;
        ErrorText = string.IsNullOrWhiteSpace(line.TranslationError) ? null : line.TranslationError!.Trim();
        IsTranslating = line.IsTranslating;
        IsFinal = line.IsFinal;
        IsLowConfidence = line.IsLowConfidence;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
