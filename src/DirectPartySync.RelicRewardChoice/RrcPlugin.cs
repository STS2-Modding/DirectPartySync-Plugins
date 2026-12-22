using DirectPartySync.Contracts;
using DirectPartySync.Plugins;
using Godot;
using MegaCrit.Sts2.Core.Modding;

namespace DirectPartySync.RelicRewardChoice;

[ModInitializer(nameof(Initialize))]
public static class Entry
{
    private static IRegistration? registration;

    public static void Initialize()
    {
        try { registration = PartySync.Register(new RrcPlugin()); }
        catch (Exception error) { GD.PushWarning($"[DPS RRC] {error}"); }
    }
}

/// <summary>Says which RelicRewardChoice settings are game rules the host's value decides, and what they do. Reading and
/// writing them is up to a provider plugin (ModConfig, where the MOD keeps them); the independent patch
/// A MOD that declares what it carries itself (a SettingsSyncManifest) is left alone by DPS.</summary>
internal sealed class RrcPlugin : IPartyPlugin
{
    private const string Rrc = "RelicRewardChoice";

    // Only the settings that decide what a guest is offered, with their ranges in the MOD.
    private static string Definitions => $$"""
        { "schema": 1, "modId": "RelicRewardChoice", "settings": [
          { "key": "elite_relic_choice_count", "type": "int", "min": 1, "max": 7, "policy": "HostEnforced", "apply": "BeforeRunStart",
            "impact": {{Impact(Tr.T("rrc.impact.elite.count"))}} },
          { "key": "elite_extra_choices_match_base_rarity", "type": "bool", "policy": "HostEnforced", "apply": "BeforeRunStart",
            "impact": {{Impact(Tr.T("rrc.impact.elite.rarity"))}} },
          { "key": "multiplayer_elite_shared_relics", "type": "bool", "policy": "HostEnforced", "apply": "BeforeRunStart",
            "impact": {{Impact(Tr.T("rrc.impact.elite.shared"))}} },
          { "key": "treasure_relic_choice_count", "type": "int", "min": 1, "max": 10, "policy": "HostEnforced", "apply": "BeforeRunStart",
            "impact": {{Impact(Tr.T("rrc.impact.treasure.count"))}} },
          { "key": "treasure_extra_choices_match_base_rarity", "type": "bool", "policy": "HostEnforced", "apply": "BeforeRunStart",
            "impact": {{Impact(Tr.T("rrc.impact.treasure.rarity"))}} },
          { "key": "multiplayer_treasure_shared_relics", "type": "bool", "policy": "HostEnforced", "apply": "BeforeRunStart",
            "impact": {{Impact(Tr.T("rrc.impact.treasure.shared"))}} } ] }
        """;

    // The text goes into JSON, so it is escaped.
    private static string Impact(string text) => "\"" + System.Text.Encodings.Web.JavaScriptEncoder.Default.Encode(text) + "\"";

    public PluginDescriptor Descriptor { get; } = new("dps.relicrewardchoice", "1.0.0", new ApiRange(new(0, 2), new(0, 2)),
        [new ModRequirement(Rrc)]);

    public void Configure(IPluginBuilder builder) => builder.Add(new SettingsDefinitions(Definitions));

    public ValueTask OnDisposeAsync(CancellationToken stop) => ValueTask.CompletedTask;
}
