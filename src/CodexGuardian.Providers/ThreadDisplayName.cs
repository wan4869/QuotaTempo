namespace CodexGuardian.Providers;

public static class ThreadDisplayName
{
    public static string SingleLine(string text)
    {
        var value=text.AsSpan().Trim();
        int end=value.IndexOfAny("\r\n\u0085\u2028\u2029");
        if(end>=0)value=value[..end].TrimEnd();
        if(value.StartsWith("# ",StringComparison.Ordinal))value=value[2..].TrimStart();
        if(value.Length<=100)return value.Length==text.Length ? text : value.ToString();
        var limit=char.IsHighSurrogate(value[99]) ? 99 : 100;
        return string.Concat(value[..limit],"…");
    }

    public static string Resolve(string? name,string? preview,string? workingDirectory=null)
    {
        if(!string.IsNullOrWhiteSpace(name))return SingleLine(name);
        var text=preview?.Trim()??"";
        if(!text.StartsWith("# Files mentioned by the user:",StringComparison.Ordinal) &&
           !text.StartsWith("# Files pasted by the user:",StringComparison.Ordinal))return SingleLine(text);
        if(!string.IsNullOrWhiteSpace(workingDirectory))
        {
            var directory=workingDirectory.Trim();
            return directory.StartsWith(@"\\?\",StringComparison.Ordinal) && directory.Length>6 && directory[5]==':' ? directory[4..] : directory;
        }
        var lines=text.Split('\n').Select(line=>line.Trim()).ToArray();
        var request=Array.IndexOf(lines,"## My request:");
        if(request>=0 && lines.Skip(request+1).FirstOrDefault(line=>line.Length>0) is {} body)return body;
        return "未命名对话";
    }
}
