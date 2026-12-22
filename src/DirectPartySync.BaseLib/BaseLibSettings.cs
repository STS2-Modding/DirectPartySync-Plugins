using System.Collections;
using System.Reflection;
using System.Text.Json.Nodes;
using DirectPartySync.Contracts;

namespace DirectPartySync.BaseLib;

/// <summary>The config classes MODs register with BaseLib (<c>ModConfigRegistry</c>): each public static property that
/// BaseLib itself would save and show is a setting, named by the MOD's ID and the property's name. BaseLib is read by
/// reflection only. It saves a config when the game quits, so a value applied here is also what stays unless it is given
/// back; the core keeps a record for that.</summary>
internal sealed class BaseLibSettings : ISettingsProvider
{
    private sealed record Bound(object Config, PropertyInfo Property);

    public string Name => "BaseLib";
    public SettingsProviderKind Kind => SettingsProviderKind.Library;

    public IReadOnlyList<SettingId> Discover() => Index().Keys.ToArray();

    public JsonNode? Read(SettingId id) => Index().TryGetValue(id, out var bound) ? ToJson(bound.Property.GetValue(null)) : null;

    public JsonNode? Apply(SettingId id, JsonNode value)
    {
        if (!Index().TryGetValue(id, out var bound) || FromJson(bound.Property.PropertyType, value) is not { } converted) return null;
        bound.Property.SetValue(null, converted);
        return ToJson(bound.Property.GetValue(null));
    }

    public bool Restore(SettingId id, JsonNode before)
    {
        if (!Index().TryGetValue(id, out var bound) || FromJson(bound.Property.PropertyType, before) is not { } converted) return false;
        bound.Property.SetValue(null, converted);
        bound.Config.GetType().GetMethod("Save", Type.EmptyTypes)?.Invoke(bound.Config, null);
        return true;
    }

    private static Dictionary<SettingId, Bound> Index()
    {
        var result = new Dictionary<SettingId, Bound>();
        var duplicates = new HashSet<SettingId>();
        var registry = AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetType("BaseLib.Config.ModConfigRegistry"))
            .FirstOrDefault(type => type != null);
        if (registry?.GetMethod("GetAll", Type.EmptyTypes)?.Invoke(null, null) is not IEnumerable configs) return result;
        foreach (object config in configs)
        {
            if (config.GetType().GetProperty("ModId")?.GetValue(config) is not string mod) continue;
            foreach (var property in config.GetType().GetProperties())
            {
                // The rules BaseLib applies to its own config properties.
                if (property.GetCustomAttributes().Any(attribute => attribute.GetType().FullName == "BaseLib.Config.ConfigIgnoreAttribute") ||
                    !property.CanRead || !property.CanWrite || property.GetMethod?.IsStatic != true || !Plain(property.PropertyType)) continue;
                var id = new SettingId(mod, property.Name);
                if (result.ContainsKey(id)) duplicates.Add(id);
                else result[id] = new Bound(config, property);
            }
        }
        foreach (var id in duplicates) result.Remove(id);
        return result;
    }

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
