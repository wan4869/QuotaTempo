using System.Globalization;

namespace CodexGuardian.Core;

public static partial class ApiEquivalentCost
{
    private sealed record LiveCatalog(string Checked, Dictionary<(string Model,string Tier,bool Long),Rates> Entries);
    private const string ShortTable = "Model|Input|Output|Cached input";
    private const string LongTable = "Model|Short context input|Short context output|Short context cached input|Short context 30m write|Short context 12h write|Long context input|Long context output|Long context cached input|Long context 30m write|Long context 12h write";

    // Parse only the three text-token tables. Other sections use different units.
    // The built-in catalog remains available for retired models and offline use.
    public static bool TryApplyOfficialPrices(string page,DateTimeOffset checkedAt)
    {
        if(page.Length is 0 or > 524288 || !page.Contains("Prices per 1M tokens.",StringComparison.Ordinal)
            || !page.Contains("272,000 input tokens",StringComparison.Ordinal))return false;
        var entries=new Dictionary<(string Model,string Tier,bool Long),Rates>();
        string? tier=null;
        int columns=0;
        foreach(var source in page.Split('\n'))
        {
            var line=source.Trim();
            if(line.StartsWith('#'))
            {
                tier=line switch{
                    "### Standard pricing data"=>"",
                    "### Fast pricing data"=>"fast",
                    "### Ultrafast pricing data"=>"ultrafast",
                    _=>null
                };
                columns=0;
                continue;
            }
            if(tier is null)continue;
            if(!line.StartsWith('|')){columns=0;continue;}
            var cells=line.Trim('|').Split('|',StringSplitOptions.TrimEntries);
            if(cells[0]=="Model")
            {
                columns=string.Join('|',cells) switch{ShortTable=>4,LongTable=>11,_=>0};
                continue;
            }
            if(columns==0 || cells[0].StartsWith("---",StringComparison.Ordinal))continue;
            if(cells.Length!=columns)return false;
            var model=cells[0].Replace(" (<272K context length)","",StringComparison.Ordinal);
            if(model.Length is 0 or >100 || !model.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '.'))continue;
            model=ModelIdentity.Normalize(model);
            if(!TryRates(cells,1,out var shortRates) || !entries.TryAdd((model,tier,false),shortRates))return false;
            if(columns==4)entries[(model,tier,true)]=shortRates;
            else if(cells[6]!="-")
            {
                if(!TryRates(cells,6,out var longRates))return false;
                entries[(model,tier,true)]=longRates;
            }
            else if(cells.Skip(6).Any(c=>c!="-"))return false;
        }
        if(!entries.Keys.Any(k=>k.Tier.Length==0) || entries.Count>2000)return false;
        var merged=new Dictionary<(string Model,string Tier,bool Long),Rates>(Prices);
        foreach(var (key,rates) in entries)
        {
            if(!entries.ContainsKey((key.Model,"",false)))continue;
            merged[key]=rates;
            if(!key.Long && !entries.ContainsKey((key.Model,key.Tier,true)))merged.Remove((key.Model,key.Tier,true));
        }
        _live=new(BeijingUsage.Date(checkedAt).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),merged);
        Interlocked.Increment(ref _revision);
        return true;
    }

    private static bool TryRates(string[] cells,int start,out Rates result)
    {
        result=default;
        static decimal? Price(string s)=>s.StartsWith('$') &&
            decimal.TryParse(s.AsSpan(1),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var n)
            && n is >0 and <=100000 ? n : null;
        var input=Price(cells[start]);
        var output=Price(cells[start+1]);
        var cached=Price(cells[start+2]);
        var write=cells.Length==4 ? null : Price(cells[start+3]);
        if(input is null || output is null || cached is null && cells[start+2]!="-" ||
            cells.Length!=4 && write is null && cells[start+3]!="-")return false;
        result=new(input.Value,cached,write??input.Value,output);
        return true;
    }
}
