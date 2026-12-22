using DirectPartySync.Contracts;
using Godot;
using MegaCrit.Sts2.Core.Modding;

namespace DirectPartySync.BaseLib;

[ModInitializer(nameof(Initialize))]
public static class Entry
{
    private static IRegistration? registration;

    public static void Initialize()
    {
        try { registration = PartySync.Register(new BaseLibPlugin()); }
        catch (Exception error) { GD.PushWarning($"[DPS BaseLib] {error}"); }
    }
}

/// <summary>BaseLib's config classes as a source for settings sync. Nothing is shared unless a definition names it.</summary>
internal sealed class BaseLibPlugin : IPartyPlugin
{
    public PluginDescriptor Descriptor { get; } = new("dps.baselib", "1.0.0", new ApiRange(new(0, 2), new(0, 2)),
        [new ModRequirement("BaseLib")]);

    public void Configure(IPluginBuilder builder) => builder.Add<ISettingsProvider>(new BaseLibSettings());

    public ValueTask OnDisposeAsync(CancellationToken stop) => ValueTask.CompletedTask;
}
