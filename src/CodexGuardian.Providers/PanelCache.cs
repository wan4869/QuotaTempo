using System.Text.Json;

namespace CodexGuardian.Providers;

// Only local display data goes here. Do not persist credentials, chat content,
// thread titles or project directories. Keep a single complete snapshot per file.
internal static class PanelCache
{
    internal static string FileFor(string home,string label)
    {
        var key=System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(home)));
        return Path.Combine(CodexGuardian.Storage.GuardianDataPaths.RootDirectory,label+"-"+Convert.ToHexString(key.AsSpan(0,12))+".json");
    }

    internal static T? Read<T>(string path) where T:class
    {
        try
        {
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            return file.Length is >0 and <=524288 ? JsonSerializer.Deserialize<T>(file) : null;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException){return null;}
    }

    internal static void Write<T>(string path,T value)
    {
        var stage=path+"."+Environment.ProcessId+".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var bytes=JsonSerializer.SerializeToUtf8Bytes(value);
            if(bytes.Length>524288)return;
            File.WriteAllBytes(stage,bytes);
            File.Move(stage,path,true);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){ }
    }
}
