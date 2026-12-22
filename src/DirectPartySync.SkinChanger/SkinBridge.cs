using System.Collections;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using DirectPartySync.Plugins;

namespace DirectPartySync.SkinChanger;

// The only place that talks to SkinChanger. It owns the replacing and saves every change itself; these
// call its methods at run time, so nothing of it is copied and a missing or changed version is noticed.
internal static class SkinBridge
{
    internal const string Base = "__base__", Inherit = "__inherit__";

    internal sealed record CardOption(string Id, string Name, string Source);
    // One row of a category's priority list. A MOD with variants (such as ancient art) has several.
    internal sealed record Row(string Id, string Name, bool Enabled, int Coverage);

    private static Type? service;
    private static Type? Service => service ??= AppDomain.CurrentDomain.GetAssemblies()
        .Select(assembly => assembly.GetType("STS2SkinChanger.Core.SkinService"))
        .FirstOrDefault(found => found != null);

    private static MethodInfo? Method(string name, params Type[] arguments) =>
        Service == null ? null : AccessTools.Method(Service, name, arguments);

    private static object? Call(string name, Type[] types, params object[] arguments) =>
        (Method(name, types) ?? throw new MissingMethodException(Tr.T("skin.error.method", name)))
        .Invoke(null, arguments);

    private static T Get<T>(object source, string name) =>
        (T)AccessTools.Property(source.GetType(), name).GetValue(source)!;

    internal static bool Ready =>
        Method("GetCardOptions", typeof(CardModel)) != null &&
        Method("GetCardPriorityOptions", typeof(string)) != null &&
        Method("SetCardPriorityEnabled", typeof(string), typeof(string), typeof(bool)) != null &&
        Method("MoveCardPriority", typeof(string), typeof(string), typeof(int)) != null &&
        Method("CardBelongsToGroup", typeof(CardModel), typeof(string)) != null &&
        Method("GetCardOverrideSelection", typeof(CardModel)) != null &&
        Method("GetEffectiveCardSelection", typeof(CardModel)) != null &&
        Method("ApplyCardSelection", typeof(CardModel), typeof(string)) != null &&
        Method("WithCardPreviewSelection", typeof(CardModel), typeof(string), typeof(Action)) != null &&
        Method("GetRawCharacterSkinOptions", typeof(string)) != null &&
        Method("ApplySelection", typeof(string), typeof(string)) != null;

    // SkinChanger runs a skin's own code only for what the game is showing. A skin that needs that code
    // draws nothing otherwise, so the appearance screen names what it is showing before drawing it.
    internal static void Show(IEnumerable<string> groups) =>
        Method("FocusRuntimeProviderBehaviorsOnCharacters", typeof(IEnumerable<string>))?.Invoke(null, [groups]);

    internal static string Error => Service?.GetProperty("LastError")?.GetValue(null) as string ?? "";

    private static object? Catalog => Service?.GetProperty("Catalog")?.GetValue(null);

    internal static (string Id, string Name)[] CardGroups() => Catalog is not { } catalog ? [] :
        Get<IEnumerable>(catalog, "CardGroups").Cast<object>()
            .Select(group => (Get<string>(group, "Id"), Get<string>(group, "DisplayName"))).ToArray();

    internal static CardOption[] Options(CardModel card) =>
        ((IEnumerable)Call("GetCardOptions", [typeof(CardModel)], card)!).Cast<object>()
        .Select(option => new CardOption(Get<string>(option, "Id"), Get<string>(option, "Name"),
            (AccessTools.Property(option.GetType(), "ProviderRootPath")?.GetValue(option) as string)?
                .Contains("workshop", StringComparison.OrdinalIgnoreCase) == true ? "Workshop" : Tr.T("skin.source.local")))
        .ToArray();

    internal static Row[] Rows(string group) =>
        ((IEnumerable)Call("GetCardPriorityOptions", [typeof(string)], group)!).Cast<object>()
        .Select(row => new Row(Get<string>(row, "OptionId"), Get<string>(row, "Name"),
            Get<bool>(row, "Enabled"), Get<int>(row, "Coverage"))).ToArray();

    internal static bool Belongs(CardModel card, string group) =>
        (bool)Call("CardBelongsToGroup", [typeof(CardModel), typeof(string)], card, group)!;

    internal static void Enable(string group, string option, bool enabled) =>
        Check(Call("SetCardPriorityEnabled", [typeof(string), typeof(string), typeof(bool)], group, option, enabled));

    // Rearranges the whole list; SkinChanger only moves one row at a time.
    internal static void Order(string group, IReadOnlyList<string> ids)
    {
        for (int i = 0; i < ids.Count; i++)
        {
            int now = Array.FindIndex(Rows(group), row => row.Id == ids[i]);
            if (now >= 0 && now != i)
                Check(Call("MoveCardPriority", [typeof(string), typeof(string), typeof(int)], group, ids[i], i - now));
        }
    }

    internal static string Override(CardModel card) =>
        (string)Call("GetCardOverrideSelection", [typeof(CardModel)], card)!;

    internal static string Current(CardModel card) =>
        (string)Call("GetEffectiveCardSelection", [typeof(CardModel)], card)!;

    internal static void Pick(CardModel card, string option) =>
        Check(Call("ApplyCardSelection", [typeof(CardModel), typeof(string)], card, option));

    internal static void Preview(CardModel card, string selection, Action draw) =>
        Call("WithCardPreviewSelection", [typeof(CardModel), typeof(string), typeof(Action)], card, selection, draw);

    internal static (string Id, string Name)[] CharacterSkins(string group) =>
        ((IEnumerable)Call("GetRawCharacterSkinOptions", [typeof(string)], group)!).Cast<object>()
        .Select(option => (Get<string>(option, "Id"), Get<string>(option, "Name")))
        .Where(option => option.Item1 != Base)
        .Prepend((Base, Tr.T("skin.standard"))).ToArray();

    // Enemies have no "character skin" list of their own; read the group's options from the catalog.
    internal static (string Id, string Name)[] EnemySkins(string enemy) => Catalog is not { } catalog ? [] :
        Get<IEnumerable>(catalog, "Groups").Cast<object>().Where(group => Get<string>(group, "Id") == enemy)
            .SelectMany(group => Get<IEnumerable>(group, "Options").Cast<object>())
            .Select(option => (Get<string>(option, "Id"), Get<string>(option, "Name")))
            .Where(option => option.Item1 != Base)
            .Prepend((Base, Tr.T("skin.standard"))).ToArray();

    internal static string CharacterSkin(string group)
    {
        object config = Service!.GetProperty("Config")!.GetValue(null)!;
        return (string)AccessTools.Method(config.GetType(), "GetSelection").Invoke(config, [group])!;
    }

    internal static void SetCharacterSkin(string group, string option) =>
        Check(Call("ApplySelection", [typeof(string), typeof(string)], group, option));

    internal const string Follow = "__monster_category__";

    private static object Config => Service!.GetProperty("Config")!.GetValue(null)!;

    // Enemy categories (an act, or events) that have replaceable art, with the enemies in each.
    internal static (string Id, string[] Enemies)[] EnemyCategories()
    {
        var categories = (IDictionary)AccessTools.Property(Config.GetType(), "MonsterSkinCategoryGroups").GetValue(Config)!;
        return categories.Keys.Cast<string>()
            .Select(id => (id, ((IEnumerable<string>)categories[id]!).ToArray())).ToArray();
    }

    internal static string GroupName(string id) => Catalog is not { } catalog ? id :
        Get<IEnumerable>(catalog, "Groups").Cast<object>().Where(group => Get<string>(group, "Id") == id)
            .Select(group => Get<string>(group, "DisplayName")).FirstOrDefault() ?? id;

    internal static Row[] EnemyRows(string category) =>
        ((IEnumerable)Call("GetMonsterPriorityOptions", [typeof(string)], category)!).Cast<object>()
        .Select(row => new Row(Get<string>(row, "OptionId"), Get<string>(row, "Name"),
            Get<bool>(row, "Enabled"), Get<int>(row, "Coverage"))).ToArray();

    internal static void EnableEnemy(string category, string option, bool enabled) =>
        Check(Call("SetMonsterPriorityOptionEnabled", [typeof(string), typeof(string), typeof(bool)],
            category, option, enabled));

    internal static void OrderEnemy(string category, IReadOnlyList<string> ids)
    {
        for (int i = 0; i < ids.Count; i++)
        {
            int now = Array.FindIndex(EnemyRows(category), row => row.Id == ids[i]);
            if (now >= 0 && now != i)
                Check(Call("MoveMonsterPriority", [typeof(string), typeof(string), typeof(int)], category, ids[i], i - now));
        }
    }

    // Follow when the enemy takes whatever its category's order says.
    internal static string EnemyPick(string enemy) =>
        (string)Call("GetMonsterOverrideSelection", [typeof(string)], enemy)!;

    internal static KeyValuePair<string, string>[] Selections() =>
        ((IEnumerable<KeyValuePair<string, string>>)AccessTools.Property(Config.GetType(), "Selections").GetValue(Config)!)
        .ToArray();

    // Everything SkinChanger remembers about which art is used.
    private static readonly string[] Remembered =
    [
        "Selections", "CardSkinPriorities", "CardExplicitAllOriginalGroups", "ActiveCardSkinPresets", "ActiveCardSkinPreset",
        "MonsterSkinPriorities", "ActiveMonsterSkinPresets", "MonsterGroupsFollowingCategory",
        "MonsterGroupsWithManualSelection", "EnabledMonsterSkinPriorityCategories", "VisualProviderPriority"
    ];

    internal static void SaveSettingsTo(string path) => AccessTools.Method(Config.GetType(), "Save").Invoke(Config, [path]);

    // Puts the remembered choices back as they were, including those for MODs that are not loaded now.
    internal static void RestoreSettingsFrom(string path)
    {
        var type = Config.GetType();
        object saved = AccessTools.Method(type, "Load").Invoke(null, [path])!;
        var wanted = ((IEnumerable<KeyValuePair<string, string>>)AccessTools.Property(type, "Selections").GetValue(saved)!)
            .ToDictionary(row => row.Key, row => row.Value, StringComparer.OrdinalIgnoreCase);
        // Redraw what is on screen first; the saved values are written over whatever that records.
        foreach (var (group, option) in Selections().Where(row => !row.Key.StartsWith("cards:", StringComparison.OrdinalIgnoreCase)))
        {
            string before = wanted.GetValueOrDefault(group, Base);
            if (before == option) continue;
            try { Call("ApplySelection", [typeof(string), typeof(string)], group, before); }
            catch (Exception error) { Godot.GD.PushWarning($"[DirectPartySync] restore {group}: {error.GetBaseException().Message}"); }
        }
        foreach (string name in Remembered)
            if (AccessTools.Property(type, name) is { CanWrite: true } property)
                property.SetValue(Config, property.GetValue(saved));
        SaveSettingsTo((string)AccessTools.Property(Service!, "ConfigPath").GetValue(null)!);
        // All groups in one call, so SkinChanger settles which group owns a shared card.
        var groups = CardGroups().Select(group => group.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string group in groups) Method("ClearCardPortraitCache", typeof(string))?.Invoke(null, [group]);
        Method("MountCardOverlay", typeof(IReadOnlySet<string>))?.Invoke(null, [groups]);
    }

    private static void Check(object? done)
    {
        if (done is false) throw new InvalidOperationException(Error);
    }
}
