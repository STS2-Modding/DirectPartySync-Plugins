using System.Collections;
using System.Reflection;
using System.Text.Json.Nodes;
using DirectPartySync.Contracts;

namespace DirectPartySync.RitsuLib;

/// <summary>The settings pages of RitsuLib as one source for settings sync. RitsuLib is read by reflection only: the
/// plugin references none of it, and what does not look as expected is left out. A setting is listed only when its
/// identity is certain (one entry of that ID in the MOD, one binding, of the global scope, with a plain value).</summary>
internal sealed class RitsuSettings : ISettingsProvider
{
    private sealed record Bound(object Binding, Type Value, MethodInfo Read, MethodInfo Write);

    public string Name => "RitsuLib";
    public SettingsProviderKind Kind => SettingsProviderKind.Library;

    public IReadOnlyList<SettingId> Discover() => Index().Keys.ToArray();

    public JsonNode? Read(SettingId id) => Index().TryGetValue(id, out var bound) ? ToJson(bound.Read.Invoke(bound.Binding, null)) : null;

    public JsonNode? Apply(SettingId id, JsonNode value)
    {
        if (!Index().TryGetValue(id, out var bound) || FromJson(bound.Value, value) is not { } converted) return null;
        bound.Write.Invoke(bound.Binding, [converted]);
        // Not saved: the value is in effect for this session. A binding that saves by itself is put back by Restore.
        return ToJson(bound.Read.Invoke(bound.Binding, null));
    }

    public bool Restore(SettingId id, JsonNode before)
    {
        if (!Index().TryGetValue(id, out var bound) || FromJson(bound.Value, before) is not { } converted) return false;
        bound.Write.Invoke(bound.Binding, [converted]);
        bound.Binding.GetType().GetMethod("Save", Type.EmptyTypes)?.Invoke(bound.Binding, null);
        return true;
    }

    private static Type? Find(string name) => AppDomain.CurrentDomain.GetAssemblies()
        .Select(assembly => assembly.GetType(name)).FirstOrDefault(type => type != null);

    private static Dictionary<SettingId, Bound> Index()
    {
        var result = new Dictionary<SettingId, Bound>();
        var duplicates = new HashSet<SettingId>();
        if (Find("STS2RitsuLib.Settings.ModSettingsRegistry")?.GetMethod("GetPages", Type.EmptyTypes)?.Invoke(null, null) is not IEnumerable pages)
            return result;
        foreach (object page in pages)
            foreach (object section in Items(page, "Sections"))
                foreach (object entry in Items(section, "Entries"))
                {
                    if (entry.GetType().GetProperty("Binding")?.GetValue(entry) is not { } binding ||
                        entry.GetType().GetProperty("Id")?.GetValue(entry) is not string key) continue;
                    var type = binding.GetType();
                    if (type.GetProperty("ModId")?.GetValue(binding) is not string mod ||
                        type.GetProperty("Scope")?.GetValue(binding)?.ToString() != "Global") continue;
                    var face = type.GetInterfaces().FirstOrDefault(item => item.IsGenericType &&
                        item.GetGenericTypeDefinition().Name.StartsWith("IModSettingsValueBinding", StringComparison.Ordinal));
                    var valueType = face?.GetGenericArguments()[0];
                    if (face == null || valueType == null || !Plain(valueType)) continue;
                    var read = face.GetMethod("Read"); var write = face.GetMethod("Write");
                    if (read == null || write == null) continue;
                    var id = new SettingId(mod, key);
                    if (result.TryGetValue(id, out var other) && !ReferenceEquals(other.Binding, binding)) duplicates.Add(id);
                    else result[id] = new Bound(binding, valueType, read, write);
                }
        foreach (var id in duplicates) result.Remove(id);
        return result;
    }

    private static IEnumerable<object> Items(object owner, string name) =>
        owner.GetType().GetProperty(name)?.GetValue(owner) is IEnumerable list ? list.Cast<object>() : [];

    private static bool Plain(Type type) => type == typeof(bool) || type == typeof(int) || type == typeof(double) ||
        type == typeof(float) || type == typeof(string) || type.IsEnum;

    private static JsonNode? ToJson(object? value) => value switch
    {
        bool flag => JsonValue.Create(flag),
        int number => JsonValue.Create(number),
        double number => double.IsFinite(number) ? JsonValue.Create(number) : null,
        float number => float.IsFinite(number) ? JsonValue.Create((double)number) : null,
        string text => JsonValue.Create(text),
        Enum item => JsonValue.Create(item.ToString()),
        _ => null
    };

    // Whatever the number is held as: read it back from its JSON text.
    private static double Number(JsonValue value) =>
        double.Parse(value.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture);

    private static object? FromJson(Type type, JsonNode value)
    {
        if (value is not JsonValue scalar) return null;
        try
        {
            if (type == typeof(bool)) return scalar.GetValue<bool>();
            if (type == typeof(int)) return (int)Number(scalar);
            if (type == typeof(double)) return Number(scalar);
            if (type == typeof(float)) return (float)Number(scalar);
            if (type == typeof(string)) return scalar.GetValue<string>();
            return Enum.TryParse(type, scalar.GetValue<string>(), false, out object? item) && Enum.IsDefined(type, item!) ? item : null;
        }
        catch (Exception error) when (error is InvalidOperationException or FormatException or OverflowException) { return null; }
    }
}
