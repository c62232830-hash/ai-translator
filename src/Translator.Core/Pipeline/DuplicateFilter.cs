using System.Globalization;
using System.Text;

namespace Translator.Core.Pipeline;

/// <summary>Suppresses the same sentence being shown twice (e.g. echo from mic + loopback in "Both" mode,
/// or Whisper repeating the tail of the previous utterance).</summary>
internal sealed class DuplicateFilter
{
    private readonly TimeSpan _window;
    private readonly LinkedList<(string Key, DateTime At)> _recent = new();
    private readonly object _gate = new();

    public DuplicateFilter(TimeSpan window) => _window = window;

    /// <summary>Returns true if the text was already accepted recently; otherwise records it.</summary>
    public bool IsDuplicate(string text, DateTime nowUtc)
    {
        var key = Normalize(text);
        if (key.Length == 0) return true;
        lock (_gate)
        {
            while (_recent.First is { } first && nowUtc - first.Value.At > _window)
                _recent.RemoveFirst();

            foreach (var (k, _) in _recent)
            {
                if (k == key) return true;
                // Text fully contained in a recent longer sentence (≥ 12 chars) is a re-recognized tail.
                if (key.Length >= 12 && k.Length > key.Length && k.Contains(key, StringComparison.Ordinal)) return true;
            }

            _recent.AddLast((key, nowUtc));
            if (_recent.Count > 32) _recent.RemoveFirst();
            return false;
        }
    }

    public void Clear()
    {
        lock (_gate) _recent.Clear();
    }

    internal static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text.Normalize(NormalizationForm.FormC))
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
            else if (char.IsWhiteSpace(ch) && sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
            else if (cat == UnicodeCategory.OtherLetter) sb.Append(ch);
        }
        return sb.ToString().Trim();
    }
}
