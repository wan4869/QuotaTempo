using CodexGuardian.Core;

namespace CodexGuardian.Tests;

public sealed class Astra63QuotaTests
{
    private const string Model = "gpt-6.3-astra";
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 9, 30, 0, TimeSpan.Zero);
    private static readonly TokenUsageCounters Mix = new(200_000, 100_000, 0, 10_000, 2_000, 210_000);
    private static TokenUsageRow Row(string name, string model = Model, string? speed = null)
        => new(Now.AddMinutes(-5), name, name, model, "high", name, Mix) { ServiceTier = speed };
    private static QuotaHistoryEntry Sample(int offset, int balance)
        => new(Now.AddMinutes(offset), null, balance, null, Now.AddDays(4), "test", AccountScope: "one");

    [Theory]
    [InlineData("GPT-6.3 Astra")]
    [InlineData("openai/GPT‑6.3-Astra-2026-12-11")]
    [InlineData("gpt6.3astra")]
    [InlineData("6.3 Astra")]
    [InlineData("GPT_6_3_ASTRA")]
    public void NormalizesOnlyKnownAstraNames(string name)
    {
        Assert.Equal(Model, ModelIdentity.Normalize(name));
        Assert.NotEqual(Model, ModelIdentity.Normalize("gpt-6.3-astra-law"));
        Assert.Null(CreditTokenProjection.Credits("gpt-6.3-sol", Mix));
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData("standard", 1)]
    [InlineData("priority", 2)]
    [InlineData("fast", 2)]
    public void KeepsCreditsAndApiSeparateFromIncludedQuota(string? speed, int factor)
    {
        var row = Row("new", "GPT-6.3 Astra", speed);
        var previous = Row("old", "gpt-6.2-astra", speed);
        Assert.Equal(31d * factor, CreditTokenProjection.Credits(row)!.Value, 9);
        Assert.Equal(31d * factor / 3, CreditTokenProjection.IncludedWeight(row)!.Value, 9);
        Assert.Equal(CreditTokenProjection.Credits(previous), CreditTokenProjection.Credits(row));
        var value = ApiEquivalentCost.Calculate([row]);
        Assert.True(value.Complete);
        Assert.Equal(1.24m * factor, value.Usd);
        Assert.Equal(0.04m * factor, ApiEquivalentCost.Calculate([row], TokenCostPart.CachedInput).Usd);
    }

    [Fact]
    public void LongInputUsesWholeRequestRatesAndUnknownSpeedIsUnmatched()
    {
        var row = Row("long") with { Usage = new(300_000, 100_000, 20_000, 10_000, 0, 310_000) };
        Assert.Equal(3.96m, ApiEquivalentCost.Calculate([row]).Usd);
        var unknown = row with { ServiceTier = "ultra_fast" };
        Assert.Null(CreditTokenProjection.IncludedWeight(unknown));
        Assert.Null(CreditTokenProjection.Credits(unknown));
        Assert.False(ApiEquivalentCost.Calculate([unknown]).Complete);
    }

    [Fact]
    public void AllocatesOnlyObservedPointsAcrossMixedModelsAndSpeeds()
    {
        TokenUsageRow[] rows = [Row("new"), Row("old", "gpt-6.2-astra"), Row("fast", speed: "priority")];
        QuotaHistoryEntry[] history = [Sample(-35, 98), Sample(0, 92)];
        var allocation = TaskQuotaUsage.Calculate(rows, history);
        Assert.Equal(6, allocation.ForRows(rows).Points!.Value, 8);
        Assert.Equal(1, allocation.ForRows([rows[0]]).Points!.Value, 8);
        Assert.Equal(3, allocation.ForRows([rows[1]]).Points!.Value, 8);
        Assert.Equal(2, allocation.ForRows([rows[2]]).Points!.Value, 8);
        var scenario = new ModelQuotaScenario(Model, rows, history, new(8, 10080, Now.AddDays(4)), Now, Now.AddDays(-1));
        Assert.Equal(3, scenario.ActualPoints(rows[1])!.Value, 8);
        Assert.Equal(1, scenario.FuturePoints(rows[1])!.Value, 8);
        Assert.Null(TaskQuotaUsage.Calculate(rows, [history[0]]).ForRows(rows).Points);
        Assert.Null(TaskQuotaUsage.Calculate(rows, [history[0], history[1] with { AccountScope = "two" }]).ForRows(rows).Points);
        Assert.Null(TaskQuotaUsage.Calculate([..rows, Row("unknown", "new-model")], history).ForRows(rows).Points);
    }
}
