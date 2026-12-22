using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using DirectPartySync.Contracts;
using Godot;

namespace DirectPartySync.ModConfig;

/// <summary>What ModConfig holds for other MODs. ModConfig lets a MOD be read and set by (MOD ID, key) but gives no list of
/// them, so the list is what ModConfig has saved (<c>ModConfig/&lt;MOD ID&gt;.json</c>), and a key counts only when
/// ModConfig itself returns the value that file holds: that shows the MOD ID and key name the same thing. ModConfig
/// is called by reflection only; setting a value is also what tells the MOD.</summary>
internal sealed class ModConfigSettings : ISettingsProvider
{
    private enum Kind { Bool, Int, Number, Text }

    // Once confirmed, a key and its kind are kept for the session: ModConfig writes its files while values are being
    // set, and a file caught in the middle of that would make the setting vanish or its value unreadable.
    private static readonly Dictionary<SettingId, Kind> Confirmed = [];
    private static readonly HashSet<SettingId> Refused = [];
    private static readonly object Gate = new(); // discovery and apply run on different threads

    public string Name => "ModConfig";
    SettingsProviderKind ISettingsProvider.Kind => SettingsProviderKind.Library;

    public IReadOnlyList<SettingId> Discover()
    {
        if (Api() == null) return [];
        lock (Gate)
        {
            foreach (var (id, kind, value) in Saved())
            {
                if (Refused.Contains(id) || Confirmed.ContainsKey(id)) continue;
                // Called for the first time: the API has to agree with the file about this key.
                if (Same(Get(id, kind), value)) Confirmed.Add(id, kind);
                else Refused.Add(id);
            }
            return Confirmed.Keys.ToList();
        }
    }

    public JsonNode? Read(SettingId id) => KindOf(id) is { } kind ? ToJson(Get(id, kind)) : null;

    public JsonNode? Apply(SettingId id, JsonNode value)
    {
        if (KindOf(id) is not { } kind || From(kind, value) is not { } converted) return null;
        Api()!.GetMethod("SetValue")!.Invoke(null, [id.ModId, id.Key, converted]);
        return Read(id);
    }

    public bool Restore(SettingId id, JsonNode before) => Apply(id, before) != null;

    private static Type? Api() => AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType("ModConfig.ModConfigApi"))
        .FirstOrDefault(type => type != null);

    private static Kind? KindOf(SettingId id)
    {
        lock (Gate) return Confirmed.TryGetValue(id, out var kind) ? kind : null;
    }

    private static object? Get(SettingId id, Kind kind)
    {
        try
        {
            var type = kind switch { Kind.Bool => typeof(bool), Kind.Int => typeof(int), Kind.Number => typeof(float), _ => typeof(string) };
            return Api()?.GetMethod("GetValue")?.MakeGenericMethod(type).Invoke(null, [id.ModId, id.Key]);
        }
        catch (Exception error) when (error is TargetInvocationException or InvalidOperationException) { return null; }
    }

    private static List<(SettingId Id, Kind Kind, JsonNode Value)> Saved()
    {
        var list = new List<(SettingId, Kind, JsonNode)>();
        string folder = Path.Combine(OS.GetUserDataDir(), "ModConfig");
        if (!Directory.Exists(folder)) return list;
        foreach (string file in Directory.GetFiles(folder, "*.json").Take(64))
        {
            string mod = Path.GetFileNameWithoutExtension(file);
            try
            {
                if (new FileInfo(file).Length > 256 * 1024 || JsonNode.Parse(File.ReadAllText(file)) is not JsonObject root) continue;
                foreach (var (key, node) in root)
                {
                    if (node is not JsonValue value) continue;
                    var kind = value.GetValueKind() switch
                    {
                        JsonValueKind.True or JsonValueKind.False => (Kind?)Kind.Bool,
                        JsonValueKind.Number => value.ToJsonString().Any(c => c is '.' or 'e' or 'E') ? Kind.Number : Kind.Int,
                        JsonValueKind.String => Kind.Text,
                        _ => null
                    };
                    if (kind != null) list.Add((new SettingId(mod, key), kind.Value, node.DeepClone()));
                }
            }
            catch (Exception error) when (error is IOException or JsonException) { /* a file that cannot be read lists nothing */ }
        }
        return list;
    }

    private static bool Same(object? value, JsonNode saved) => ToJson(value) is { } json &&
        (json is JsonValue a && saved is JsonValue b && a.GetValueKind() == JsonValueKind.Number && b.GetValueKind() == JsonValueKind.Number
            ? Math.Abs(Number(a) - Number(b)) < 1e-6 : JsonNode.DeepEquals(json, saved));

    private static double Number(JsonValue value) =>
        double.Parse(value.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture);

    private static JsonNode? ToJson(object? value) => value switch
    {
        bool flag => JsonValue.Create(flag),
        int number => JsonValue.Create(number),
        float number => float.IsFinite(number) ? JsonValue.Create((double)number) : null,
        double number => double.IsFinite(number) ? JsonValue.Create(number) : null,
        string text => JsonValue.Create(text),
        _ => null
    };

    private static object? From(Kind kind, JsonNode value)
    {
        if (value is not JsonValue scalar) return null;
        try
        {
            return kind switch
            {
                Kind.Bool => scalar.GetValue<bool>(),
                Kind.Int => (object)(int)Number(scalar),
                Kind.Number => (float)Number(scalar),
                _ => scalar.GetValue<string>()
            };
        }
        catch (Exception error) when (error is InvalidOperationException or FormatException or OverflowException) { return null; }
    }
}
