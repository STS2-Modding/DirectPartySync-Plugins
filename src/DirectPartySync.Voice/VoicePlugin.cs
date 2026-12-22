using DirectPartySync.Contracts;
using DirectPartySync.Contracts.Ui;
using Godot;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using DirectPartySync.Plugins;

namespace DirectPartySync.Voice;

[ModInitializer(nameof(Initialize))]
public static class Entry
{
    private static IRegistration? registration;

    public static void Initialize()
    {
        try
        {
            registration = PartySync.Register(new VoicePlugin());
            VoiceShare.Start();
        }
        catch (Exception error) { GD.PushWarning($"[DPS Voice] {error}"); }
    }
}

/// <summary>VoiceModFramework in a party: the host's voice packs for everyone, the files a pack names, and the voice
/// tab of the appearance screen. None of VoiceModFramework's code is used.</summary>
internal sealed class VoicePlugin : IPartyPlugin, IFeature, IModClassifier, IPackageContributor, ISessionParticipant,
    IAppearanceProvider
{
    private const string Framework = "voicemod";

    public PluginDescriptor Descriptor { get; } = new("dps.voice", "1.0.0", new ApiRange(new(0, 1), new(0, 2)),
        [new ModRequirement(Framework)]);

    FeatureDescriptor IFeature.Descriptor { get; } = new("voice-sharing", new(1, 0), FeatureScope.RequiredWhenActive);

    public void Configure(IPluginBuilder builder)
    {
        builder.Add<IFeature>(this);
        builder.Add<IModClassifier>(this);
        builder.Add<IPackageContributor>(this);
        builder.Add<ISessionParticipant>(this);
        builder.Add<IAppearanceProvider>(this);
    }

    public ValueTask OnDisposeAsync(CancellationToken stop) => ValueTask.CompletedTask;

    public FeatureActivation Evaluate(IHostContext host) => host.SharedMods.Any(mod => mod.Id == Framework)
        ? new(true, Reason: Tr.T("voice.reason")) : FeatureActivation.Inactive;

    // A MOD that brings voice packs is a voice MOD; the framework itself is a library, unless it brings one.
    public ModCategory? Classify(ModFacts mod)
    {
        if (mod.AffectsGameplay) return null;
        if (VoicePackAssets.Find(mod.Folder, mod.Files).Length > 0) return ModCategory.Voice;
        return mod.Id == Framework ? ModCategory.Library : null;
    }

    public IEnumerable<string> Files(string folder, IReadOnlyList<string> files) =>
        VoicePackAssets.Collect(folder, VoicePackAssets.Find(folder, files));

    public void Joined(ISession session) => VoiceShare.Joined(session);

    public int Order => 10;

    public AppearanceOffer? CharacterShown(Control screen, CharacterModel? character)
    {
        if (VoicePage.State() is not { } voice) return null;
        var spoken = character == null ? null : voice.Packs.FirstOrDefault(pack => pack.Selected && VoicePage.Same(pack.Character, character));
        return new(Tr.T("voice.offer"), spoken == null ? [] : [new(Tr.T("voice.tab"), voice.Enabled ? spoken.Name : Tr.T("voice.off"))]);
    }

    public IAppearancePage Open(IAppearanceHost host) => new VoicePage(host);
}
