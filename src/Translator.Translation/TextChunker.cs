namespace Translator.Translation;

/// <summary>Splits long text for endpoints with a per-request size limit.</summary>
internal static class TextChunker
{
    /// <summary>Splits text into pieces no longer than <paramref name="max"/>, preferring sentence, then word boundaries.</summary>
    public static List<string> Split(string text, int max)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(max, 2);
        var result = new List<string>();
        var remaining = text.AsSpan().Trim();
        while (remaining.Length > max)
        {
            var window = remaining[..max];
            var cut = window.LastIndexOfAny(".!?。！？\n");
            if (cut < max / 3)
                cut = window.LastIndexOfAny(" ,;:\t");
            if (cut < max / 3)
                cut = max - 1;
            result.Add(remaining[..(cut + 1)].Trim().ToString());
            remaining = remaining[(cut + 1)..].TrimStart();
        }
        if (remaining.Length > 0 || result.Count == 0)
            result.Add(remaining.ToString());
        return result;
    }

    /// <summary>Joins translated chunks with a single space where needed.</summary>
    public static string Join(IEnumerable<string> parts)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var part in parts)
        {
            if (part.Length == 0)
                continue;
            if (sb.Length > 0 && !char.IsWhiteSpace(sb[^1]))
                sb.Append(' ');
            sb.Append(part);
        }
        return sb.ToString();
    }
}
