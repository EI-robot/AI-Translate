using AITranslate.Core.History;
using Microsoft.Data.Sqlite;

namespace AITranslate.Tests.Core;

public sealed class SqliteHistoryStoreTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _dbPath;

    public SqliteHistoryStoreTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "aitranslate-tests", Guid.NewGuid().ToString("N"));
        _dbPath = Path.Combine(_tempRoot, "history", "translations.db");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task InitializeAsync_CreatesDatabaseSchemaAndDescendingCreatedAtIndex()
    {
        IHistoryStore store = new SqliteHistoryStore(_dbPath);

        await store.InitializeAsync();
        await store.InitializeAsync(); // Idempotent

        Assert.True(File.Exists(_dbPath));

        await using var connection = new SqliteConnection($"Data Source={_dbPath}");
        await connection.OpenAsync();

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT sql
            FROM sqlite_master
            WHERE type = 'index' AND tbl_name = 'TranslationHistory' AND sql IS NOT NULL;
            """;

        var indexSql = await cmd.ExecuteScalarAsync() as string;
        Assert.NotNull(indexSql);
        Assert.Contains("CreatedAtUtc", indexSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("DESC", indexSql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AddAndSearchAsync_InsertsThreeRecords_AndSearchesSourceOrResultsOrderedNewestFirst()
    {
        IHistoryStore store = new SqliteHistoryStore(_dbPath);
        await store.InitializeAsync();

        var t1 = new DateTimeOffset(2026, 12, 24, 8, 0, 0, TimeSpan.Zero);
        var t2 = t1.AddMinutes(5);
        var t3 = t1.AddMinutes(10);

        var r1 = new HistoryRecord
        {
            SourceText = "Impedance control for dexterous hand",
            SourceLang = "en",
            TargetLang = "zh-CN",
            SceneId = "academic",
            ResultsJson = """[{"provider":"openai","text":"灵巧手阻抗控制"}]""",
            CreatedAtUtc = t1
        };
        var r2 = new HistoryRecord
        {
            SourceText = "Tactile feedback loop",
            SourceLang = "en",
            TargetLang = "zh-CN",
            SceneId = "general",
            ResultsJson = """[{"provider":"gemini","text":"触觉反馈回路 with impedance hint"}]""",
            CreatedAtUtc = t2
        };
        var r3 = new HistoryRecord
        {
            SourceText = "Model predictive control trajectory",
            SourceLang = "en",
            TargetLang = "zh-CN",
            SceneId = "general",
            ResultsJson = """[{"provider":"deepseek","text":"模型预测控制轨迹"}]""",
            CreatedAtUtc = t3
        };

        var id1 = await store.AddAsync(r1);
        var id2 = await store.AddAsync(r2);
        var id3 = await store.AddAsync(r3);

        Assert.True(id1 > 0);
        Assert.True(id2 > id1);
        Assert.True(id3 > id2);
        Assert.Equal(id1, r1.Id);

        // Unfiltered returns newest-first
        var all = await store.SearchAsync(keyword: null);
        Assert.Equal([id3, id2, id1], all.Select(x => x.Id).ToArray());
        Assert.Equal("Model predictive control trajectory", all[0].SourceText);
        Assert.Equal(t3, all[0].CreatedAtUtc);

        // Keyword matching both SourceText (r1) and ResultsJson (r2), ordered newest-first
        var matched = await store.SearchAsync("IMPEDANCE");
        Assert.Equal([id2, id1], matched.Select(x => x.Id).ToArray());

        // Pagination
        var paged = await store.SearchAsync(null, limit: 1, offset: 1);
        var middle = Assert.Single(paged);
        Assert.Equal(id2, middle.Id);
    }

    [Fact]
    public async Task SearchAsync_EscapesLikeWildcardsInKeyword()
    {
        IHistoryStore store = new SqliteHistoryStore(_dbPath);
        await store.InitializeAsync();

        await store.AddAsync(new HistoryRecord
        {
            SourceText = "100% torque limit",
            SourceLang = "en",
            TargetLang = "zh-CN",
            SceneId = "general",
            ResultsJson = "[]",
            CreatedAtUtc = DateTimeOffset.UtcNow
        });
        await store.AddAsync(new HistoryRecord
        {
            SourceText = "1000 torque limit",
            SourceLang = "en",
            TargetLang = "zh-CN",
            SceneId = "general",
            ResultsJson = "[]",
            CreatedAtUtc = DateTimeOffset.UtcNow.AddSeconds(1)
        });

        var matched = await store.SearchAsync("100%");
        var single = Assert.Single(matched);
        Assert.Equal("100% torque limit", single.SourceText);
    }

    [Fact]
    public async Task DeleteAsync_And_ClearAsync_RemoveExpectedRecords()
    {
        IHistoryStore store = new SqliteHistoryStore(_dbPath);
        await store.InitializeAsync();

        var id1 = await store.AddAsync(new HistoryRecord
        {
            SourceText = "First",
            SourceLang = "en",
            TargetLang = "zh-CN",
            SceneId = "general",
            ResultsJson = "[]",
            CreatedAtUtc = new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.Zero)
        });
        var id2 = await store.AddAsync(new HistoryRecord
        {
            SourceText = "Second",
            SourceLang = "en",
            TargetLang = "zh-CN",
            SceneId = "general",
            ResultsJson = "[]",
            CreatedAtUtc = new DateTimeOffset(2026, 12, 24, 9, 1, 0, TimeSpan.Zero)
        });
        var id3 = await store.AddAsync(new HistoryRecord
        {
            SourceText = "Third",
            SourceLang = "en",
            TargetLang = "zh-CN",
            SceneId = "general",
            ResultsJson = "[]",
            CreatedAtUtc = new DateTimeOffset(2026, 12, 24, 9, 2, 0, TimeSpan.Zero)
        });

        var deleted = await store.DeleteAsync(id2);
        Assert.True(deleted);
        Assert.False(await store.DeleteAsync(id2));

        var remaining = await store.SearchAsync(null);
        Assert.Equal([id3, id1], remaining.Select(x => x.Id).ToArray());

        await store.ClearAsync();
        var afterClear = await store.SearchAsync(null);
        Assert.Empty(afterClear);
    }
}
