using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace Relay.Manager.Services;

/// <summary>
/// User-interface languages. Texts are written in English in the XAML and the code; a language file
/// (Localization/&lt;code&gt;.json, embedded) maps each English text to its translation. Every element is
/// translated as it loads (a class handler for FrameworkElement.Loaded), so pages, flyouts, menus and rows
/// built in code are covered without changing their markup; texts the code sets later go through
/// <see cref="T"/> / <see cref="F"/>. Missing translations fall back to English.
/// </summary>
public static class Loc
{
    public sealed record Language(string Code, string Name);

    public static readonly IReadOnlyList<Language> Languages = new[]
    {
        new Language("", "Windows default"),
        new Language("en", "English"),
        new Language("hu", "Magyar"),
        new Language("de", "Deutsch"),
        new Language("pl", "Polski"),
        new Language("ja", "日本語"),
        new Language("fr", "Français"),
        new Language("es", "Español"),
    };

    private static Dictionary<string, string> _map = new();
    private static readonly string[] Properties = { "Text", "Content", "Header", "ToolTip", "Title", "Message", "PlaceholderText" };
    private static readonly ConcurrentDictionary<Type, DependencyProperty[]> PropsByType = new();
    private static bool _hooked;

    /// <summary>The language in use ("en", "hu", "de", "pl", "ja").</summary>
    public static string Current { get; private set; } = "en";

    /// <summary>Loads the language (setting "" = Windows' display language) and hooks element loading.</summary>
    public static void Init(string? setting)
    {
        string code = string.IsNullOrWhiteSpace(setting) ? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName : setting.Trim().ToLowerInvariant();
        if (Languages.All(l => l.Code != code) || code == "") code = "en";
        Current = code;
        _map = code == "en" ? new() : Load(code);
        if (code != "en")
        {
            try
            {
                var culture = CultureInfo.GetCultureInfo(code);
                CultureInfo.DefaultThreadCurrentUICulture = culture;
            }
            catch (CultureNotFoundException) { }
        }
        Log.Info($"Language: {code} ({_map.Count} translated texts)");
        if (!_hooked && _map.Count > 0)
        {
            _hooked = true;
            EventManager.RegisterClassHandler(typeof(FrameworkElement), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) =>
            {
                if (s is DependencyObject d) TranslateElement(d);
            }), handledEventsToo: true);
        }
    }

    internal static Dictionary<string, string> Load(string code)
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"Relay.Manager.Localization.{code}.json");
            if (stream == null) return new();
            return JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? new();
        }
        catch (Exception ex)
        {
            Log.Error("Language file " + code, ex);
            return new();
        }
    }

    /// <summary>The translation of an English text (the text itself when there is none).</summary>
    public static string T(string english) =>
        english.Length > 0 && _map.TryGetValue(english, out var t) && !string.IsNullOrEmpty(t) ? t : english;

    /// <summary>Translates a format string, then fills it in (placeholders {0}, {1} stay in the translations).</summary>
    public static string F(string englishFormat, params object?[] args)
    {
        try { return string.Format(CultureInfo.CurrentCulture, T(englishFormat), args); }
        catch (FormatException) { return string.Format(CultureInfo.CurrentCulture, englishFormat, args); }
    }

    private static DependencyProperty[] PropsFor(Type type) => PropsByType.GetOrAdd(type, t =>
    {
        var list = new List<DependencyProperty>();
        foreach (var name in Properties)
        {
            for (var x = t; x != null && x != typeof(object); x = x.BaseType)
            {
                var f = x.GetField(name + "Property", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
                if (f?.GetValue(null) is DependencyProperty dp)
                {
                    list.Add(dp);
                    break;
                }
            }
        }
        return list.ToArray();
    });

    /// <summary>Translates the texts of one element (local string values only; bindings are left alone).</summary>
    public static void TranslateElement(DependencyObject d)
    {
        if (_map.Count == 0) return;
        // Text the user types (or values the app shows) in editable boxes is never translated.
        bool editable = d is TextBox { IsReadOnly: false };
        foreach (var dp in PropsFor(d.GetType()))
        {
            if (editable && dp.Name == "Text") continue;
            if (d.ReadLocalValue(dp) is not string s || s.Length == 0) continue;
            if (_map.TryGetValue(s, out var t) && !string.IsNullOrEmpty(t) && t != s) d.SetValue(dp, t);
        }
    }

    /// <summary>Translates a whole subtree (for windows built before the hook was installed).</summary>
    public static void TranslateTree(DependencyObject root)
    {
        if (_map.Count == 0) return;
        TranslateElement(root);
        foreach (var child in LogicalTreeHelper.GetChildren(root))
            if (child is DependencyObject c) TranslateTree(c);
    }
}
