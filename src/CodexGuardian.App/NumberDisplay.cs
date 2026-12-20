using CodexGuardian.Core;
namespace CodexGuardian.App;
internal static class NumberDisplay
{
    public static string Compact(long value)
    {
        var mode=(System.Windows.Application.Current as App)?.Settings.NumberDisplayMode??"Full";
        return mode switch
        {
            "ChineseCompact"=>value switch {>=100_000_000=>$"{value/100_000_000d:0.##}亿",>=10_000=>$"{value/10_000d:0.#}万",_=>Format(value)},
            "EnglishCompact"=>value switch {>=1_000_000_000=>$"{value/1_000_000_000d:0.##}B",>=1_000_000=>$"{value/1_000_000d:0.##}M",>=1_000=>$"{value/1_000d:0.##}K",_=>Format(value)},
            _=>Format(value)
        };
    }
    public static string Format(long value)
    {
        var mode=(System.Windows.Application.Current as App)?.Settings.NumberGroupingMode??"ThreeDigits";
        return NumberGroupingFormatter.Format(value,mode=="ThreeDigits"?3:4);
    }
}
