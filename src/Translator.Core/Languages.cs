namespace Translator.Core;

public sealed record LanguageInfo(string Code, string Name, string NativeName)
{
    public override string ToString() => Name;
}

public static class Languages
{
    public static readonly LanguageInfo Auto = new("auto", "Автоопределение", "Auto");

    /// <summary>Languages supported both by Whisper and by the translation providers.</summary>
    public static readonly IReadOnlyList<LanguageInfo> All =
    [
        new("uk", "Украинский", "Українська"),
        new("ru", "Русский", "Русский"),
        new("en", "Английский", "English"),
        new("de", "Немецкий", "Deutsch"),
        new("fr", "Французский", "Français"),
        new("es", "Испанский", "Español"),
        new("it", "Итальянский", "Italiano"),
        new("pt", "Португальский", "Português"),
        new("pl", "Польский", "Polski"),
        new("cs", "Чешский", "Čeština"),
        new("nl", "Нидерландский", "Nederlands"),
        new("sv", "Шведский", "Svenska"),
        new("fi", "Финский", "Suomi"),
        new("tr", "Турецкий", "Türkçe"),
        new("ja", "Японский", "日本語"),
        new("ko", "Корейский", "한국어"),
        new("zh", "Китайский", "中文"),
        new("ar", "Арабский", "العربية"),
        new("hi", "Хинди", "हिन्दी"),
        new("he", "Иврит", "עברית"),
        new("el", "Греческий", "Ελληνικά"),
        new("ro", "Румынский", "Română"),
        new("hu", "Венгерский", "Magyar"),
        new("bg", "Болгарский", "Български"),
        new("kk", "Казахский", "Қазақша"),
        new("be", "Белорусский", "Беларуская"),
        new("vi", "Вьетнамский", "Tiếng Việt"),
        new("id", "Индонезийский", "Bahasa Indonesia"),
        new("th", "Тайский", "ไทย"),
    ];

    /// <summary>Source list: Auto + All.</summary>
    public static readonly IReadOnlyList<LanguageInfo> SourceLanguages = [Auto, .. All];

    public static LanguageInfo? Find(string? code) =>
        code is null ? null
        : string.Equals(code, "auto", StringComparison.OrdinalIgnoreCase) ? Auto
        : All.FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase));

    public static string DisplayName(string? code) => Find(code)?.Name ?? code?.ToUpperInvariant() ?? "?";
}
