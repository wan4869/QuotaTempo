using System.Text;
using CodexGuardian.Core;

namespace CodexGuardian.Storage;

public static class TokenUsageCsvExporter
{
    public static Task ExportAsync(string destinationPath,IReadOnlyList<TokenUsageRow> rows,
        CancellationToken cancellationToken=default)=>ExportNamedAsync(destinationPath,rows,null,cancellationToken);

    public static async Task ExportNamedAsync(
        string destinationPath,
        IReadOnlyList<TokenUsageRow> rows,
        Func<TokenUsageRow,string>? label, CancellationToken cancellationToken=default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        var directory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var output = new StringBuilder();
        output.AppendLine("Timestamp,Task,Session,Model,Effort,Input,CachedInput,CacheWriteInput,Output,ReasoningOutput,Total");
        foreach (var row in rows.OrderByDescending(row => row.Timestamp))
        {
            output.Append(Escape(row.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture))).Append(',')
                .Append(Escape(label?.Invoke(row)??row.TaskLabel)).Append(',')
                .Append(Escape(row.SessionId)).Append(',')
                .Append(Escape(row.Model)).Append(',')
                .Append(Escape(row.Effort)).Append(',')
                .Append(row.Usage.InputTokens).Append(',')
                .Append(row.Usage.CachedInputTokens).Append(',')
                .Append(row.Usage.CacheWriteInputTokens).Append(',')
                .Append(row.Usage.OutputTokens).Append(',')
                .Append(row.Usage.ReasoningOutputTokens).Append(',')
                .Append(row.Usage.TotalTokens).AppendLine();
        }
        await File.WriteAllTextAsync(destinationPath, output.ToString(), new UTF8Encoding(true), cancellationToken)
            .ConfigureAwait(false);
    }

    private static string Escape(string value) =>
        value.IndexOfAny([',', '"', '\r', '\n']) >= 0
            ? $"\"{value.Replace("\"", "\"\"")}\""
            : value;
}
