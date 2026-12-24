using System.Globalization;
using System.Text.Json;
using System.Windows.Markup;

namespace WinPulse;

/// <summary>
/// Interface language. Spanish is the source language: the Spanish text is the key, and each
/// other language is a <c>Lang/xx.json</c> file mapping it to its translation. A text without
/// a translation is shown in Spanish.
/// </summary>
public static class L
{
    public sealed record Language(string Code, string Name);

    /// <summary>To add a language: add <c>Lang/xx.json</c> and list it here.</summary>
    public static readonly IReadOnlyList<Language> Languages = new Language[]
    {
        new("es", "Español"),
        new("en", "English"),
        new("ru", "Русский"),
        new("uz", "Oʻzbekcha"),
    };

    static Dictionary<string, string> _texts = new();

    public static string Code { get; private set; } = "es";

    static string ChoicePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinPulse", "language.txt");

    /// <summary>Loads the chosen language, or the one of Windows. Call before any window is created.</summary>
    public static void Load()
    {
        var code = Saved() ?? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        Code = Languages.Any(l => l.Code == code) ? code : "en";
        _texts = Read(Code);
    }

    /// <summary>Saves the language for the next start.</summary>
    public static void Save(string code)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ChoicePath)!);
        File.WriteAllText(ChoicePath, code);
    }

    static string? Saved()
    {
        try
        {
            var code = File.Exists(ChoicePath) ? File.ReadAllText(ChoicePath).Trim() : "";
            return Languages.Any(l => l.Code == code) ? code : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    static Dictionary<string, string> Read(string code)
    {
        using var stream = typeof(L).Assembly.GetManifestResourceStream($"WinPulse.Lang.{code}.json");
        return stream is null ? new() : JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? new();
    }

    /// <summary>The text in the current language.</summary>
    public static string T(string es) => _texts.TryGetValue(es, out var text) ? text : es;

    /// <summary>A text with values, as in <see cref="string.Format(string, object[])"/>.</summary>
    public static string F(string es, params object?[] args)
    {
        try { return string.Format(T(es), args); }
        catch (FormatException) { return string.Format(es, args); } // a broken translation never breaks the app
    }

    /// <summary>
    /// Whether <paramref name="text"/> starts as <paramref name="es"/> does in any language, up to its first
    /// value. For texts saved to disk, which keep the language they were written in.
    /// </summary>
    public static bool StartsAs(string text, string es)
    {
        static string Head(string s) => s.Split('{')[0];
        _all ??= Languages.Select(l => Read(l.Code)).ToArray();
        return text.StartsWith(Head(es)) || _all.Any(d => d.TryGetValue(es, out var t) && text.StartsWith(Head(t)));
    }

    static Dictionary<string, string>[]? _all;

    /// <summary>
    /// Whether <paramref name="text"/> opens like the translation of any text that starts with
    /// <paramref name="esPrefix"/> in Spanish. Used to tell an error or warning message apart.
    /// </summary>
    public static bool StartsLike(string text, string esPrefix) =>
        text.StartsWith(esPrefix, StringComparison.OrdinalIgnoreCase) || _texts.Any(p =>
            p.Key.StartsWith(esPrefix, StringComparison.OrdinalIgnoreCase)
            && p.Value.Split('{')[0] is { Length: > 3 } head && text.StartsWith(head, StringComparison.Ordinal));
}

/// <summary>XAML: <c>Text="{local:Tr 'Cerrar'}"</c>.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TrExtension : MarkupExtension
{
    public TrExtension(string text) => Text = text;

    [ConstructorArgument("text")]
    public string Text { get; }

    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(Text);
}
