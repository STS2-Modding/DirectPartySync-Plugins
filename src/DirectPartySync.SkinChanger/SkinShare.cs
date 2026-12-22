using DirectPartySync.Contracts;
using System.Collections;
using System.Reflection;
using System.Text.Json;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.Combat;

namespace DirectPartySync.SkinChanger;

// One skin selection for the whole lobby. Whoever changes a skin in SkinChanger publishes the
// change to the session and everybody applies the newest one. The host's choices are
// the starting point, and only skins the host shares can be picked. Each player's own choices are
// put back when they leave.
internal static class SkinShare
{
    private const string Vanilla = "__base__";

    internal sealed record Change(string O, long T);
    private static readonly Channel<Dictionary<string, Change>> Changes = new("changes", 1, 0, 8000);
    private static readonly Channel<string> Look = new("look", 1, 0, 256 * 1024);

    private static ISession? session;
    private static bool entered;
    private static HashSet<string>? allowed;
    private static long clock;
    private static string look = "";
    private static int ticks;

    // A guest whose card art, enemy looks and voice packs are the host's for as long as they are here.
    internal static bool Following { get; private set; }
    private static readonly Dictionary<string, Change> mine = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, string> seen = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> refused = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<NCreature> creatures = [];
    private static readonly Dictionary<ulong, string> teammates = [];

    private static string BackupFile => Path.Combine(PartySync.DataFolder, "skin-selections-before.json");

    internal static void Joined(ISession joined)
    {
        Leave();
        session = joined;
        joined.Ended.Register(() =>
        {
            if (session != joined) return;
            Leave();
            session = null;
        });
    }

    internal static void Start(Harmony harmony)
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        var timer = new Godot.Timer { Name = "DpsSkinShare", WaitTime = 0.5, Autostart = true };
        bool patched = false;
        timer.Timeout += () =>
        {
            try
            {
                if (Api.Type("SkinService") == null) return; // SkinChanger is not loaded
                if (!patched)
                {
                    patched = true;
                    Api.Limit(harmony);
                }
                Tick();
            }
            catch (Exception error) { GD.PushWarning($"[DPS SkinShare] {error}"); timer.Stop(); }
        };
        tree.Root.CallDeferred(Node.MethodName.AddChild, timer);
    }

    // The newest change wins; two made at once are ordered by the player ID so everyone agrees.
    internal static Dictionary<string, string> Merge(IEnumerable<(ulong Player, Dictionary<string, Change> Changes)> members) =>
        members.SelectMany(member => member.Changes.Select(change => (Group: change.Key, change.Value, member.Player)))
            .GroupBy(row => row.Group, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key,
                group => group.OrderByDescending(row => row.Value.T).ThenByDescending(row => row.Player).First().Value.O,
                StringComparer.OrdinalIgnoreCase);

    private static void Tick()
    {
        var selections = Api.Selections();
        if (selections == null || !SkinBridge.Ready) return; // the catalogue is still being built
        if (session is not { Ended.IsCancellationRequested: false } here)
        {
            // A crash or a quit inside a lobby leaves the backup behind.
            if (File.Exists(BackupFile)) Restore();
            LookShare.Restore();
            return;
        }
        // What the appearance screen shows may only be a look; it is shared once the screen is closed.
        if (SkinPage.IsOpen) return;
        ticks++;

        var peers = here.Peers;
        var owner = peers.FirstOrDefault(peer => peer.IsHost);
        var me = here.Self;
        if (owner == null) return;
        // The host's choices are the start: a host without this plugin leaves everyone on their own.
        if (!me.IsHost && !here.State.TryGet(owner, Changes, out _)) return;
        allowed = here.SharedMods?.Select(mod => mod.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!entered)
        {
            entered = true;
            if (!me.IsHost) LookShare.Backup();
            seen = new Dictionary<string, string>(selections, StringComparer.OrdinalIgnoreCase);
            if (me.IsHost)
            {
                clock = 1;
                foreach (var (group, option) in selections) mine[group] = new Change(option, clock);
                here.State.Publish(Changes, mine);
            }
        }

        if (me.IsHost) PublishLook(here);
        else if (FollowLook(here, owner))
        {
            // What has just been put on is not this player's own pick.
            seen = new Dictionary<string, string>(Api.Selections()!, StringComparer.OrdinalIgnoreCase);
            PartySync.Tools?.RefreshCharacterSelect();
            return;
        }

        var members = new List<(ulong, Dictionary<string, Change>)>();
        foreach (var peer in peers)
        {
            Dictionary<string, Change> changes;
            if (peer.IsSelf) changes = mine;
            else if (!here.State.TryGet(peer, Changes, out changes)) continue;
            members.Add((peer.NetId, changes));
            clock = Math.Max(clock, changes.Values.Select(change => change.T).DefaultIfEmpty().Max());
        }

        var service = Api.NetService();
        // What differs from the last look was picked here, by this player.
        var picked = selections.Where(row => seen.GetValueOrDefault(row.Key, Vanilla) != row.Value).ToArray();
        if (picked.Length > 0)
        {
            clock++;
            foreach (var (group, option) in picked) mine[group] = new Change(option, clock);
            here.State.Publish(Changes, mine);
        }
        else
        {
            bool applied = false;
            foreach (var (group, option) in Merge(members))
            {
                string now = selections.GetValueOrDefault(group, Vanilla);
                if (now == option || refused.Contains(group + "=" + option)) continue;
                if (!Api.IsAllowed(allowed, group, option) || !Api.Apply(group, option))
                {
                    refused.Add(group + "=" + option);
                    GD.PushWarning($"[DPS SkinShare] {group}={option} is not available here.");
                }
                else applied = true;
            }
            if (applied) PartySync.Tools?.RefreshCharacterSelect();
        }
        seen = new Dictionary<string, string>(Api.Selections()!, StringComparer.OrdinalIgnoreCase);
        if (service != null) ShowOnTeammates(service, seen);
    }

    private static void PublishLook(ISession here)
    {
        if (look.Length > 0 && ticks % 4 != 0) return;
        string whole = LookShare.Pack(LookShare.Capture(here.SharedMods?.Select(mod => mod.Id).ToArray()));
        if (whole == look) return;
        look = whole;
        here.State.Publish(Look, whole);
    }

    // True when something was just put on.
    private static bool FollowLook(ISession here, Peer owner)
    {
        if (!here.State.TryGet(owner, Look, out string whole) || whole == look) return false;
        look = whole;
        var missing = LookShare.Apply(LookShare.Unpack(whole));
        if (missing.Count > 0) GD.PushWarning($"[DPS SkinShare] not available here: {string.Join(", ", missing)}");
        Following = true;
        return true;
    }

    // In a run SkinChanger draws teammates from what they had when it started, so tell it again.
    private static void ShowOnTeammates(INetGameService service, Dictionary<string, string> selections)
    {
        creatures.RemoveAll(node => !GodotObject.IsInstanceValid(node));
        foreach (var node in creatures)
        {
            if (node.Entity.Player is not { } player || player.NetId == service.NetId) continue;
            string character = player.Character.Id.Entry.ToLowerInvariant();
            string option = selections.GetValueOrDefault(character, Vanilla);
            if (teammates.GetValueOrDefault(player.NetId) == option) continue;
            teammates[player.NetId] = option;
            Api.ApplyTeammate(node.Entity, character, option);
        }
    }

    private static void Leave()
    {
        if (!entered) return;
        entered = false;
        clock = 0;
        allowed = null;
        look = "";
        Following = false;
        mine.Clear();
        refused.Clear();
        teammates.Clear();
        if (File.Exists(BackupFile)) Restore();
        LookShare.Restore();
    }

    private static void Restore()
    {
        var before = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(BackupFile)) ?? [];
        foreach (var (group, option) in Api.Selections()!)
        {
            string original = before.GetValueOrDefault(group, Vanilla);
            if (original != option) Api.Apply(group, original);
        }
        File.Delete(BackupFile);
    }

    // SkinChanger has no public API for any of this, so it is reached by reflection.
    private static class Api
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        internal static Type? Type(string name) => AccessTools.TypeByName("STS2SkinChanger." +
            (name is "ContextualSkinControls" or "CharacterAppearanceScreen" ? "Ui." : "Core.") + name);

        private static object? Member(Type? type, object? target, string name) =>
            type?.GetProperty(name, Any)?.GetValue(target) ?? type?.GetField(name, Any)?.GetValue(target);

        private static object? Catalog => Member(Type("SkinService"), null, "Catalog");

        internal static Dictionary<string, string>? Selections()
        {
            if (Catalog == null || Member(Type("SkinService"), null, "Config") is not { } config ||
                Member(config.GetType(), config, "Selections") is not IDictionary<string, string> selections) return null;
            var enemies = SkinBridge.EnemyCategories().SelectMany(category => category.Enemies)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            return selections.Where(row => !row.Key.StartsWith("cards:", StringComparison.OrdinalIgnoreCase) &&
                    !enemies.Contains(row.Key))
                .ToDictionary(row => row.Key, row => row.Value, StringComparer.OrdinalIgnoreCase);
        }

        internal static INetGameService? NetService() =>
            Member(Type("MultiplayerSkinSync"), null, "_netService") as INetGameService;

        // A skin is available when every MOD it is drawn from is one the host shares.
        internal static bool IsAllowed(HashSet<string>? shared, string group, string option)
        {
            if (shared == null || option == Vanilla || Catalog is not { } catalog) return true;
            var providers = (IEnumerable?)AccessTools.Method(catalog.GetType(), "GetSelectionProviderIds")
                ?.Invoke(catalog, [group, option]);
            var ids = providers?.Cast<string>().Select(id => id.Split("::source:")[0]).ToArray() ?? [];
            return ids.Length > 0 && ids.All(shared.Contains);
        }

        internal static bool Apply(string group, string option)
        {
            // Going through an open selector also refreshes the character select preview.
            var tree = (SceneTree)Engine.GetMainLoop();
            foreach (var node in tree.Root.FindChildren("STS2SkinSelector", "HBoxContainer", true, false))
            {
                if (node is not HBoxContainer selector || !selector.IsVisibleInTree() ||
                    selector.GetMeta("sts2_skin_group", "").AsString() != group ||
                    selector.GetNodeOrNull<OptionButton>("SkinDropdown") is not { } dropdown) continue;
                for (int i = 0; i < dropdown.ItemCount; i++)
                {
                    if (dropdown.GetItemMetadata(i).AsString() != option) continue;
                    dropdown.Select(i);
                    AccessTools.Method(Type("ContextualSkinControls"), "ApplyDropdownSelection")
                        .Invoke(null, [selector, dropdown, i]);
                    return true;
                }
            }
            bool done = (bool)AccessTools.Method(Type("SkinService"), "ApplySelection").Invoke(null, [group, option])!;
            if (done) AccessTools.Method(Type("ContextualSkinControls"), "RefreshCharacterSelectDropdown")?.Invoke(null, [group]);
            return done;
        }

        internal static void ApplyTeammate(object creature, string group, string option) =>
            AccessTools.Method(Type("MultiplayerSkinSync"), "TrySetLocalFallbackSkin")
                ?.Invoke(null, [creature, group, option, null]);

        // Remove what is not shared from SkinChanger's two skin lists.
        internal static void Limit(Harmony harmony)
        {
            if (AccessTools.Method(Type("ContextualSkinControls"), "Populate") is { } populate)
                harmony.Patch(populate, postfix: new HarmonyMethod(typeof(Api), nameof(AfterSelector)));
            if (AccessTools.Method(Type("CharacterAppearanceScreen"), "PopulateSkinDropdown") is { } screen)
                harmony.Patch(screen, postfix: new HarmonyMethod(typeof(Api), nameof(AfterScreen)));
        }

        private static void AfterSelector(HBoxContainer __0)
        {
            if (__0.GetNodeOrNull<OptionButton>("SkinDropdown") is { } dropdown)
                Filter(dropdown, __0.GetMeta("sts2_skin_group", "").AsString());
        }

        private static void AfterScreen(Node __instance)
        {
            var group = Member(__instance.GetType(), __instance, "_group");
            if (group != null && Member(group.GetType(), group, "Id") is string id &&
                __instance.FindChildren("*", "OptionButton", true, false).OfType<OptionButton>()
                    .FirstOrDefault(button => button.Name.ToString().Contains("Skin")) is { } dropdown)
                Filter(dropdown, id);
        }

        private static void Filter(OptionButton dropdown, string group)
        {
            if (allowed == null || group.Length == 0) return;
            string selected = dropdown.Selected >= 0 ? dropdown.GetItemMetadata(dropdown.Selected).AsString() : "";
            for (int i = dropdown.ItemCount - 1; i >= 0; i--)
                if (!IsAllowed(allowed, group, dropdown.GetItemMetadata(i).AsString()))
                    dropdown.RemoveItem(i);
            for (int i = 0; i < dropdown.ItemCount; i++)
                if (dropdown.GetItemMetadata(i).AsString() == selected) dropdown.Select(i);
        }
    }

    [HarmonyPatch(typeof(NCreature), nameof(NCreature._Ready))]
    private static class CreaturePatch
    {
        private static void Postfix(NCreature __instance)
        {
            if (__instance.Entity.Player != null) creatures.Add(__instance);
        }
    }
}
