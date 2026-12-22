using System.Globalization;
using System.Windows;

namespace CodexGuardian.App;

public static class Localization
{
    private const string ResourcePrefix = "Resources/Strings.";

    public static string LanguageCode { get; } = "zh-CN";
    public static bool IsChinese => LanguageCode == "zh-CN";
    public static string Pick(string chinese,string english) => IsChinese ? chinese : english;
    public static string QuotaName(string id,string name) => id=="codex" ? Pick("Codex 主额度","Codex main quota") : name;

    public static void Apply(string languageCode)
    {
        var resources = System.Windows.Application.Current.Resources.MergedDictionaries;
        var existing = resources.FirstOrDefault(dictionary =>
            dictionary.Source?.OriginalString.Contains(ResourcePrefix, StringComparison.OrdinalIgnoreCase) == true);
        var source=$"{ResourcePrefix}{LanguageCode}.xaml";
        if(existing?.Source.OriginalString.EndsWith(source,StringComparison.OrdinalIgnoreCase)!=true)
        {
            var replacement=new ResourceDictionary {Source=new Uri(source,UriKind.Relative)};
            if(existing is null)resources.Insert(0,replacement);
            else resources[resources.IndexOf(existing)]=replacement;
        }

        var culture = CultureInfo.GetCultureInfo(LanguageCode);
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
    }

    public static string Text(string key, params object[] arguments)
    {
        var template = System.Windows.Application.Current.TryFindResource(key) as string ?? key;
        return arguments.Length == 0
            ? template
            : string.Format(CultureInfo.CurrentCulture, template, arguments);
    }
}
