using CodexGuardian.Core;
using CodexGuardian.Providers;
using CodexGuardian.Storage;
using System.Text.Json;

namespace CodexGuardian.Tests;

public sealed class DynamicQuotaTests
{
    [Fact]
    public void ParsesEveryRateLimitBucketAndResetCreditCount()
    {
        var now = new DateTimeOffset(2026, 9, 10, 8, 0, 0, TimeSpan.Zero);
        var response = """
            {"id":2,"result":{"rateLimits":{"limitId":"codex","primary":{"usedPercent":29,"windowDurationMins":10080,"resetsAt":1789450824}},"rateLimitsByLimitId":{"codex":{"limitId":"codex","limitName":null,"primary":{"usedPercent":29,"windowDurationMins":10080,"resetsAt":1789450824},"secondary":null,"planType":"prolite"},"codex_bengalfox":{"limitId":"codex_bengalfox","limitName":"GPT-5.3-Codex-Spark","primary":{"usedPercent":4,"windowDurationMins":300,"resetsAt":1789046899},"secondary":{"usedPercent":7,"windowDurationMins":10080,"resetsAt":1789633699},"planType":"prolite"}},"rateLimitResetCredits":{"availableCount":2,"credits":[]}}}
            """;

        Assert.True(AppServerRateLimitParser.TryParseResponse(response, now, out var snapshot));
        Assert.NotNull(snapshot);
        Assert.Equal(2, snapshot!.Buckets.Count);
        Assert.Equal(2, snapshot.ResetCreditsAvailable);
        Assert.Equal(71, snapshot.Weekly!.RemainingPercent);
        var spark = Assert.Single(snapshot.Buckets, bucket => bucket.Id == "codex_bengalfox");
        Assert.Equal("GPT-5.3-Codex-Spark", spark.Name);
        Assert.Equal([96, 93], spark.Windows.Select(window => window.RemainingPercent).ToArray());
    }

    [Fact]
    public void WeeklyOnlyPrimaryQuotaCanTriggerCriticalAdvice()
    {
        var now = new DateTimeOffset(2026, 9, 10, 8, 0, 0, TimeSpan.Zero);
        var snapshot = new QuotaSnapshot(
            now,
            "test",
            null,
            new QuotaWindow(94, 10080, now.AddDays(3)),
            DataFreshness.Fresh);

        var advice = QuotaAdvisor.Evaluate(
            snapshot,
            new(0, null, PredictionConfidence.None, 0),
            new(false, false, false, false),
            now);

        Assert.Equal(NotificationLevel.Active, advice.Level);
        Assert.Equal(10080, advice.Target!.Window.WindowMinutes);
    }

    [Fact]
    public void NotificationCoordinatorSupportsWeeklyOnlyQuota()
    {
        var now = new DateTimeOffset(2026, 9, 10, 8, 0, 0, TimeSpan.Zero);
        var snapshot = new QuotaSnapshot(
            now,
            "test",
            null,
            new QuotaWindow(94, 10080, now.AddDays(3)),
            DataFreshness.Fresh);
        var advice = QuotaAdvisor.Evaluate(
            snapshot,
            new(0, null, PredictionConfidence.None, 0),
            new(false, false, false, false),
            now);

        var coordinator = new NotificationCoordinator();

        Assert.True(coordinator.ShouldDeliver(advice, snapshot, now));
        Assert.False(coordinator.ShouldDeliver(advice, snapshot, now.AddMinutes(1)));
    }

    [Fact]
    public void NotificationCooldownIsIndependentForDifferentBuckets()
    {
        var now = new DateTimeOffset(2026, 9, 10, 8, 0, 0, TimeSpan.Zero);
        var codexTarget = new QuotaTarget("codex", "Codex 主额度", new(75, 10080, now.AddDays(3)), now);
        var sparkTarget = new QuotaTarget("spark", "Spark", new(75, 300, now.AddHours(3)), now);
        var snapshot = new QuotaSnapshot(now, "test", null, codexTarget.Window, DataFreshness.Fresh);
        var coordinator = new NotificationCoordinator();

        Assert.True(coordinator.ShouldDeliver(new(NotificationLevel.Passive, "low", Target: codexTarget), snapshot, now));
        Assert.True(coordinator.ShouldDeliver(new(NotificationLevel.Passive, "low", Target: sparkTarget), snapshot, now.AddMinutes(1)));
    }

    [Fact]
    public void ProducesIndependentAdviceForEveryLowBucket()
    {
        var now = new DateTimeOffset(2026, 9, 10, 8, 0, 0, TimeSpan.Zero);
        var snapshot = new QuotaSnapshot(now, "test", null, new(85, 10080, now.AddDays(3)), DataFreshness.Fresh)
        {
            Buckets =
            [
                new("codex", "Codex 主额度", [new(85, 10080, now.AddDays(3))]),
                new("spark", "Spark", [new(75, 300, now.AddHours(3))]),
            ],
        };

        var advice = QuotaAdvisor.EvaluateAll(
            snapshot,
            new(0, null, PredictionConfidence.None, 0),
            new(false, false, false, false),
            now);

        Assert.Equal(2, advice.Count);
        Assert.Contains(advice, item => item.Target!.BucketId == "codex" && item.AlertKind == "remaining-20");
        Assert.Contains(advice, item => item.Target!.BucketId == "spark" && item.AlertKind == "remaining-30");
    }

    [Fact]
    public void WeeklyOnlyQuotaSupportsForecastAndRapidBurnAdvice()
    {
        var now = new DateTimeOffset(2026, 9, 10, 8, 0, 0, TimeSpan.Zero);
        var snapshot = new QuotaSnapshot(now, "test", null, new(30, 10080, now.AddDays(3)), DataFreshness.Fresh);
        var prediction = new BurnRatePrediction(12, null, PredictionConfidence.Medium, 6);

        var timeline = QuotaTimeline.Project(snapshot, prediction, UsageScenario.Current, now);
        var advice = QuotaAdvisor.EvaluateAll(snapshot, prediction, new(false, false, false, false), now);

        Assert.True(timeline.Count > 1);
        Assert.Equal(70, timeline[0].RemainingPercent);
        Assert.Contains(advice, item => item.AlertKind == "rapid-burn" && item.Target!.Window.WindowMinutes == 10080);
    }

    [Fact]
    public async Task DeliveredQuotaBandIsRememberedAcrossStoreInstances()
    {
        var now = new DateTimeOffset(2026, 9, 10, 8, 0, 0, TimeSpan.Zero);
        var path = Path.Combine(TestPaths.Root, "notification-state", Guid.NewGuid().ToString("N"), "decisions.jsonl");
        var snapshot = new QuotaSnapshot(
            now,
            "test",
            null,
            new QuotaWindow(71, 10080, now.AddDays(3)),
            DataFreshness.Fresh);
        var advice = QuotaAdvisor.Evaluate(
            snapshot,
            new(0, null, PredictionConfidence.None, 0),
            new(false, false, false, false),
            now);
        using (var first = new NotificationDecisionStore(path))
        {
            Assert.False(await first.WasDeliveredAsync(advice, snapshot));
            Assert.True(await first.TryAppendIfChangedAsync(advice, snapshot, true, now));
        }
        using var reopened = new NotificationDecisionStore(path);

        Assert.True(await reopened.WasDeliveredAsync(advice, snapshot));
    }

    [Fact]
    public async Task QuotaHistoryKeepsIndependentBuckets()
    {
        var now = new DateTimeOffset(2026, 9, 10, 8, 0, 0, TimeSpan.Zero);
        var path = Path.Combine(TestPaths.Root, "bucket-history", Guid.NewGuid().ToString("N"), "quota.jsonl");
        var snapshot = new QuotaSnapshot(now, "test", null, new(29, 10080, now.AddDays(3)), DataFreshness.Fresh)
        {
            Buckets =
            [
                new("codex", "Codex 主额度", [new(29, 10080, now.AddDays(3))]),
                new("codex_bengalfox", "GPT-5.3-Codex-Spark", [new(4, 300, now.AddHours(4))]),
            ],
        };
        using var store = new JsonlQuotaHistoryStore(path);

        await store.AppendAsync(snapshot);
        var entry = Assert.Single(await store.ReadSinceAsync(now.AddMinutes(-1)));

        Assert.Equal(2, entry.Buckets!.Count);
        Assert.Contains(entry.Buckets, bucket => bucket.Id == "codex_bengalfox");
    }
}

public sealed class TokenUsageReaderTests
{
    [Fact]
    public void AppliesOfficialThreadNamesToMatchingSessions()
    {
        var row = new TokenUsageRow(
            DateTimeOffset.UtcNow,
            "thread-1",
            "project · thread-1",
            "gpt-6-astra",
            "high",
            "response-1",
            new(10, 5, 0, 2, 1, 12));
        var report = new TokenUsageReport([row]);

        var named = report.WithThreadNames(new Dictionary<string, string> { ["thread-1"] = "修复登录页面" });

        Assert.Equal("修复登录页面", Assert.Single(named.Rows).TaskLabel);
        Assert.Equal("修复登录页面", Assert.Single(named.Sessions).TaskLabel);
    }

    [Fact]
    public void GroupsTaskUsageAndBuildsPerModelTotals()
    {
        var now = DateTimeOffset.UtcNow;
        var rows = new[]
        {
            new TokenUsageRow(now, "session-1", "修复登录页面", "gpt-6-astra", "high", "response-1", new(100, 80, 0, 20, 5, 120)),
            new TokenUsageRow(now.AddMinutes(1), "session-child", "修复登录页面", "gpt-5.6-sol", "medium", "response-2", new(50, 10, 0, 10, 2, 60)),
        };

        var task = Assert.Single(new TokenUsageReport(rows).Tasks);

        Assert.Equal("修复登录页面", task.Name);
        Assert.Equal(180, task.Total.TotalTokens);
        Assert.Equal(2, task.CallCount);
        Assert.Equal(2, task.Models.Count);
        Assert.Contains(task.Models, model => model.Model == "gpt-6-astra" && model.Total.TotalTokens == 120);
        Assert.Contains(task.Models, model => model.Model == "gpt-5.6-sol" && model.Total.TotalTokens == 60);
    }

    [Fact]
    public void ParsesThreadNamesFromAppServerList()
    {
        var response = """
            {"id":2,"result":{"data":[{"id":"session-root","sessionId":"session-root","name":"修复登录页面"},{"id":"thread-child","sessionId":"session-root","name":null},{"id":"thread-2","name":null}],"nextCursor":null}}
            """;

        var names = AppServerThreadTitleParser.Parse(response);

        Assert.Equal("修复登录页面", names["session-root"]);
        Assert.Equal("修复登录页面", names["thread-child"]);
        Assert.DoesNotContain("thread-2", names.Keys);
    }

    [Fact]
    public async Task VisibilityCutoffPersistsWithoutDeletingCodexLogs()
    {
        var path = Path.Combine(TestPaths.Root, "token-cutoff", Guid.NewGuid().ToString("N"), "cutoff.txt");
        var cutoff = new DateTimeOffset(2026, 9, 10, 9, 30, 0, TimeSpan.Zero);
        var store = new TokenUsageVisibilityStore(path);

        await store.ClearBeforeAsync(cutoff);

        Assert.Equal(cutoff, store.ReadCutoff());
    }

    [Fact]
    public async Task ReadsDetailedUsageAndDeduplicatesResponseIds()
    {
        var root = Path.Combine(TestPaths.Root, "token-usage", Guid.NewGuid().ToString("N"));
        var sessions = Path.Combine(root, "sessions", "2026", "09", "10");
        Directory.CreateDirectory(sessions);
        var file = Path.Combine(sessions, "rollout-token-test.jsonl");
        var lines = new[]
        {
            "{\"timestamp\":\"2026-09-10T07:00:00Z\",\"type\":\"session_meta\",\"payload\":{\"id\":\"session-123456789\",\"cwd\":\"C:\\\\work\\\\sample-project\"}}",
            "{\"timestamp\":\"2026-09-10T07:00:01Z\",\"type\":\"turn_context\",\"payload\":{\"model\":\"gpt-6-astra\",\"effort\":\"high\"}}",
            UsageLine("2026-09-10T07:00:02Z", "response-1", 1000, 800, 20, 100, 50, 1100),
            UsageLine("2026-09-10T07:00:03Z", "response-1", 1000, 800, 20, 100, 50, 1100),
            "{\"timestamp\":\"2026-09-10T07:10:00Z\",\"type\":\"turn_context\",\"payload\":{\"model\":\"gpt-5.6-sol\",\"effort\":\"medium\"}}",
            UsageLine("2026-09-10T07:10:01Z", "response-2", 500, 100, 0, 50, 10, 550),
        };
        await File.WriteAllLinesAsync(file, lines);

        var report = await new CodexTokenUsageReader(root).ReadAsync(
            new DateTimeOffset(2026, 9, 9, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(2, report.Rows.Count);
        var session = Assert.Single(report.Sessions);
        Assert.Equal("session-123456789", session.SessionId);
        Assert.Equal(2, session.Responses.Count);
        Assert.Equal(1500, report.Total.InputTokens);
        Assert.Equal(900, report.Total.CachedInputTokens);
        Assert.Equal(20, report.Total.CacheWriteInputTokens);
        Assert.Equal(150, report.Total.OutputTokens);
        Assert.Equal(60, report.Total.ReasoningOutputTokens);
        Assert.Equal(1650, report.Total.TotalTokens);
        Assert.Equal(60, report.CacheHitPercent, 1);
        Assert.Contains(report.Rows, row => row.Model == "gpt-6-astra" && row.Effort == "high");
        Assert.All(report.Rows, row => Assert.DoesNotContain("prompt", row.TaskLabel, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ExportsDetailedRowsAsCsv()
    {
        var path = Path.Combine(TestPaths.Root, "token-export", Guid.NewGuid().ToString("N"), "usage.csv");
        var row = new TokenUsageRow(
            new DateTimeOffset(2026, 9, 10, 7, 0, 0, TimeSpan.Zero),
            "session-1",
            "sample-project · session-",
            "gpt-6-astra",
            "high",
            "response-1",
            new(1000, 800, 20, 100, 50, 1100));

        await TokenUsageCsvExporter.ExportAsync(path, [row]);

        var csv = await File.ReadAllTextAsync(path);
        Assert.Contains("Timestamp,Task,Session,Model,Effort,Input,CachedInput,CacheWriteInput,Output,ReasoningOutput,Total", csv);
        Assert.Contains("gpt-6-astra", csv);
        Assert.Contains("sample-project", csv);
    }

    private static string UsageLine(
        string timestamp,
        string responseId,
        long input,
        long cached,
        long cacheWrite,
        long output,
        long reasoning,
        long total) =>
        JsonSerializer.Serialize(new
        {
            timestamp,
            type = "token_usage_record",
            payload = new
            {
                response_id = responseId,
                usage = new
                {
                    input_tokens = input,
                    cached_input_tokens = cached,
                    cache_write_input_tokens = cacheWrite,
                    output_tokens = output,
                    reasoning_output_tokens = reasoning,
                    total_tokens = total,
                },
            },
        });
}
