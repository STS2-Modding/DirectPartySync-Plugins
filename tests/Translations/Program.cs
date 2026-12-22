// The plugins' texts: every language file is complete and consistent, every key the source uses exists (and no key
// is left over), and the language choice and the formatter behave as described in CONTRIBUTING.md.
using System.Text.RegularExpressions;
using DirectPartySync.Plugins;

var errors = new List<string>();
void Check(bool ok, string message) { if (!ok) errors.Add(message); }

string root = AppContext.BaseDirectory;
while (root != null && !Directory.Exists(Path.Combine(root, "src", "Shared"))) root = Path.GetDirectoryName(root)!;
if (root == null) { Console.Error.WriteLine("FAIL: repository root not found"); return 1; }

// ---- The plugins' language files and the keys their source uses.
var call = new Regex(@"\bTr\.T\(\s*(?<key>""[^""]*"")?");
int plugins = 0;
foreach (string project in Directory.GetDirectories(Path.Combine(root, "src"), "DirectPartySync.*"))
{
    string lang = Path.Combine(project, "lang");
    if (!Directory.Exists(lang)) continue;
    plugins++;
    string name = Path.GetFileName(project);
    var sets = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
    foreach (string file in Directory.GetFiles(lang, "*.json"))
    {
        string tag = Path.GetFileNameWithoutExtension(file);
        Check(Translations.ValidTag(tag), $"{name}: '{tag}' is not a valid language tag");
        var texts = Translations.Parse(File.ReadAllText(file));
        Check(texts != null, $"{name}/{tag}.json is not a flat object of strings");
        if (texts != null) sets[tag] = texts;
    }
    Check(sets.ContainsKey(Translations.BaseLanguage) && sets.ContainsKey(Translations.FallbackLanguage), $"{name}: ja.json and en.json are both required");
    if (!sets.TryGetValue(Translations.BaseLanguage, out var ja) || !sets.TryGetValue(Translations.FallbackLanguage, out var en)) continue;

    Check(ja.Keys.ToHashSet().SetEquals(en.Keys), $"{name}: ja and en have different keys: {string.Join(", ", ja.Keys.Except(en.Keys).Concat(en.Keys.Except(ja.Keys)))}");
    foreach (var (tag, texts) in sets)
        foreach (var (key, text) in texts)
        {
            Check(text.Trim().Length > 0, $"{name}/{tag}: '{key}' is empty");
            if (tag != Translations.BaseLanguage && ja.TryGetValue(key, out var original))
                Check(Translations.Placeholders(text).SetEquals(Translations.Placeholders(original)), $"{name}/{tag}: '{key}' has different placeholders than ja");
            if (tag != Translations.BaseLanguage) Check(ja.ContainsKey(key), $"{name}/{tag}: '{key}' does not exist in ja");
        }

    // The source: this plugin's files and the shared files it links.
    var files = Directory.GetFiles(project, "*.cs", SearchOption.AllDirectories)
        .Where(file => !file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)).ToList();
    string csproj = File.ReadAllText(Directory.GetFiles(project, "*.csproj").Single());
    foreach (Match link in Regex.Matches(csproj, @"Include=""\.\.\\Shared\\([^""]+\.cs)"""))
        files.Add(Path.Combine(root, "src", "Shared", link.Groups[1].Value));
    var used = new HashSet<string>();
    foreach (string file in files)
        foreach (Match match in call.Matches(File.ReadAllText(file)))
        {
            if (!match.Groups["key"].Success) { Check(false, $"{name}/{Path.GetFileName(file)}: Tr.T needs a literal key (a computed key cannot be checked)"); continue; }
            used.Add(match.Groups["key"].Value.Trim('"'));
        }
    foreach (string key in used.Where(key => !ja.ContainsKey(key))) Check(false, $"{name}: key '{key}' is used but not in lang/ja.json");
    foreach (string key in ja.Keys.Where(key => !used.Contains(key))) Check(false, $"{name}: key '{key}' is in lang/ja.json but not used");
    // No Japanese is left in the code (comments aside).
    foreach (string file in files)
        foreach (string line in File.ReadAllLines(file))
            if (Regex.IsMatch(line, @"[\u3040-\u30ff\u4e00-\u9fff]") && !line.TrimStart().StartsWith("//") && !line.Contains(" // "))
                Check(false, $"{name}/{Path.GetFileName(file)}: text left in the code: {line.Trim()}");
}
Check(plugins >= 5, $"expected the plugins with texts, found {plugins}");

// ---- The language choice, on made-up languages embedded in this test (fixture/*.json).
var embedded = Translations.Load(typeof(Translations).Assembly);
Check(embedded.Languages.SequenceEqual(["en", "fr", "ja", "pt-BR", "zz-Test"], StringComparer.OrdinalIgnoreCase),
    "languages are found from the embedded files: " + string.Join(",", embedded.Languages));
Check(!embedded.Languages.Contains("bad"), "a file that is not a flat object is ignored");
void Is(string? locale, string key, string expected, params object?[] args)
{
    string actual = embedded.Get(locale, key, args);
    Check(actual == expected, $"Get({locale ?? "null"}, {key}) = '{actual}', expected '{expected}'");
}
Is("zz-Test", "hello", "Zzz X", "X");              // the exact tag
Is("ZZ-test", "hello", "Zzz X", "X");              // case does not matter
Is("zz_Test", "hello", "Zzz X", "X");              // Godot writes locales with '_'
Is("pt-BR", "hello", "Brazilian hello X", "X");
Is("fr-CA", "hello", "Bonjour X", "X");            // the primary language when the region has no file
Is("fr", "only.ja", "日本語だけ");                  // missing in fr: the base language comes before English
Is("fr", "only.en", "English only");               // missing in fr and ja: English
Is("de", "hello", "こんにちは X", "X");             // an unknown language: the base language
Is(null, "hello", "こんにちは X", "X");             // no locale at all
Is("", "hello", "こんにちは X", "X");
Is("fra", "hello", "Bonjour X", "X");              // three-letter code known to .NET
Is("fr", "nothing.here", "nothing.here");          // unknown key: the key itself
Is("fr", "pair", "A et B", "A", "B");

// ---- The formatter never throws.
void Format(string template, object?[] args, string expected)
{
    string actual = Translations.Format(template, args);
    Check(actual == expected, $"Format('{template}') = '{actual}', expected '{expected}'");
}
Format("plain", [], "plain");
Format("{0}-{1}", ["a"], "a-{1}");                 // a missing argument stays as written
Format("{0}", ["a", "b", "c"], "a");               // extra arguments are ignored
Format("{0}", [null], "");
Format("{{0}} {0}", [5], "{0} 5");                 // doubled braces are braces
Format("{ {0} }", [1], "{ 1 }");
Format("{", [], "{");
Format("}{", [], "}{");
Format("{x} {0:N2}", [1], "{x} {0:N2}");           // not a plain placeholder: kept as text
Format("{99999}", [1], "{99999}");
Check(Translations.Placeholders("{1} {{0}} {0} {1}").SequenceEqual([0, 1]), "placeholders are found, escaped braces are not");

// ---- Tags.
Check(Translations.ValidTag("pt-BR") && Translations.ValidTag("zh-Hans-CN") && Translations.ValidTag("ja"), "valid tags");
Check(!Translations.ValidTag("") && !Translations.ValidTag("../x") && !Translations.ValidTag("-a") && !Translations.ValidTag("a b") && !Translations.ValidTag("toolonggroup"), "invalid tags");

if (errors.Count > 0)
{
    foreach (string error in errors) Console.Error.WriteLine("FAIL: " + error);
    return 1;
}
Console.WriteLine($"PASS: {plugins} plugins, {embedded.Languages.Count} fixture languages");
return 0;
