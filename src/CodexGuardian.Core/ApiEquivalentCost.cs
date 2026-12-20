using System.Text.Json;
using System.Text.RegularExpressions;
namespace CodexGuardian.Core;

public static class ModelIdentity
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string,string> NormalizedNames=new(StringComparer.Ordinal);
    public static string Normalize(string model)=>NormalizedNames.GetOrAdd(model,NormalizeCore);
    private static string NormalizeCore(string model)
    {
        var name=Regex.Replace(model.Trim().ToLowerInvariant().Replace("openai/","",StringComparison.Ordinal).Replace('‑','-').Replace('‐','-'),@"[\s_]+","-");
        name=Regex.Replace(name,@"^gpt-?(\d)","gpt-$1");
        name=Regex.Replace(name,@"^(gpt-\d+(?:\.\d+)?)(astra|sol|terra|luna|mini)$","$1-$2");
        name=Regex.Replace(name,@"-\d{4}-\d{2}-\d{2}$","");
        return name is "6.3-astra" or "6.3astra" or "astra-6.3" or "gpt-6-3-astra" or "gpt-6.3astra" ? "gpt-6.3-astra" : name;
    }
    public static bool IsUserFacing(string model)=>Normalize(model)!="codex-auto-review";
}
public enum TokenCostPart { All, Input, CachedInput, UncachedInput, Output, ReasoningOutput }
public sealed record ApiValue(decimal Usd,long PricedTokens,long UnpricedTokens,int MissingDetails=0)
{
    public bool Complete=>UnpricedTokens==0 && MissingDetails==0;
}
public static partial class ApiEquivalentCost
{
    public static string PriceDate=>_live?.Checked??Catalog.RootElement.GetProperty("asOf").GetString()!;
    public static int Revision=>Volatile.Read(ref _revision);
    private static int _revision;
    private static volatile LiveCatalog? _live;
    public static bool HasModel(string name)
    {
        var key=(ModelIdentity.Normalize(name),"",false);
        return (_live?.Entries??Prices).ContainsKey(key);
    }
    private static readonly JsonDocument Catalog=JsonDocument.Parse(typeof(ApiEquivalentCost).Assembly.GetManifestResourceStream("CodexGuardian.Core.ApiPrices.json")!);
    private readonly record struct Rates(decimal Input,decimal? Cached,decimal Write,decimal? Output);
    private static readonly Dictionary<(string Model,string Tier,bool Long),Rates> Prices=ReadPrices();
    private static Dictionary<(string,string,bool),Rates> ReadPrices()
    {
        var result=new Dictionary<(string,string,bool),Rates>();
        void Add(JsonElement models,string tier)
        {
            foreach(var model in models.EnumerateObject())
            {
                decimal? Read(string key)=>model.Value.TryGetProperty(key,out var value) && value.ValueKind==JsonValueKind.Number ? value.GetDecimal() : null;
                if(Read("input") is not {} input)continue;
                var standard=new Rates(input,Read("cached"),Read("write")??input,Read("output"));
                result[(model.Name,tier,false)]=standard;
                if(Read("longInput") is {} longer)
                    result[(model.Name,tier,true)]=new(longer,Read("longCached"),Read("longWrite")??longer,Read("longOutput"));
                else if(tier.Length==0)result[(model.Name,tier,true)]=standard;
            }
        }
        Add(Catalog.RootElement.GetProperty("models"),"");
        foreach(var tier in Catalog.RootElement.GetProperty("serviceTiers").EnumerateObject())Add(tier.Value,tier.Name);
        return result;
    }
    public static ApiValue Calculate(IEnumerable<TokenUsageRow> rows,TokenCostPart part=TokenCostPart.All)
    {
        var prices=_live?.Entries??Prices;
        decimal cost=0;long priced=0,missing=0;var missingDetails=0;
        foreach(var row in rows)
        {
            if(!ModelIdentity.IsUserFacing(row.Model))continue;
            var u=row.Usage;var count=part switch {TokenCostPart.Input=>u.InputTokens,TokenCostPart.CachedInput=>u.CachedInputTokens,TokenCostPart.UncachedInput=>u.InputTokens-u.CachedInputTokens,TokenCostPart.Output=>u.OutputTokens,TokenCostPart.ReasoningOutput=>u.ReasoningOutputTokens,_=>u.TotalTokens};
            if(u.TotalTokens<0 || u.InputTokens<0 || u.CachedInputTokens<0 || u.CacheWriteInputTokens<0 || u.OutputTokens<0 ||
                u.ReasoningOutputTokens<0 || u.ReasoningOutputTokens>u.OutputTokens || u.CachedInputTokens>u.InputTokens ||
                u.CacheWriteInputTokens>u.InputTokens-u.CachedInputTokens)
            {missing+=Math.Max(0,u.TotalTokens);missingDetails++;continue;}
            if(count==0 && u.TotalTokens>0 && u.InputTokens+u.OutputTokens!=u.TotalTokens){missingDetails++;continue;}
            if(count==0)continue;
            if(u.InputTokens+u.OutputTokens!=u.TotalTokens || u.CachedInputTokens+u.CacheWriteInputTokens>u.InputTokens)
            {missing+=count;continue;}
            var exact=row.Model.Trim().ToLowerInvariant().Replace("openai/","",StringComparison.Ordinal);
            var model=prices.ContainsKey((exact,"",false)) ? exact : ModelIdentity.Normalize(row.Model);
            var tier=CodexSpeedMode.Normalize(row.ServiceTier);
            var multiplier=1m;
            var priceTier="";
            if (CodexSpeedMode.IsAstra63(model) && tier == "fast" && !prices.ContainsKey((model,tier,false)))multiplier=2;
            else if(CodexSpeedMode.IsGpt62(model) && (tier=="ultrafast" || tier=="fast" && !prices.ContainsKey((model,tier,false))))
                multiplier=CodexSpeedMode.Gpt62BilledMultiplier(tier,row.Timestamp);
            else if(tier is not (null or "default" or "standard" or "auto"))priceTier=tier;
            if(!prices.TryGetValue((model,priceTier,u.InputTokens>272000),out var rates) ||
                priceTier.Length!=0 && !prices.ContainsKey((model,"",false)))
            {missing+=count;continue;}
            var (input,cached,write,output)=rates;
            if((u.CachedInputTokens>0 && cached is null && part is TokenCostPart.All or TokenCostPart.Input or TokenCostPart.CachedInput) || (output is null && part is TokenCostPart.All or TokenCostPart.Output or TokenCostPart.ReasoningOutput))
            {missing+=count;continue;}
            var ordinary=u.InputTokens-u.CachedInputTokens-u.CacheWriteInputTokens;
            var inputCost=ordinary*input+u.CachedInputTokens*(cached??0)+u.CacheWriteInputTokens*write;
            cost+=multiplier*(part switch {TokenCostPart.Input=>inputCost,TokenCostPart.UncachedInput=>ordinary*input+u.CacheWriteInputTokens*write,TokenCostPart.CachedInput=>u.CachedInputTokens*(cached??0),TokenCostPart.Output=>u.OutputTokens*(output??0),TokenCostPart.ReasoningOutput=>u.ReasoningOutputTokens*(output??0),_=>inputCost+u.OutputTokens*(output??0)})/1_000_000m;
            priced+=count;
        }
        return new(cost,priced,missing,missingDetails);
    }
}
