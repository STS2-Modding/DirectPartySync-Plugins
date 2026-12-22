using System.Collections;
using System.Reflection;
using MegaCrit.Sts2.Core.Modding;
using DirectPartySync.Plugins;

namespace DirectPartySync.Voice;

// Adapts the installed VoiceModFramework 1.13 API; it never loads an assembly from disk.
internal static class VoiceFrameworkAdapter
{
    internal sealed record Pack(string Character, string Id, string Name, bool Selected, string Source);
    internal sealed record State(bool Enabled, float VolumeDb, Pack[] Packs);
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private static (Type Bridge, Type Registry, Type Player, Type Ritsu) Types()
    {
        var mod = ModManager.GetLoadedMods().SingleOrDefault(m => m.manifest?.id == "voicemod");
        if (mod == null || mod.manifest?.version != "1.13.0")
            throw new InvalidOperationException(Tr.T("voice.error.noFramework"));
        var assemblies = AppDomain.CurrentDomain.GetAssemblies();
        Type Find(string name) => assemblies.Select(a => a.GetType(name, false)).FirstOrDefault(t => t != null)
            ?? throw new InvalidOperationException(Tr.T("voice.error.frameworkFeature", name));
        return (Find("VoiceModFramework.RitsuLibBridge"), Find("VoiceModFramework.VoicePackRegistry"),
            Find("VoiceModFramework.VoicePlayer"), Find("STS2RitsuLib.RitsuLibFramework"));
    }

    private static object Current(Type bridge) => bridge.GetProperty("Current", Static)?.GetValue(null)
        ?? throw new InvalidOperationException(Tr.T("voice.error.settingsNotLoaded"));
    private static object Get(object target, string property) => target.GetType().GetProperty(property)?.GetValue(target)
        ?? throw new InvalidOperationException(Tr.T("voice.error.setting", property));
    private static object? Call(Type type, string method, params object[] args) =>
        (type.GetMethod(method, Static) ?? throw new InvalidOperationException(Tr.T("voice.error.feature", method))).Invoke(null, args);

    internal static State Read()
    {
        var (bridge, registry, _, _) = Types();
        object settings = Current(bridge);
        var packs = new List<Pack>();
        foreach (string character in (IEnumerable)Call(registry, "GetCharacterIdsWithPacks")!)
        {
            var selected = (string?)Call(registry, "GetSelectedPackId", character);
            foreach (object pack in (IEnumerable)Call(registry, "GetPacksFor", character)!)
            {
                string id = (string)Get(pack, "PackId");
                packs.Add(new Pack(character, id, (string)Get(pack, "DisplayName"),
                    string.Equals(selected, id, StringComparison.OrdinalIgnoreCase), Source(pack)));
            }
        }
        return new State((bool)Get(settings, "Enabled"), (float)Get(settings, "VolumeDb"), packs.ToArray());
    }

    // The MOD whose folder holds the pack's voices, and where that MOD came from.
    private static string Source(object pack)
    {
        if (pack.GetType().GetProperty("VoicesDir")?.GetValue(pack) is not string folder) return Tr.T("voice.source.unknown");
        static string Plain(string path) => path.Replace('\\', '/').TrimEnd('/') + "/";
        string voices = Plain(folder);
        var mod = ModManager.GetLoadedMods().FirstOrDefault(found =>
            found.path != null && voices.StartsWith(Plain(found.path), StringComparison.OrdinalIgnoreCase));
        string origin = voices.Contains("/workshop/", StringComparison.OrdinalIgnoreCase) ? "Workshop" : Tr.T("voice.source.local");
        return mod?.manifest?.name is { } name ? Tr.T("voice.source.named", name, origin) : origin;
    }

    private static Godot.AudioStreamPlayer? Speaker() =>
        Call(Types().Player, "GetOrCreatePlayer") as Godot.AudioStreamPlayer;

    internal static bool Playing => Speaker()?.Playing == true;
    internal static void Stop() => Speaker()?.Stop();

    // Use the framework's own playback path with the selected registered pack, without
    // changing the saved selection or the active character's registry entry.
    internal static bool Preview(string character, string packId)
    {
        var (_, registry, player, _) = Types();
        foreach (object pack in (IEnumerable)Call(registry, "GetPacksFor", character)!)
        {
            if (!string.Equals((string)Get(pack, "PackId"), packId, StringComparison.Ordinal)) continue;
            var play = player.GetMethod("PlayCustomCategory", Static)
                ?? throw new InvalidOperationException(Tr.T("voice.error.preview"));
            foreach (string category in new[] { "char_select", "card", "combat_start" })
                if ((bool)play.Invoke(null, [pack, category, true, null])!) return true;
            return false;
        }
        throw new InvalidOperationException(Tr.T("voice.error.packGone"));
    }

    internal static void Save(bool enabled, float volume, string? character, string? packId)
    {
        if (!float.IsFinite(volume) || volume < -40 || volume > 12)
            throw new ArgumentOutOfRangeException(nameof(volume));
        var state = Read();
        if (character != null && !state.Packs.Any(p => p.Character == character && p.Id == packId))
            throw new InvalidOperationException(Tr.T("voice.error.packGone"));
        var (bridge, registry, player, ritsu) = Types();
        object settings = Current(bridge);
        var enabledProperty = settings.GetType().GetProperty("Enabled")!;
        var volumeProperty = settings.GetType().GetProperty("VolumeDb")!;
        var selections = (IDictionary)Get(settings, "SelectedPackIds");
        bool hadSelection = character != null && selections.Contains(character);
        object? oldSelection = hadSelection ? selections[character!] : null;
        string? oldRuntime = character == null ? null : state.Packs.FirstOrDefault(p => p.Character == character && p.Selected)?.Id;
        object store = Call(ritsu, "GetDataStore", "voicemod")!;
        var save = store.GetType().GetMethod("Save", [typeof(string)]) ?? throw new InvalidOperationException(Tr.T("voice.error.save"));
        void Apply() => Call(bridge, "ApplyAll", settings);
        try
        {
            enabledProperty.SetValue(settings, enabled);
            volumeProperty.SetValue(settings, volume);
            if (character != null) selections[character] = packId!;
            Apply();
            if (character != null) Call(player, "ApplyPackSelectionChange", character);
            save.Invoke(store, ["settings"]);
        }
        catch
        {
            enabledProperty.SetValue(settings, state.Enabled);
            volumeProperty.SetValue(settings, state.VolumeDb);
            if (character != null)
            {
                if (hadSelection) selections[character] = oldSelection;
                else selections.Remove(character);
                if (oldRuntime != null) Call(registry, "SetSelectedByPackId", character, oldRuntime);
            }
            Apply();
            throw;
        }
    }
}
