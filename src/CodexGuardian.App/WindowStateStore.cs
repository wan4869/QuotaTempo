using System.Text.Json;
using System.IO;
using CodexGuardian.Storage;

namespace CodexGuardian.App;

public sealed record GuardianWindowState(double Left, double Top, bool IsCollapsed, bool IsMoveLocked = true, DockCorner? Corner = null, string? Monitor = null, DockEdge? Edge = null, double EdgeOffset = 0);

public sealed class WindowStateStore
{
    private readonly string _path = GuardianDataPaths.GetFilePath("window-state.json");

    public GuardianWindowState? Load()
    {
        if (!File.Exists(_path)) return null;
        try
        {
            return JsonSerializer.Deserialize<GuardianWindowState>(File.ReadAllText(_path));
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public async Task SaveAsync(GuardianWindowState state)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            await File.WriteAllTextAsync(_path, JsonSerializer.Serialize(state));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Position persistence must never interrupt quota monitoring.
        }
    }
}
