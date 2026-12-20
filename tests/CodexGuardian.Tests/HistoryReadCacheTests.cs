using CodexGuardian.Core;
using CodexGuardian.Storage;
using System.Text.Json;

namespace CodexGuardian.Tests;

public sealed class HistoryReadCacheTests
{
    private static readonly DateTimeOffset CapturedAt = new(2026, 10, 15, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task UnchangedFileReusesParsedEntriesAndFiltersEachRead()
    {
        var path = await WriteHistoryAsync("filter", Entry(CapturedAt, 60), Entry(CapturedAt.AddDays(-1), 70));
        await File.AppendAllTextAsync(path, "not-json\n");
        using var store = new JsonlQuotaHistoryStore(path);

        var recent = Assert.Single(await store.ReadSinceAsync(CapturedAt));
        var all = await store.ReadSinceAsync(DateTimeOffset.MinValue);
        Assert.Equal(2, all.Count);
        Assert.Equal(CapturedAt.AddDays(-1), all[0].CapturedAt);
        Assert.Same(recent, all[1]);
        Assert.Empty(await store.ReadSinceAsync(CapturedAt.AddTicks(1)));
    }

    [Fact]
    public async Task ReturnedArrayCannotReplaceCachedEntries()
    {
        var path = await WriteHistoryAsync("array", Entry(CapturedAt, 60));
        using var store = new JsonlQuotaHistoryStore(path);
        var returned = Assert.IsType<QuotaHistoryEntry[]>(await store.ReadSinceAsync(DateTimeOffset.MinValue));
        returned[0] = returned[0] with { FiveHourRemainingPercent = 1 };

        Assert.Equal(60, Assert.Single(await store.ReadSinceAsync(DateTimeOffset.MinValue)).FiveHourRemainingPercent);
    }

    [Fact]
    public async Task AppendInvalidatesCachedHistory()
    {
        var path = await WriteHistoryAsync("append", Entry(CapturedAt, 60));
        using var store = new JsonlQuotaHistoryStore(path);
        Assert.Single(await store.ReadSinceAsync(DateTimeOffset.MinValue));

        await store.AppendAsync(new(CapturedAt.AddMinutes(1), "test", new(50, 300, CapturedAt.AddHours(5)), null, DataFreshness.Fresh));

        var entries = await store.ReadSinceAsync(DateTimeOffset.MinValue);
        Assert.Equal(2, entries.Count);
        Assert.Equal(50, entries[1].FiveHourRemainingPercent);
    }

    [Fact]
    public async Task ExternalAppendIsDetectedWhenWriteTimeIsUnchanged()
    {
        var path = await WriteHistoryAsync("external-append", Entry(CapturedAt, 60));
        using var store = new JsonlQuotaHistoryStore(path);
        Assert.Single(await store.ReadSinceAsync(DateTimeOffset.MinValue));
        var writeTime = File.GetLastWriteTimeUtc(path);

        await File.AppendAllTextAsync(path, JsonSerializer.Serialize(Entry(CapturedAt.AddMinutes(1), 50)) + Environment.NewLine);
        File.SetLastWriteTimeUtc(path, writeTime);

        Assert.Equal(2, (await store.ReadSinceAsync(DateTimeOffset.MinValue)).Count);
    }

    [Fact]
    public async Task SameLengthExternalRewriteIsDetectedByWriteTime()
    {
        var path = await WriteHistoryAsync("rewrite", Entry(CapturedAt, 60));
        using var store = new JsonlQuotaHistoryStore(path);
        Assert.Single(await store.ReadSinceAsync(DateTimeOffset.MinValue));
        var original = new FileInfo(path);
        var length = original.Length;
        var writeTime = original.LastWriteTimeUtc;

        await File.WriteAllLinesAsync(path, [JsonSerializer.Serialize(Entry(CapturedAt, 50))]);
        File.SetLastWriteTimeUtc(path, writeTime.AddSeconds(1));

        Assert.Equal(length, new FileInfo(path).Length);
        Assert.Equal(50, Assert.Single(await store.ReadSinceAsync(DateTimeOffset.MinValue)).FiveHourRemainingPercent);
    }

    [Fact]
    public async Task CompactionInvalidatesCachedHistory()
    {
        var path = await WriteHistoryAsync("compact", Entry(CapturedAt.AddDays(-31), 70), Entry(CapturedAt, 60));
        using var store = new JsonlQuotaHistoryStore(path, TimeSpan.FromDays(30));
        Assert.Equal(2, (await store.ReadSinceAsync(DateTimeOffset.MinValue)).Count);

        await store.CompactAsync(CapturedAt);

        Assert.Equal(CapturedAt, Assert.Single(await store.ReadSinceAsync(DateTimeOffset.MinValue)).CapturedAt);
    }

    [Fact]
    public async Task ClearAndExternalDeletionDiscardCachedHistory()
    {
        var path = await WriteHistoryAsync("clear", Entry(CapturedAt, 60));
        using var store = new JsonlQuotaHistoryStore(path);
        Assert.Single(await store.ReadSinceAsync(DateTimeOffset.MinValue));
        await store.ClearAsync();
        Assert.Empty(await store.ReadSinceAsync(DateTimeOffset.MinValue));

        await File.WriteAllLinesAsync(path, [JsonSerializer.Serialize(Entry(CapturedAt, 50))]);
        Assert.Single(await store.ReadSinceAsync(DateTimeOffset.MinValue));
        File.Delete(path);
        Assert.Empty(await store.ReadSinceAsync(DateTimeOffset.MinValue));
        await File.WriteAllLinesAsync(path, [JsonSerializer.Serialize(Entry(CapturedAt, 40))]);
        Assert.Equal(40, Assert.Single(await store.ReadSinceAsync(DateTimeOffset.MinValue)).FiveHourRemainingPercent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledReadThrowsForColdAndWarmCache(bool warmCache)
    {
        var path = await WriteHistoryAsync($"cancel-{warmCache}", Entry(CapturedAt, 60));
        using var store = new JsonlQuotaHistoryStore(path);
        QuotaHistoryEntry? cached = warmCache ? Assert.Single(await store.ReadSinceAsync(DateTimeOffset.MinValue)) : null;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.ReadSinceAsync(DateTimeOffset.MinValue, cancellation.Token));

        var next = Assert.Single(await store.ReadSinceAsync(DateTimeOffset.MinValue));
        if (warmCache) Assert.Same(cached, next);
    }

    [Fact]
    public async Task IndependentReadersShareOneParseAcrossConcurrentReadsAppendsAndClear()
    {
        var path = await WriteHistoryAsync("shared", Entry(CapturedAt, 60));
        using var tray = new JsonlQuotaHistoryStore(path);
        using var dashboard = new JsonlQuotaHistoryStore(Path.Combine(Path.GetDirectoryName(path)!, ".", Path.GetFileName(path)));
        var reads = await Task.WhenAll(tray.ReadSinceAsync(DateTimeOffset.MinValue), dashboard.ReadSinceAsync(CapturedAt));
        Assert.NotSame(reads[0], reads[1]);
        Assert.Same(reads[0][0], reads[1][0]);
        var sample = new QuotaSnapshot(CapturedAt.AddMinutes(2), "test", new(55, 300, CapturedAt.AddHours(5)), null, DataFreshness.Fresh);
        await Task.WhenAll(tray.AppendAsync(sample), dashboard.AppendAsync(sample));
        var updated = await dashboard.ReadSinceAsync(CapturedAt);
        Assert.Equal(2, updated.Count);
        Assert.Same(reads[0][0], updated[0]);
        await tray.ClearAsync();
        Assert.Empty(await dashboard.ReadSinceAsync(DateTimeOffset.MinValue));
        await dashboard.AppendAsync(sample);
        Assert.Equal(sample.CapturedAt, Assert.Single(await tray.ReadSinceAsync(DateTimeOffset.MinValue)).CapturedAt);
    }

    [Fact]
    public async Task SplitUtf8RecordsAndAnUnterminatedTailSurviveAnOutOfOrderAppend()
    {
        var path = await WriteHistoryAsync("split");
        var first = Entry(CapturedAt, 70) with { Source = new string('x', 70000) + "测试" };
        var last = Entry(CapturedAt.AddMinutes(2), 55);
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(first) + "\r\n" + JsonSerializer.Serialize(last), System.Text.Encoding.UTF8);
        using var store = new JsonlQuotaHistoryStore(path);
        await store.AppendAsync(new(CapturedAt.AddMinutes(1), "test", new(40, 300, CapturedAt.AddHours(5)), null, DataFreshness.Fresh));
        var actual = await store.ReadSinceAsync(CapturedAt);
        Assert.Equal(new int?[] {70,60,55},actual.Select(e => e.FiveHourRemainingPercent));
        Assert.Equal(first.Source, actual[0].Source);
        Assert.Equal(3, File.ReadLines(path).Count());
        Assert.Equal(2, (await store.ReadSinceAsync(CapturedAt.AddMinutes(1))).Count);
    }

    [Fact]
    public async Task CompactionIsVisibleAcrossStoresAndDoesNotKeepMalformedLines()
    {
        var path = await WriteHistoryAsync("prune", Entry(CapturedAt.AddDays(-9), 80), Entry(CapturedAt, 60));
        await File.AppendAllTextAsync(path, "incomplete");
        using var reader = new JsonlQuotaHistoryStore(path);
        using var writer = new JsonlQuotaHistoryStore(path, TimeSpan.FromDays(7));
        var before = await reader.ReadSinceAsync(DateTimeOffset.MinValue);
        await writer.CompactAsync(CapturedAt);
        var after = Assert.Single(await reader.ReadSinceAsync(DateTimeOffset.MinValue));
        Assert.Same(before[1], after);
        Assert.Single(File.ReadLines(path));
    }

    private static QuotaHistoryEntry Entry(DateTimeOffset capturedAt, int remaining) =>
        new(capturedAt, remaining, null, capturedAt.AddHours(5), null, "test");

    private static async Task<string> WriteHistoryAsync(string name, params QuotaHistoryEntry[] entries)
    {
        Directory.CreateDirectory(TestPaths.Root);
        var path = Path.Combine(TestPaths.Root, $"read-cache-{name}.jsonl");
        await File.WriteAllLinesAsync(path, entries.Select(entry => JsonSerializer.Serialize(entry)));
        return path;
    }
}
