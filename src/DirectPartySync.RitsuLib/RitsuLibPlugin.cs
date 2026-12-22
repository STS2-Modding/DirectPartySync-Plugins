using System.Reflection;
using DirectPartySync.Contracts;
using DirectPartySync.Plugins;
using Godot;
using MegaCrit.Sts2.Core.Modding;

[assembly: AssemblyMetadata("RitsuLib.ModSettingsInterop.ProviderType", "DirectPartySync.RitsuLib.RitsuPage")]

namespace DirectPartySync.RitsuLib;

[ModInitializer(nameof(Initialize))]
public static class Entry
{
    private static IRegistration? registration;

    public static void Initialize()
    {
        try { registration = PartySync.Register(new RitsuLibPlugin()); }
        catch (Exception error) { GD.PushWarning($"[DPS RitsuLib] {error}"); }
    }
}

/// <summary>A settings page of its own, and RitsuLib's settings as a source for settings sync.</summary>
internal sealed class RitsuLibPlugin : IPartyPlugin, IModClassifier
{
    public PluginDescriptor Descriptor { get; } = new("dps.ritsulib", "1.0.0", new ApiRange(new(0, 2), new(0, 2)),
        [new ModRequirement("STS2-RitsuLib")]);

    public void Configure(IPluginBuilder builder)
    {
        builder.Add(new ProvidesTools());
        builder.Add<IModClassifier>(this);
        builder.Add<ISettingsProvider>(new RitsuSettings());
    }

    public ModCategory? Classify(ModFacts mod) => mod.Id == "STS2-RitsuLib" && !mod.AffectsGameplay ? ModCategory.Library : null;

    public ValueTask OnDisposeAsync(CancellationToken stop) => ValueTask.CompletedTask;
}

// Read by RitsuLib (by name, through the assembly attribute above) to add a page to its settings screen. No
// reference to RitsuLib is needed, and without it nothing happens here.
internal static class RitsuPage
{
    public static object CreateRitsuLibSettingsSchema()
    {
        static Dictionary<string, object> Button(string id, string label, string description, string button) => new()
        {
            ["id"] = id, ["type"] = "button", ["label"] = label, ["description"] = description, ["buttonText"] = button
        };
        return new Dictionary<string, object>
        {
            ["modId"] = "DirectPartySync",
            ["modDisplayName"] = "Direct Party Sync",
            ["pages"] = new object[]
            {
                new Dictionary<string, object>
                {
                    ["pageId"] = "tools", ["title"] = "Direct Party Sync",
                    ["sections"] = new object[]
                    {
                        new Dictionary<string, object>
                        {
                            ["id"] = "tools", ["title"] = Tr.T("ritsu.section"),
                            ["entries"] = new object[]
                            {
                                Button("diagnose", Tr.T("ritsu.diagnose.label"), Tr.T("ritsu.diagnose.description"), Tr.T("ritsu.diagnose.button")),
                                Button("hosts", Tr.T("ritsu.hosts.label"), Tr.T("ritsu.hosts.description"), Tr.T("ritsu.hosts.button"))
                            }
                        }
                    }
                }
            }
        };
    }

    public static object? GetRitsuLibSettingValue(string key) => null;
    public static void SetRitsuLibSettingValue(string key, object value) { }
    public static void SaveRitsuLibSettings() { }

    public static void InvokeRitsuLibSettingAction(string key)
    {
        if (key == "diagnose") PartySync.Tools?.Diagnose();
        if (key == "hosts") PartySync.Tools?.ManageTrustedHosts();
    }
}
