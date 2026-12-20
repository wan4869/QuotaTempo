namespace CodexGuardian.Core;

public static class CodexSpeedMode
{
    private static readonly DateTimeOffset PromotionEnds = new(2027, 3, 1, 0, 0, 0, TimeSpan.FromHours(-8));

    public static string? Normalize(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        null or "" => null,
        "priority" => "fast",
        "ultra-fast" or "ultra_fast" or "ultra fast" => "ultrafast",
        var tier => tier,
    };

    internal static bool IsAstra63(string model) => ModelIdentity.Normalize(model) == "gpt-6.3-astra";

    internal static bool IsGpt62(string model) => ModelIdentity.Normalize(model) is "gpt-6.2-astra" or "gpt-6.2-sol";

    internal static int Gpt62BilledMultiplier(string mode, DateTimeOffset at) => mode == "fast" ? 2 : at < PromotionEnds ? 3 : 6;
}
