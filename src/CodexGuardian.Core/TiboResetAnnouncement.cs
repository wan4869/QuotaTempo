using System.Globalization;
using System.Text.RegularExpressions;

namespace CodexGuardian.Core;

public enum ResetAnnouncementKind { Unclear, Automatic, ResetCard, Completed, Cancelled }

public sealed record ResetAnnouncement(ResetAnnouncementKind Kind, DateTimeOffset PostedAt,
    DateTimeOffset? WindowStart, DateTimeOffset? Deadline, bool IsDateOnly, string Evidence, string Scope)
{
    public DateTimeOffset PostedInBayArea => TimeZoneInfo.ConvertTime(PostedAt, TiboResetInterpreter.BayArea);
    public DateTimeOffset? BudgetDeadline(DateTimeOffset now, string? plan, bool hasAstraUsage)
    {
        if (Kind != ResetAnnouncementKind.Automatic || Deadline <= now || PostedAt > now.AddMinutes(5)) return null;
        if (Scope == "astra" && !hasAstraUsage || Scope == "free" && !string.Equals(plan, "free", StringComparison.OrdinalIgnoreCase)) return null;
        return Deadline;
    }
}

public static class TiboResetInterpreter
{
    public static TimeZoneInfo BayArea { get; } = TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "Pacific Standard Time" : "America/Los_Angeles");
    public static TimeSpan BeijingOffset { get; } = TimeSpan.FromHours(8);

    public static ResetAnnouncement Interpret(string text, DateTimeOffset postedAt)
    {
        var normalized = text.Replace('’', '\'').Replace("p.m.", "pm", StringComparison.OrdinalIgnoreCase).Replace("a.m.", "am", StringComparison.OrdinalIgnoreCase);
        var sentences = Regex.Split(normalized, @"(?<=[.!?])\s+|[\r\n]+")
            .Where(s => Match(s, @"\breset\b|\bresets\b")).ToArray();
        var evidence = sentences.LastOrDefault()?.Trim() ?? string.Empty;
        var scope = Match(normalized, @"\bastra users\b|\bfor astra\b|\bastra only\b") ? "astra" : Match(normalized, @"\bfree users\b|\bfree tier\b") ? "free" : "all";
        ResetAnnouncement Result(ResetAnnouncementKind kind) => new(kind, postedAt, null, null, false, evidence, scope);
        if (sentences.Length == 0) return Result(ResetAnnouncementKind.Unclear);
        // Manual credits never imply automatic account refills, even if the post includes a delivery date.
        if (Match(normalized, @"\breset (cards?|credits?|tokens?)\b|\bmanual reset\b|\bredeem\b|\bclaim.{0,30}reset\b"))
            return Result(ResetAnnouncementKind.ResetCard);
        var sentence = sentences.Last();
        if (Match(sentence, @"\b(won't|will not|no|not|cannot|can't)\b.{0,40}\breset\b|\breset\b.{0,40}\b(cancelled|canceled|not happening|not planned)\b"))
            return Result(ResetAnnouncementKind.Cancelled);
        if (sentence.Contains('?') || Match(sentence, @"\b(maybe|might|may|could|hopefully|hope|considering|possibly|if)\b"))
            return Result(ResetAnnouncementKind.Unclear);
        if (Match(sentence, @"\b(already|just|have|has)\b.{0,20}\breset\b|\breset\b.{0,30}\b(landed|completed|is live|has landed)\b"))
            return Result(ResetAnnouncementKind.Completed);
        if (!Match(sentence, @"\b(will|we'll|i'll|going to)\b.{0,60}\breset\b|\breset\b.{0,70}\b(landing|coming|happening|scheduled|by|at|tomorrow|tonight)\b"))
            return Result(ResetAnnouncementKind.Unclear);

        var zone = Match(sentence, @"\b(UTC|GMT)\b") ? TimeZoneInfo.Utc
            : Match(sentence, @"\bPST\b") ? TimeZoneInfo.CreateCustomTimeZone("PST", TimeSpan.FromHours(-8), "PST", "PST")
            : Match(sentence, @"\bPDT\b") ? TimeZoneInfo.CreateCustomTimeZone("PDT", TimeSpan.FromHours(-7), "PDT", "PDT") : BayArea;
        var localPost = TimeZoneInfo.ConvertTime(postedAt, zone);
        var date = localPost.Date;
        var explicitDate = false;
        var iso = Regex.Match(sentence, @"\b\d{4}-\d{2}-\d{2}\b");
        if (iso.Success)
        {
            if (!DateTime.TryParseExact(iso.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) return Result(ResetAnnouncementKind.Unclear);
            explicitDate = true;
        }
        else
        {
            var month = Regex.Match(sentence, @"\b(Jan(?:uary)?|Feb(?:ruary)?|Mar(?:ch)?|Apr(?:il)?|May|Jun(?:e)?|Jul(?:y)?|Aug(?:ust)?|Sep(?:tember)?|Oct(?:ober)?|Nov(?:ember)?|Dec(?:ember)?)\.?\s+(\d{1,2})(?:st|nd|rd|th)?(?:,?\s+(\d{4}))?\b", RegexOptions.IgnoreCase);
            if (month.Success)
            {
                var year = month.Groups[3].Success ? month.Groups[3].Value : localPost.Year.ToString(CultureInfo.InvariantCulture);
                if (!DateTime.TryParse($"{month.Groups[1].Value} {month.Groups[2].Value} {year}", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) return Result(ResetAnnouncementKind.Unclear);
                explicitDate = true;
            }
            else if (Match(sentence, @"\btomorrow\b")) date = date.AddDays(1);
            else
            {
                var weekday = Regex.Match(sentence, @"\b(Monday|Tuesday|Wednesday|Thursday|Friday|Saturday|Sunday)\b", RegexOptions.IgnoreCase);
                if (weekday.Success)
                {
                    var day = Enum.Parse<DayOfWeek>(weekday.Value, true);
                    var delta = ((int)day - (int)date.DayOfWeek + 7) % 7;
                    if (delta == 0 && Match(sentence, @"\bnext\b")) delta = 7;
                    date = date.AddDays(delta);
                }
            }
        }
        var dateOnly = false;
        DateTime start;
        DateTime end;
        if (Match(sentence, @"\bmidnight\b"))
        {
            end = explicitDate && Match(sentence, @"\bat midnight\b") ? date : date.AddDays(1);
            start = end;
        }
        else if (Match(sentence, @"\bnoon\b")) start = end = date.AddHours(12);
        else
        {
            var clock = Regex.Match(sentence, @"\b(?:at|by|before)\s+(\d{1,2})(?::(\d{2}))?\s*(am|pm)?\b", RegexOptions.IgnoreCase);
            if (clock.Success)
            {
                var hour = int.Parse(clock.Groups[1].Value, CultureInfo.InvariantCulture);
                var minute = clock.Groups[2].Success ? int.Parse(clock.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
                if (clock.Groups[3].Success)
                {
                    if (hour is < 1 or > 12) return Result(ResetAnnouncementKind.Unclear);
                    hour = hour % 12 + (clock.Groups[3].Value.Equals("pm", StringComparison.OrdinalIgnoreCase) ? 12 : 0);
                }
                else if (!clock.Groups[2].Success) return Result(ResetAnnouncementKind.Unclear);
                if (hour > 23 || minute > 59) return Result(ResetAnnouncementKind.Unclear);
                start = end = date.AddHours(hour).AddMinutes(minute);
            }
            else if (explicitDate || Match(sentence, @"\b(today|tomorrow|tonight|Monday|Tuesday|Wednesday|Thursday|Friday|Saturday|Sunday)\b"))
            {
                start = date.AddHours(Match(sentence, @"\btonight\b") ? 18 : 0);
                end = date.AddDays(1);
                dateOnly = true;
            }
            else return Result(ResetAnnouncementKind.Unclear);
        }
        start = DateTime.SpecifyKind(start, DateTimeKind.Unspecified);
        end = DateTime.SpecifyKind(end, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(start) || zone.IsInvalidTime(end) || zone.IsAmbiguousTime(start) || zone.IsAmbiguousTime(end))
            return Result(ResetAnnouncementKind.Unclear);
        var deadline = new DateTimeOffset(end, zone.GetUtcOffset(end));
        if (deadline <= postedAt) return Result(ResetAnnouncementKind.Unclear);
        var windowStart = new DateTimeOffset(start, zone.GetUtcOffset(start));
        if (dateOnly && windowStart < postedAt) windowStart = postedAt;
        return new(ResetAnnouncementKind.Automatic, postedAt, windowStart, deadline, dateOnly, evidence, scope);
    }

    private static bool Match(string text, string pattern) => Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
