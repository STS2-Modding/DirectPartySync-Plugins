using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace DirectPartySync.Plugins;

/// <summary>The texts of every language embedded in a plugin, and the rules for choosing one. Each language is a flat
/// JSON object (key to text) embedded as <c>lang.&lt;tag&gt;.json</c> (source: <c>lang/&lt;tag&gt;.json</c>). Placeholders
/// are <c>{0}</c>, <c>{1}</c>...; <c>{{</c> and <c>}}</c> are braces. Nothing here touches the game, so it can be tested alone.
/// Compiled into each plugin that has texts.</summary>
internal sealed class Translations
{
    /// <summary>The language the source was written in; every key exists in it. The one place that names it.</summary>
    internal const string BaseLanguage = "ja";
    internal const string FallbackLanguage = "en";

    private const string ResourcePrefix = "lang.";
    private const int MaxFileBytes = 512 * 1024;
    private readonly Dictionary<string, Dictionary<string, string>> languages = new(StringComparer.OrdinalIgnoreCase);

    internal Translations(IEnumerable<KeyValuePair<string, IReadOnlyDictionary<string, string>>> source)
    {
        foreach (var (tag, texts) in source)
        {
            string name = tag.Replace('_', '-').Trim();
            if (!ValidTag(name)) continue;
            if (!languages.TryGetValue(name, out var own)) languages[name] = own = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (key, text) in texts) own[key] = text;
        }
    }

    /// <summary>The tags that have a file, as written in the file names.</summary>
    internal IReadOnlyCollection<string> Languages => languages.Keys.OrderBy(tag => tag, StringComparer.OrdinalIgnoreCase).ToArray();

    internal IReadOnlyDictionary<string, string> Of(string tag) =>
        languages.TryGetValue(tag, out var texts) ? texts : new Dictionary<string, string>();

    /// <summary>Every language embedded in <paramref name="assembly"/> (resources named <c>lang.&lt;tag&gt;.json</c>).</summary>
    internal static Translations Load(Assembly assembly)
    {
        var found = new List<KeyValuePair<string, IReadOnlyDictionary<string, string>>>();
        foreach (string name in assembly.GetManifestResourceNames().OrderBy(name => name, StringComparer.Ordinal))
        {
            if (!name.StartsWith(ResourcePrefix, StringComparison.Ordinal) || !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
            using var stream = assembly.GetManifestResourceStream(name);
            if (stream == null || stream.Length > MaxFileBytes) continue;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            if (Parse(reader.ReadToEnd()) is { } texts) found.Add(new(name[ResourcePrefix.Length..^".json".Length], texts));
        }
        return new Translations(found);
    }

    /// <summary>The texts of one file, or null when it is not a flat object of strings.</summary>
    internal static IReadOnlyDictionary<string, string>? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            var texts = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.String) return null;
                texts[property.Name] = property.Value.GetString() ?? "";
            }
            return texts;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>A language tag: letters and digits in groups of up to 8, joined by '-'.</summary>
    internal static bool ValidTag(string tag)
    {
        if (tag.Length is 0 or > 35 || !char.IsAsciiLetter(tag[0])) return false;
        return tag.Split('-').All(group => group.Length is >= 1 and <= 8 && group.All(char.IsAsciiLetterOrDigit));
    }

    /// <summary>The languages to try for a game locale, best first: the tag itself, its primary language, and the
    /// two-letter language .NET knows for it (the game may name languages with three letters).</summary>
    internal static IEnumerable<string> Candidates(string? locale)
    {
        string tag = (locale ?? "").Replace('_', '-').Trim();
        if (tag.Length == 0) yield break;
        yield return tag;
        int dash = tag.IndexOf('-');
        string primary = dash > 0 ? tag[..dash] : tag;
        if (primary != tag) yield return primary;
        string? known = null;
        try { known = CultureInfo.GetCultureInfo(primary).TwoLetterISOLanguageName; }
        catch (CultureNotFoundException) { }
        if (!string.IsNullOrEmpty(known) && known.Length == 2 && !known.Equals(primary, StringComparison.OrdinalIgnoreCase)) yield return known;
    }

    /// <summary>The text for a key: the game's language, then the base language, then English, then the key.</summary>
    internal string Get(string? locale, string key, params object?[] args)
    {
        foreach (string tag in Candidates(locale).Append(BaseLanguage).Append(FallbackLanguage))
            if (languages.TryGetValue(tag, out var texts) && texts.TryGetValue(key, out var template) && template.Length > 0)
                return Format(template, args);
        return key;
    }

    /// <summary>Fills <c>{n}</c> from the arguments. A placeholder without an argument stays as written; extra
    /// arguments are ignored; a broken placeholder is kept as text. Never throws.</summary>
    internal static string Format(string template, object?[] args)
    {
        if (template.IndexOf('{') < 0 && template.IndexOf('}') < 0) return template;
        var result = new StringBuilder(template.Length + 16);
        for (int i = 0; i < template.Length; i++)
        {
            char c = template[i];
            if (c == '{' && i + 1 < template.Length && template[i + 1] == '{') { result.Append('{'); i++; }
            else if (c == '}' && i + 1 < template.Length && template[i + 1] == '}') { result.Append('}'); i++; }
            else if (c == '{' && template.IndexOf('}', i) is var end and > 0 && Placeholder(template[(i + 1)..end], args) is { } text)
            { result.Append(text); i = end; }
            else result.Append(c);
        }
        return result.ToString();
    }

    private static string? Placeholder(string body, object?[] args)
    {
        if (body.Length is 0 or > 4 || !body.All(char.IsAsciiDigit)) return null;
        int index = int.Parse(body, CultureInfo.InvariantCulture);
        return index >= args.Length ? "{" + body + "}" : Convert.ToString(args[index], CultureInfo.CurrentCulture) ?? "";
    }

    /// <summary>The placeholder numbers a text uses, for checking that translations agree.</summary>
    internal static SortedSet<int> Placeholders(string template)
    {
        var found = new SortedSet<int>();
        for (int i = 0; i < template.Length; i++)
        {
            if (template[i] == '{' && i + 1 < template.Length && template[i + 1] == '{') { i++; continue; }
            if (template[i] != '{' || template.IndexOf('}', i) is not (var end and > 0)) continue;
            string body = template[(i + 1)..end];
            if (body.Length is > 0 and <= 4 && body.All(char.IsAsciiDigit)) found.Add(int.Parse(body, CultureInfo.InvariantCulture));
            i = end;
        }
        return found;
    }
}
