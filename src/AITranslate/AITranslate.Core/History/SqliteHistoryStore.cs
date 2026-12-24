using System.Globalization;
using Dapper;
using Microsoft.Data.Sqlite;

namespace AITranslate.Core.History;

public interface IHistoryStore
{
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task<long> AddAsync(HistoryRecord record, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<HistoryRecord>> SearchAsync(
        string? keyword = null,
        int limit = 50,
        int offset = 0,
        CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default);
    Task ClearAsync(CancellationToken cancellationToken = default);
}

public sealed class SqliteHistoryStore : IHistoryStore
{
    private const string InitializeSql = """
        PRAGMA journal_mode = WAL;

        CREATE TABLE IF NOT EXISTS TranslationHistory (
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            SourceText TEXT NOT NULL,
            SourceLang TEXT NOT NULL,
            TargetLang TEXT NOT NULL,
            SceneId TEXT NOT NULL,
            ResultsJson TEXT NOT NULL,
            CreatedAtUtc TEXT NOT NULL
        );

        CREATE INDEX IF NOT EXISTS IX_TranslationHistory_CreatedAtUtc
            ON TranslationHistory (CreatedAtUtc DESC, Id DESC);
        """;

    private const string InsertSql = """
        INSERT INTO TranslationHistory (
            SourceText,
            SourceLang,
            TargetLang,
            SceneId,
            ResultsJson,
            CreatedAtUtc)
        VALUES (
            @SourceText,
            @SourceLang,
            @TargetLang,
            @SceneId,
            @ResultsJson,
            @CreatedAtUtc);

        SELECT last_insert_rowid();
        """;

    private const string SearchAllSql = """
        SELECT
            Id,
            SourceText,
            SourceLang,
            TargetLang,
            SceneId,
            ResultsJson,
            CreatedAtUtc
        FROM TranslationHistory
        ORDER BY CreatedAtUtc DESC, Id DESC
        LIMIT @Limit OFFSET @Offset;
        """;

    private const string SearchByKeywordSql = """
        SELECT
            Id,
            SourceText,
            SourceLang,
            TargetLang,
            SceneId,
            ResultsJson,
            CreatedAtUtc
        FROM TranslationHistory
        WHERE SourceText LIKE @Pattern ESCAPE '\'
           OR ResultsJson LIKE @Pattern ESCAPE '\'
        ORDER BY CreatedAtUtc DESC, Id DESC
        LIMIT @Limit OFFSET @Offset;
        """;

    private const string DeleteSql = """
        DELETE FROM TranslationHistory
        WHERE Id = @Id;
        """;

    private const string ClearSql = """
        DELETE FROM TranslationHistory;
        """;

    private readonly string _connectionString;

    public string DatabasePath { get; }

    public SqliteHistoryStore(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("Database path must not be empty.", nameof(databasePath));
        }

        DatabasePath = databasePath;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate
        }.ToString();
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await connection.ExecuteAsync(
            new CommandDefinition(InitializeSql, cancellationToken: cancellationToken))
            .ConfigureAwait(false);
    }

    public async Task<long> AddAsync(HistoryRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);

        var createdAtUtc = (record.CreatedAtUtc == default ? DateTimeOffset.UtcNow : record.CreatedAtUtc)
            .ToUniversalTime();

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        var id = await connection.ExecuteScalarAsync<long>(
            new CommandDefinition(
                InsertSql,
                new
                {
                    SourceText = record.SourceText ?? string.Empty,
                    SourceLang = record.SourceLang ?? string.Empty,
                    TargetLang = record.TargetLang ?? string.Empty,
                    SceneId = record.SceneId ?? string.Empty,
                    ResultsJson = record.ResultsJson ?? string.Empty,
                    CreatedAtUtc = createdAtUtc.ToString("O", CultureInfo.InvariantCulture)
                },
                cancellationToken: cancellationToken))
            .ConfigureAwait(false);

        record.Id = id;
        return id;
    }

    public async Task<IReadOnlyList<HistoryRecord>> SearchAsync(
        string? keyword = null,
        int limit = 50,
        int offset = 0,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(limit, 0);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        IEnumerable<HistoryRow> rows;
        if (string.IsNullOrWhiteSpace(keyword))
        {
            rows = await connection.QueryAsync<HistoryRow>(
                new CommandDefinition(
                    SearchAllSql,
                    new { Limit = limit, Offset = offset },
                    cancellationToken: cancellationToken))
                .ConfigureAwait(false);
        }
        else
        {
            var pattern = $"%{EscapeLikePattern(keyword.Trim())}%";
            rows = await connection.QueryAsync<HistoryRow>(
                new CommandDefinition(
                    SearchByKeywordSql,
                    new { Pattern = pattern, Limit = limit, Offset = offset },
                    cancellationToken: cancellationToken))
                .ConfigureAwait(false);
        }

        return rows.Select(MapRecord).ToList();
    }

    public async Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        var affected = await connection.ExecuteAsync(
            new CommandDefinition(
                DeleteSql,
                new { Id = id },
                cancellationToken: cancellationToken))
            .ConfigureAwait(false);

        return affected > 0;
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await connection.ExecuteAsync(
            new CommandDefinition(ClearSql, cancellationToken: cancellationToken))
            .ConfigureAwait(false);
    }

    private SqliteConnection CreateConnection() => new(_connectionString);

    private static string EscapeLikePattern(string value) =>
        value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    private static HistoryRecord MapRecord(HistoryRow row) => new()
    {
        Id = row.Id,
        SourceText = row.SourceText,
        SourceLang = row.SourceLang,
        TargetLang = row.TargetLang,
        SceneId = row.SceneId,
        ResultsJson = row.ResultsJson,
        CreatedAtUtc = DateTimeOffset.Parse(row.CreatedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)
    };

    private sealed class HistoryRow
    {
        public long Id { get; set; }
        public string SourceText { get; set; } = string.Empty;
        public string SourceLang { get; set; } = string.Empty;
        public string TargetLang { get; set; } = string.Empty;
        public string SceneId { get; set; } = string.Empty;
        public string ResultsJson { get; set; } = string.Empty;
        public string CreatedAtUtc { get; set; } = string.Empty;
    }
}
