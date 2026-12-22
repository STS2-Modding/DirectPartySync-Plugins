using DirectPartySync.Contracts;
using Godot;
using MegaCrit.Sts2.Core.Modding;

namespace DirectPartySync.ModConfig;

[ModInitializer(nameof(Initialize))]
public static class Entry
{
    private static IRegistration? registration;

    public static void Initialize()
    {
        try { registration = PartySync.Register(new ModConfigPlugin()); }
        catch (Exception error) { GD.PushWarning($"[DPS ModConfig] {error}"); }
    }
}

/// <summary>ModConfig as a source for settings sync. Nothing is shared unless a definition names it.</summary>
internal sealed class ModConfigPlugin : IPartyPlugin
{
    public PluginDescriptor Descriptor { get; } = new("dps.modconfig", "1.0.0", new ApiRange(new(0, 2), new(0, 2)),
        [new ModRequirement("ModConfig")]);

    public void Configure(IPluginBuilder builder) => builder.Add<ISettingsProvider>(new ModConfigSettings());

    public ValueTask OnDisposeAsync(CancellationToken stop) => ValueTask.CompletedTask;
}
