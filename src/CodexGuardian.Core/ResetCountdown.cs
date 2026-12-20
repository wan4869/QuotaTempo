using System.Globalization;

namespace CodexGuardian.Core;

public static class ResetCountdown
{
    public static string Format(DateTimeOffset resetAt, DateTimeOffset now, bool chinese)
    {
        if (resetAt <= now) return chinese ? "等待重置" : "Reset due";
        var left = TimeSpan.FromSeconds(Math.Ceiling((resetAt - now).TotalSeconds));
        return chinese
            ? string.Create(CultureInfo.InvariantCulture, $"{left.Days}天{left.Hours:00}时{left.Minutes:00}分{left.Seconds:00}秒")
            : string.Create(CultureInfo.InvariantCulture, $"{left.Days}d {left.Hours:00}:{left.Minutes:00}:{left.Seconds:00}");
    }
}
