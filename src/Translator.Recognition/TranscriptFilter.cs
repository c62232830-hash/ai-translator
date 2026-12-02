using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Translator.Recognition;

/// <summary>
/// Cleans Whisper output: removes non-speech annotations, typical silence hallucinations
/// (subtitle credits, "thanks for watching"), collapses repetition loops and normalizes whitespace.
/// </summary>
public static partial class TranscriptFilter
{
    /// <summary>
    /// Phrases Whisper invents on silence/noise (learned from subtitle credits). Removed wherever they appear.
    /// Words are lower-case and separated by single spaces; any punctuation/spacing may appear between them.
    /// </summary>
    private static readonly string[] CreditPhrases =
    [
        "субтитры сделал dimatorzok", "субтитры делал dimatorzok", "субтитры создавал dimatorzok", "dimatorzok",
        "редактор субтитров а синецкая", "корректор а кулакова", "корректор а егорова",
        "субтитры подготовлены*", "субтитры by*", "субтитры от*",
        "продолжение следует", "subtitles by*", "captions by*", "amara org",
        "untertitel im auftrag des zdf", "untertitel der amara org community", "untertitelung des zdf",
        "sous titrage st 501", "sous titres réalisés par la communauté d amara org",
        "subtítulos realizados por la comunidad de amara org", "napisy stworzone przez społeczność amara org",
        "ご視聴ありがとうございました", "チャンネル登録をお願いします",
        "请不吝点赞 订阅 转发 打赏支持明镜与点点栏目", "字幕由amara org社区提供",
    ];

    /// <summary>Short phrases that are real speech in context but are typical hallucinations when they are the whole output.</summary>
    private static readonly HashSet<string> StandaloneHallucinations = new(StringComparer.Ordinal)
    {
        "thank you", "thank you very much", "thanks", "bye", "bye bye", "you", "okay", "oh", "uh", "um", "hmm", "so",
        "спасибо", "спасибо большое", "пока", "до свидания", "угу", "ага", "м", "мм", "э", "ну",
        "danke", "danke schön", "merci", "gracias", "dziękuję", "дякую",
        "thank you for watching", "thanks for watching", "thank you so much for watching", "please subscribe",
        "спасибо за просмотр", "благодарю за просмотр", "спасибо за внимание", "подписывайтесь на канал",
        "ставьте лайки и подписывайтесь", "gracias por ver el video",
    };

    private static readonly Regex CreditRegex = BuildCreditRegex();

    private static readonly string[] SoundWords =
    [
        "music", "musique", "musik", "música", "applause", "laughter", "laughs", "silence", "noise", "inaudible",
        "blank_audio", "blank audio", "sound", "sighs", "coughs", "beep", "static", "background", "no speech",
        "музыка", "музыкальная", "аплодисменты", "смех", "тишина", "шум", "неразборчиво", "звук", "вздох", "кашель",
        "музика", "оплески", "сміх", "音楽", "音乐", "拍手",
    ];

    /// <summary>Returns cleaned text, or null when nothing meaningful remains.</summary>
    public static string? Clean(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        var text = BracketedRegex().Replace(raw, " ");
        text = ParenthesizedRegex().Replace(text, m => IsSoundAnnotation(m.Groups[1].Value) ? " " : m.Value);
        text = text.Replace('♪', ' ').Replace('♫', ' ').Replace("🎵", " ");
        text = NormalizeWhitespace(text);

        text = RemoveCredits(text);
        text = CollapseRepeatedSentences(text);
        text = CollapseRepeatedWords(text);
        text = NormalizeWhitespace(text).Trim(' ', '-', '—', '–', ',', ';', ':');

        if (!text.Any(char.IsLetterOrDigit)) return null;
        return text;
    }

    /// <summary>True when the text alone is a typical hallucination ("Thank you.", "Спасибо.").</summary>
    public static bool IsStandaloneHallucination(string text) => StandaloneHallucinations.Contains(Canonical(text));

    public static int CountWords(string text) =>
        text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Count(w => w.Any(char.IsLetterOrDigit));

    private static bool IsSoundAnnotation(string inner)
    {
        var canonical = Canonical(inner);
        return canonical.Length == 0 || SoundWords.Any(w => canonical.Contains(w, StringComparison.Ordinal));
    }

    private static string RemoveCredits(string text) => CreditRegex.Replace(text, " ");

    /// <summary>
    /// One regex for all credit phrases, tolerant to punctuation/spacing between words ("А.Синецкая") and е/ё.
    /// A phrase ending with "*" also swallows the rest of its sentence ("Subtitles by …").
    /// </summary>
    private static Regex BuildCreditRegex()
    {
        const string gap = @"[\s\p{P}]*";
        var alternatives = CreditPhrases.Select(phrase =>
        {
            var toSentenceEnd = phrase.EndsWith('*');
            var words = phrase.TrimEnd('*').Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(w => Regex.Escape(w).Replace("е", "[её]"));
            return string.Join(gap, words) + (toSentenceEnd ? @"[^.!?…。！？]*" : "");
        });
        return new Regex(@"(?<![\p{L}\p{N}])(?:" + string.Join("|", alternatives) + @")(?![\p{L}\p{N}])[\s\p{P}]*",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    }

    private static string CollapseRepeatedSentences(string text)
    {
        var sentences = SplitSentences(text);
        if (sentences.Count < 2) return text;

        var result = new List<string>(sentences.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sentence in sentences)
        {
            var canonical = Canonical(sentence);
            // Whisper loops repeat whole sentences; an exact repeat within one utterance is almost always a loop.
            if (canonical.Length > 0 && !seen.Add(canonical)) continue;
            result.Add(sentence);
        }
        return string.Join(' ', result);
    }

    /// <summary>Collapses an n-gram (1..8 words) repeated 3+ times in a row into a single occurrence.</summary>
    private static string CollapseRepeatedWords(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (words.Count < 3) return text;
        var keys = words.Select(Canonical).ToList();

        var changed = true;
        while (changed)
        {
            changed = false;
            for (var n = 1; n <= 8 && !changed; n++)
            {
                for (var start = 0; start + n * 3 <= keys.Count && !changed; start++)
                {
                    var repeats = 1;
                    while (start + (repeats + 1) * n <= keys.Count && SameRun(keys, start, start + repeats * n, n))
                        repeats++;
                    if (repeats < 3) continue;

                    var removeAt = start + n;
                    var removeCount = (repeats - 1) * n;
                    words.RemoveRange(removeAt, removeCount);
                    keys.RemoveRange(removeAt, removeCount);
                    changed = true;
                }
            }
        }
        return string.Join(' ', words);
    }

    private static bool SameRun(List<string> keys, int a, int b, int length)
    {
        for (var i = 0; i < length; i++)
            if (keys[a + i].Length == 0 || keys[a + i] != keys[b + i]) return false;
        return true;
    }

    private static List<string> SplitSentences(string text) =>
        SentenceRegex().Matches(text).Select(m => m.Value.Trim()).Where(s => s.Length > 0).ToList();

    /// <summary>Lower-case letters/digits separated by single spaces; punctuation removed.</summary>
    internal static string Canonical(string text)
    {
        var sb = new StringBuilder(text.Length);
        var pendingSpace = false;
        foreach (var ch in text.Normalize(NormalizationForm.FormKC))
        {
            if (char.IsLetterOrDigit(ch) || ch == '\'' || ch == '_')
            {
                if (pendingSpace && sb.Length > 0) sb.Append(' ');
                pendingSpace = false;
                sb.Append(char.ToLower(ch, CultureInfo.InvariantCulture));
            }
            else
            {
                pendingSpace = true;
            }
        }
        return sb.ToString().Replace('ё', 'е');
    }

    private static string NormalizeWhitespace(string text) => WhitespaceRegex().Replace(text, " ").Trim();

    [GeneratedRegex(@"\[[^\]]*\]|<\|[^|]*\|>")]
    private static partial Regex BracketedRegex();

    [GeneratedRegex(@"[\(\*（]([^\)\*）]{0,60})[\)\*）]")]
    private static partial Regex ParenthesizedRegex();

    [GeneratedRegex(@"[^.!?…。！？]+(?:[.!?…。！？]+[""»”']?|$)")]
    private static partial Regex SentenceRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
