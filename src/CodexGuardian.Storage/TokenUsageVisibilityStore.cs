namespace CodexGuardian.Storage;

public sealed class TokenUsageVisibilityStore(string? path = null)
{
    private readonly string _path = path ?? GuardianDataPaths.GetFilePath("token-usage-cutoff.txt");

    public DateTimeOffset ReadCutoff()
    {
        if (!File.Exists(_path)) return DateTimeOffset.MinValue;
        try
        {
            return DateTimeOffset.TryParse(
                File.ReadAllText(_path),
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind,
                out var cutoff)
                ? cutoff
                : DateTimeOffset.MinValue;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return DateTimeOffset.MinValue;
        }
    }

    public async Task ClearBeforeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(
            _path,
            cutoff.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            cancellationToken).ConfigureAwait(false);
    }
}
