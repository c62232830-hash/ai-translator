namespace Translator.Core.History;

public sealed record HistoryEntry
{
    public long Id { get; init; }
    public DateTime TimestampUtc { get; init; } = DateTime.UtcNow;
    public required string SourceLanguage { get; init; }
    public required string TargetLanguage { get; init; }
    public required string OriginalText { get; init; }
    public required string TranslatedText { get; init; }
    /// <summary>"Microphone" or "System".</summary>
    public string AudioSource { get; init; } = "";
    public string Provider { get; init; } = "";
    public float Confidence { get; init; }
}

public interface IHistoryRepository
{
    Task InitializeAsync(CancellationToken ct = default);
    Task<long> AddAsync(HistoryEntry entry, CancellationToken ct = default);
    /// <summary>Newest first. Empty/null query returns everything. Search is case-insensitive over original and translation.</summary>
    Task<IReadOnlyList<HistoryEntry>> SearchAsync(string? query, int skip, int take, CancellationToken ct = default);
    Task<int> CountAsync(string? query = null, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
    Task ClearAsync(CancellationToken ct = default);
}
