using System.Net.Http;
using System.Text.Json;
using CodexGuardian.Core;

namespace CodexGuardian.Providers;

public sealed record CommunityResetSignal(DateTimeOffset UpdatedAt, double Probability24Hours,
    double Probability48Hours, string Confidence, DateTimeOffset? MessageAt, Uri? MessageUrl, string? MessageKind,
    ResetAnnouncement? Announcement = null, bool FullPostRetrieved = false)
{
    public bool IsCurrent(DateTimeOffset now) => UpdatedAt <= now.AddMinutes(5) && now - UpdatedAt <= TimeSpan.FromHours(6);
}

public sealed class CommunityResetSignalProvider : IDisposable
{
    public const string SourceUrl = "https://codex-reset.com/api/forecast";
    private readonly HttpClient _client = new() { Timeout = TimeSpan.FromSeconds(10) };

    public CommunityResetSignalProvider() => _client.DefaultRequestHeaders.UserAgent.ParseAdd("CodexQuotaDesk/1.0");

    public async Task<CommunityResetSignal> ReadAsync(CancellationToken cancellationToken = default)
    {
        var json = await _client.GetStringAsync(SourceUrl, cancellationToken).ConfigureAwait(false);
        var signal = Parse(json);
        if (signal.MessageUrl is null) return signal;
        var postId = signal.MessageUrl.Segments.Last().Trim('/');
        if (!postId.All(char.IsAsciiDigit)) return signal;
        try
        {
            var post = await _client.GetStringAsync($"https://api.fxtwitter.com/thsottiaux/status/{postId}", cancellationToken).ConfigureAwait(false);
            var announcement = ParsePost(post, postId);
            return signal with { Announcement = announcement, FullPostRetrieved = true, MessageAt = announcement.PostedAt };
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or FormatException or InvalidOperationException or ArgumentOutOfRangeException)
        {
            // A summary cannot establish a scheduled automatic reset when the full post is unavailable.
            return signal;
        }
    }

    public static ResetAnnouncement ParsePost(string json, string expectedId)
    {
        using var doc = JsonDocument.Parse(json);
        var tweet = doc.RootElement.GetProperty("tweet");
        var author = tweet.GetProperty("author").GetProperty("screen_name").GetString();
        if (!string.Equals(author, "thsottiaux", StringComparison.OrdinalIgnoreCase) || tweet.GetProperty("id").GetString() != expectedId)
            throw new JsonException("The public post does not match the requested Tibo post.");
        var text = tweet.GetProperty("text").GetString();
        if (string.IsNullOrWhiteSpace(text)) throw new JsonException("No complete post text.");
        var posted = DateTimeOffset.FromUnixTimeSeconds(tweet.GetProperty("created_timestamp").GetInt64());
        return TiboResetInterpreter.Interpret(text, posted);
    }

    public static CommunityResetSignal Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var probabilities = root.GetProperty("probabilities");
        var p24 = probabilities.GetProperty("raw_24h").GetDouble();
        var p48 = probabilities.GetProperty("raw_48h").GetDouble();
        if (!double.IsFinite(p24) || !double.IsFinite(p48) || p24 < 0 || p48 > 1 || p24 > p48)
            throw new JsonException("Invalid public reset probability.");
        var updated = root.GetProperty("updated_at").GetDateTimeOffset();
        DateTimeOffset? at = null;
        Uri? link = null;
        string? kind = null;
        foreach (var field in new[] { "official_signal", "latest_alert", "latest_hint" })
        {
            if (!root.TryGetProperty(field, out var message) || message.ValueKind != JsonValueKind.Object) continue;
            if (!(message.TryGetProperty("at", out var time) || message.TryGetProperty("source_at", out time)) ||
                time.ValueKind != JsonValueKind.String || !time.TryGetDateTimeOffset(out var timestamp)) continue;
            if (at is not null && timestamp <= at) continue;
            if (message.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.String &&
                Uri.TryCreate(url.GetString(), UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.Host == "x.com" && uri.AbsolutePath.StartsWith("/thsottiaux/status/", StringComparison.Ordinal))
            {
                at = timestamp;
                link = uri;
                kind = message.TryGetProperty("signal_type", out var type) && type.ValueKind == JsonValueKind.String ? type.GetString() : null;
            }
        }
        var confidence = root.TryGetProperty("confidence", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "unknown";
        return new(updated, p24, p48, confidence, at, link, kind);
    }

    public void Dispose() => _client.Dispose();
}
