using System.Text.RegularExpressions;
using CodexGuardian.Core;

namespace CodexGuardian.Providers;

public sealed record ContextCompactionPolicy(long? ApplicableLimit,long? ConfiguredLimit,string Scope,bool MatchesSession);

public static class CodexContextPolicy
{
    public static ContextCompactionPolicy Read(ConversationContextSnapshot context)
    {
        if(context.AutoCompactLimit is { } recorded)return new(recorded,recorded,context.LimitScope,true);
        var path=Path.Combine(CodexStateThreadTitleProvider.ResolveCodexHome(),"config.toml");
        if(!File.Exists(path))return new(null,null,"total",false);
        var sections=new Dictionary<string,Dictionary<string,string>>(StringComparer.Ordinal);var section="";
        foreach(var raw in File.ReadLines(path))
        {
            var line=raw.Trim();if(line.StartsWith('[')){section=line.Trim('[',']');continue;}
            var match=Regex.Match(line,@"^(model|profile|model_context_window|model_auto_compact_token_limit|model_auto_compact_token_limit_scope)\s*=\s*([^#]+)");
            if(!match.Success)continue;
            if(!sections.TryGetValue(section,out var values))sections[section]=values=new(StringComparer.Ordinal);
            values[match.Groups[1].Value]=match.Groups[2].Value.Trim().Trim('"','\'');
        }
        var root=sections.GetValueOrDefault("")??new(StringComparer.Ordinal);
        if(root.TryGetValue("profile",out var profile) && sections.TryGetValue("profiles."+profile,out var overrides))
            foreach(var pair in overrides)root[pair.Key]=pair.Value;
        long? Number(string key)=>long.TryParse(root.GetValueOrDefault(key)?.Replace("_","",StringComparison.Ordinal),out var n)?n:null;
        var limit=Number("model_auto_compact_token_limit");var window=Number("model_context_window");
        // Match the recorded runtime window, including Codex's effective 95% window, before applying today's config to a session.
        var matches=root.TryGetValue("model",out var model) && ModelIdentity.Normalize(model)==ModelIdentity.Normalize(context.Model) &&
            window is { } declared && context.WindowTokens is { } observed && (observed==declared || observed==(long)(declared*.95));
        var effectiveLimit=matches && window is { } rawWindow ? Math.Min(limit??long.MaxValue,rawWindow*9/10) : (long?)null;
        return new(effectiveLimit,limit,root.GetValueOrDefault("model_auto_compact_token_limit_scope","total"),matches);
    }
}
