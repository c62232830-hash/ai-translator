using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using Translator.Core.History;

namespace Translator.History;

/// <summary>
/// SQLite-backed translation history. Uses one pooled connection per operation (safe for concurrent callers),
/// WAL journaling, and a write gate so concurrent writers never hit SQLITE_BUSY.
/// Case-insensitive search (including Cyrillic) is done over lowercase shadow columns computed in C#,
/// because SQLite's built-in LIKE only folds ASCII.
/// </summary>
public sealed class SqliteHistoryRepository : IHistoryRepository, IDisposable
{
    private const int CurrentSchemaVersion = 1;
    private const int BusyTimeoutMs = 5000;
    private const char LikeEscape = '\\';

    private readonly string _connectionString;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private volatile bool _initialized;

    public SqliteHistoryRepository(string? databasePath = null)
    {
        DatabasePath = Path.GetFullPath(string.IsNullOrWhiteSpace(databasePath) ? DefaultDatabasePath : databasePath);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = true,
            DefaultTimeout = BusyTimeoutMs / 1000,
        }.ToString();
    }

    public static string DefaultDatabasePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RealtimeTranslator",
        "history.db");

    public string DatabasePath { get; }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (_initialized) return;
        await _initGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_initialized) return;
            var directory = Path.GetDirectoryName(DatabasePath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

            await using var connection = await OpenAsync(ct).ConfigureAwait(false);
            await ExecuteAsync(connection, "PRAGMA journal_mode=WAL;", ct).ConfigureAwait(false);
            await MigrateAsync(connection, ct).ConfigureAwait(false);
            _initialized = true;
        }
        finally
        {
            _initGate.Release();
        }
    }

    public async Task<long> AddAsync(HistoryEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        await InitializeAsync(ct).ConfigureAwait(false);

        var original = entry.OriginalText ?? "";
        var translated = entry.TranslatedText ?? "";

        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenAsync(ct).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO History (TimestampUtc, SourceLanguage, TargetLanguage, OriginalText, TranslatedText,
                                     OriginalLower, TranslatedLower, AudioSource, Provider, Confidence)
                VALUES ($ts, $src, $tgt, $orig, $trans, $origLower, $transLower, $audio, $provider, $conf);
                SELECT last_insert_rowid();
                """;
            command.Parameters.AddWithValue("$ts", FormatTimestamp(entry.TimestampUtc));
            command.Parameters.AddWithValue("$src", entry.SourceLanguage ?? "");
            command.Parameters.AddWithValue("$tgt", entry.TargetLanguage ?? "");
            command.Parameters.AddWithValue("$orig", original);
            command.Parameters.AddWithValue("$trans", translated);
            command.Parameters.AddWithValue("$origLower", Normalize(original));
            command.Parameters.AddWithValue("$transLower", Normalize(translated));
            command.Parameters.AddWithValue("$audio", entry.AudioSource ?? "");
            command.Parameters.AddWithValue("$provider", entry.Provider ?? "");
            command.Parameters.AddWithValue("$conf", float.IsFinite(entry.Confidence) ? (double)entry.Confidence : 0d);
            var result = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
            return Convert.ToInt64(result, CultureInfo.InvariantCulture);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<IReadOnlyList<HistoryEntry>> SearchAsync(string? query, int skip, int take, CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        if (take <= 0) return Array.Empty<HistoryEntry>();
        skip = Math.Max(0, skip);

        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        var where = BuildFilter(command, query);
        command.CommandText = $"""
            SELECT Id, TimestampUtc, SourceLanguage, TargetLanguage, OriginalText, TranslatedText,
                   AudioSource, Provider, Confidence
            FROM History
            {where}
            ORDER BY TimestampUtc DESC, Id DESC
            LIMIT $take OFFSET $skip;
            """;
        command.Parameters.AddWithValue("$take", take);
        command.Parameters.AddWithValue("$skip", skip);

        var results = new List<HistoryEntry>(Math.Min(take, 256));
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            results.Add(new HistoryEntry
            {
                Id = reader.GetInt64(0),
                TimestampUtc = ParseTimestamp(reader.GetString(1)),
                SourceLanguage = reader.GetString(2),
                TargetLanguage = reader.GetString(3),
                OriginalText = reader.GetString(4),
                TranslatedText = reader.GetString(5),
                AudioSource = reader.GetString(6),
                Provider = reader.GetString(7),
                Confidence = reader.IsDBNull(8) ? 0f : (float)reader.GetDouble(8),
            });
        }
        return results;
    }

    public async Task<int> CountAsync(string? query = null, CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        var where = BuildFilter(command, query);
        command.CommandText = $"SELECT COUNT(*) FROM History {where};";
        var result = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return Convert.ToInt32(result, CultureInfo.InvariantCulture);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        await WriteAsync("DELETE FROM History WHERE Id = $id;", cmd => cmd.Parameters.AddWithValue("$id", id), ct)
            .ConfigureAwait(false);
    }

    public async Task ClearAsync(CancellationToken ct = default)
    {
        await InitializeAsync(ct).ConfigureAwait(false);
        await WriteAsync("DELETE FROM History;", null, ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        SqliteConnection.ClearPool(new SqliteConnection(_connectionString));
        _writeGate.Dispose();
        _initGate.Dispose();
    }

    private async Task WriteAsync(string sql, Action<SqliteCommand>? bind, CancellationToken ct)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenAsync(ct).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            bind?.Invoke(command);
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await ExecuteAsync(connection, $"PRAGMA busy_timeout={BusyTimeoutMs}; PRAGMA foreign_keys=ON;", ct)
                .ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task MigrateAsync(SqliteConnection connection, CancellationToken ct)
    {
        var version = Convert.ToInt32(await ScalarAsync(connection, "PRAGMA user_version;", ct).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
        if (version > CurrentSchemaVersion)
        {
            throw new InvalidOperationException(
                $"History database schema version {version} is newer than supported version {CurrentSchemaVersion}.");
        }
        if (version == CurrentSchemaVersion) return;

        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        if (version < 1)
        {
            await ExecuteAsync(connection, """
                CREATE TABLE IF NOT EXISTS History (
                    Id              INTEGER PRIMARY KEY AUTOINCREMENT,
                    TimestampUtc    TEXT    NOT NULL,
                    SourceLanguage  TEXT    NOT NULL DEFAULT '',
                    TargetLanguage  TEXT    NOT NULL DEFAULT '',
                    OriginalText    TEXT    NOT NULL DEFAULT '',
                    TranslatedText  TEXT    NOT NULL DEFAULT '',
                    OriginalLower   TEXT    NOT NULL DEFAULT '',
                    TranslatedLower TEXT    NOT NULL DEFAULT '',
                    AudioSource     TEXT    NOT NULL DEFAULT '',
                    Provider        TEXT    NOT NULL DEFAULT '',
                    Confidence      REAL    NOT NULL DEFAULT 0
                );
                CREATE INDEX IF NOT EXISTS IX_History_TimestampUtc ON History (TimestampUtc);
                """, ct, transaction).ConfigureAwait(false);
        }
        // Future migrations: add "if (version < N) { ... }" blocks here, in order.
        await ExecuteAsync(connection, $"PRAGMA user_version={CurrentSchemaVersion};", ct, transaction).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    private static string BuildFilter(SqliteCommand command, string? query)
    {
        var normalized = Normalize(query?.Trim() ?? "");
        if (normalized.Length == 0) return "";
        command.Parameters.AddWithValue("$pattern", "%" + EscapeLike(normalized) + "%");
        return $"WHERE OriginalLower LIKE $pattern ESCAPE '{LikeEscape}' OR TranslatedLower LIKE $pattern ESCAPE '{LikeEscape}'";
    }

    private static string Normalize(string text) => text.ToLowerInvariant();

    private static string EscapeLike(string value)
    {
        var builder = new StringBuilder(value.Length + 8);
        foreach (var c in value)
        {
            if (c is '%' or '_' or LikeEscape) builder.Append(LikeEscape);
            builder.Append(c);
        }
        return builder.ToString();
    }

    private static string FormatTimestamp(DateTime value)
    {
        var utc = value.Kind switch
        {
            DateTimeKind.Local => value.ToUniversalTime(),
            DateTimeKind.Unspecified => DateTime.SpecifyKind(value, DateTimeKind.Utc),
            _ => value,
        };
        return utc.ToString("O", CultureInfo.InvariantCulture);
    }

    private static DateTime ParseTimestamp(string value) =>
        DateTime.TryParse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed)
            ? DateTime.SpecifyKind(parsed, DateTimeKind.Utc)
            : DateTime.MinValue;

    private static async Task ExecuteAsync(SqliteConnection connection, string sql, CancellationToken ct,
        SqliteTransaction? transaction = null)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<object?> ScalarAsync(SqliteConnection connection, string sql, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
    }
}
