using DirectPartySync.Contracts;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Godot;
using MegaCrit.Sts2.Core.Models;
using DirectPartySync.Plugins;

namespace DirectPartySync.SkinChanger;

// The host's appearance beyond character skins: card art order, single cards and enemy looks.
// It is taken as data on the host, put on by a guest, and the guest's own settings are kept in a file
// until they have been put back.
internal static class LookShare
{
    internal sealed record Row(string Id, bool On);
    internal sealed record Look(
        Dictionary<string, List<Row>> Cards, Dictionary<string, string> Overrides,
        Dictionary<string, List<Row>> Enemies, Dictionary<string, string> Picks);

    internal const string CardItem = "cards:item:";
    private static string ConfigBackup => Path.Combine(PartySync.DataFolder, "skin-config-before.json");

    internal static bool HasBackup => File.Exists(ConfigBackup);

    // Only what comes from MODs the host shares; null means no limit.
    internal static Look Capture(IReadOnlyCollection<string>? shared)
    {
        bool Shared(string option) => shared == null || option.StartsWith("__", StringComparison.Ordinal) ||
            shared.Contains(option.Split("::")[0], StringComparer.OrdinalIgnoreCase);
        List<Row> Rows(SkinBridge.Row[] rows) => rows.Where(row => Shared(row.Id)).Select(row => new Row(row.Id, row.Enabled)).ToList();

        var categories = SkinBridge.EnemyCategories();
        return new Look(
            SkinBridge.CardGroups().ToDictionary(group => group.Id, group => Rows(SkinBridge.Rows(group.Id))),
            SkinBridge.Selections().Where(row => row.Key.StartsWith(CardItem, StringComparison.OrdinalIgnoreCase) && Shared(row.Value))
                .ToDictionary(row => row.Key.ToLowerInvariant(), row => row.Value),
            categories.ToDictionary(category => category.Id, category => Rows(SkinBridge.EnemyRows(category.Id))),
            categories.SelectMany(category => category.Enemies).Distinct()
                .Select(enemy => (Enemy: enemy, Pick: SkinBridge.EnemyPick(enemy)))
                .Where(row => row.Pick != SkinBridge.Follow && Shared(row.Pick))
                .ToDictionary(row => row.Enemy, row => row.Pick));
    }

    // Returns what could not be put on here.
    internal static List<string> Apply(Look look)
    {
        var missing = new List<string>();
        void Try(string what, Action action)
        {
            try { action(); }
            catch (Exception error)
            {
                missing.Add(what);
                GD.PushWarning($"[DPS SkinChanger] host appearance {what}: {error.GetBaseException().Message}");
            }
        }

        foreach (var (group, _) in SkinBridge.CardGroups())
            Try($"cards {group}", () => Arrange(look.Cards.GetValueOrDefault(group) ?? [], () => SkinBridge.Rows(group),
                ids => SkinBridge.Order(group, ids), (id, on) => SkinBridge.Enable(group, id, on)));

        var cards = ModelDb.AllCards.GroupBy(card => (CardItem + card.Id).ToLowerInvariant())
            .ToDictionary(entry => entry.Key, entry => entry.First());
        var mine = SkinBridge.Selections().Where(row => row.Key.StartsWith(CardItem, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(row => row.Key.ToLowerInvariant(), row => row.Value);
        foreach (string key in mine.Keys.Except(look.Overrides.Keys).Where(cards.ContainsKey))
            Try(key, () => SkinBridge.Pick(cards[key], SkinBridge.Inherit));
        foreach (var (key, option) in look.Overrides.Where(row => mine.GetValueOrDefault(row.Key) != row.Value))
        {
            if (cards.TryGetValue(key, out var card)) Try(key, () => SkinBridge.Pick(card, option));
            else missing.Add(key);
        }

        foreach (var (category, enemies) in SkinBridge.EnemyCategories())
        {
            Try($"enemies {category}", () => Arrange(look.Enemies.GetValueOrDefault(category) ?? [],
                () => SkinBridge.EnemyRows(category), ids => SkinBridge.OrderEnemy(category, ids),
                (id, on) => SkinBridge.EnableEnemy(category, id, on)));
            foreach (string enemy in enemies)
            {
                string wanted = look.Picks.GetValueOrDefault(enemy, SkinBridge.Follow);
                if (SkinBridge.EnemyPick(enemy) != wanted) Try(enemy, () => SkinBridge.SetCharacterSkin(enemy, wanted));
            }
        }

        return missing;
    }

    // The host's order first; what only exists here goes below, switched off.
    private static void Arrange(List<Row> wanted, Func<SkinBridge.Row[]> rows, Action<IReadOnlyList<string>> order,
        Action<string, bool> enable)
    {
        var here = rows();
        var ids = wanted.Select(row => row.Id).Where(id => here.Any(row => row.Id == id))
            .Concat(here.Select(row => row.Id).Where(id => wanted.All(row => row.Id != id))).ToList();
        if (!ids.SequenceEqual(here.Select(row => row.Id))) order(ids);
        foreach (var row in rows())
        {
            bool on = wanted.FirstOrDefault(entry => entry.Id == row.Id)?.On == true;
            if (row.Enabled != on) enable(row.Id, on);
        }
    }

    internal static void Backup()
    {
        if (HasBackup) return; // an earlier one is still waiting to be put back, and it is the real one
        Directory.CreateDirectory(PartySync.DataFolder);
        SkinBridge.SaveSettingsTo(ConfigBackup);
    }

    internal static void Restore()
    {
        if (!HasBackup) return;
        SkinBridge.RestoreSettingsFrom(ConfigBackup);
        File.Delete(ConfigBackup);
    }

    // Compressed: the channel carries at most 256 KB.
    internal static string Pack(Look look)
    {
        using var output = new MemoryStream();
        using (var zip = new GZipStream(output, CompressionLevel.SmallestSize, true))
            zip.Write(JsonSerializer.SerializeToUtf8Bytes(look));
        return Convert.ToBase64String(output.ToArray());
    }

    internal static Look Unpack(string packed)
    {
        using var input = new GZipStream(new MemoryStream(Convert.FromBase64String(packed)), CompressionMode.Decompress);
        var buffer = new byte[2 * 1024 * 1024];
        int length = input.ReadAtLeast(buffer, buffer.Length, false);
        if (length == buffer.Length) throw new InvalidDataException(Tr.T("skin.error.hostTooBig"));
        return JsonSerializer.Deserialize<Look>(Encoding.UTF8.GetString(buffer, 0, length))
            is { Cards: not null, Overrides: not null, Enemies: not null, Picks: not null } look
            ? look : throw new InvalidDataException(Tr.T("skin.error.hostBroken"));
    }
}
