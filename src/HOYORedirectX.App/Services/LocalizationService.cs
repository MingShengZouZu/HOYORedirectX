using System.Windows;

namespace HOYORedirectX.App.Services;

public static class LocalizationService
{
    private static ResourceDictionary? _currentDict;
    public static string CurrentLanguage { get; private set; } = "zh-CN";
    public static event Action? LanguageChanged;

    public static void Apply(string? language)
    {
        string code = string.Equals(language, "en-US", StringComparison.OrdinalIgnoreCase) ? "en-US" : "zh-CN";
        CurrentLanguage = code;

        var app = System.Windows.Application.Current;
        if (app is null) return;

        var dict = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/Resources/Strings.{code}.xaml", UriKind.Absolute)
        };

        if (_currentDict is not null)
            app.Resources.MergedDictionaries.Remove(_currentDict);

        app.Resources.MergedDictionaries.Add(dict);
        _currentDict = dict;
        LanguageChanged?.Invoke();
    }

    public static string Get(string key, string fallback = "")
    {
        if (_currentDict is not null && _currentDict[key] is string s) return s;
        var app = System.Windows.Application.Current;
        if (app?.TryFindResource(key) is string res) return res;
        return string.IsNullOrEmpty(fallback) ? key : fallback;
    }

    public static string Format(string key, params object[] args)
    {
        string fmt = Get(key);
        try { return string.Format(fmt, args); }
        catch { return fmt; }
    }
}
