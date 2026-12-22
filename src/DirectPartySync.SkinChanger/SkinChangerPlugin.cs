using DirectPartySync.Contracts;
using DirectPartySync.Contracts.Ui;
using DirectPartySync.Plugins;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;

namespace DirectPartySync.SkinChanger;

[ModInitializer(nameof(Initialize))]
public static class Entry
{
    private static IRegistration? registration;

    public static void Initialize()
    {
        try
        {
            registration = PartySync.Register(new SkinChangerPlugin());
            var harmony = new Harmony("DirectPartySync.SkinChanger");
            harmony.PatchAll(typeof(Entry).Assembly);
            SkinShare.Start(harmony);
        }
        catch (Exception error) { GD.PushWarning($"[DPS SkinChanger] {error}"); }
    }
}

/// <summary>SkinChanger in a party: the host's looks for everyone, and its part of the appearance screen.
/// SkinChanger has no public API, so it is reached by reflection; none of its code is used.</summary>
internal sealed class SkinChangerPlugin : IPartyPlugin, IFeature, ISnapshotContributor, IModClassifier,
    ISessionParticipant, IAppearanceProvider
{
    private const string SkinChanger = "Gurio.SkinChanger";
    private const string Config = SkinChanger + "/skin_changer.json";
    private static readonly string[] Controls =
        ["STS2SkinSelector", "STS2CharacterSkinBundleButton", "STS2CharacterSkinMergeButton"];

    public PluginDescriptor Descriptor { get; } = new("dps.skinchanger", "1.0.0", new ApiRange(new(0, 1), new(0, 2)),
        [new ModRequirement(SkinChanger)]);

    FeatureDescriptor IFeature.Descriptor { get; } = new("skin-sharing", new(1, 0), FeatureScope.RequiredWhenActive);

    public void Configure(IPluginBuilder builder)
    {
        builder.Add<IFeature>(this);
        builder.Add<ISnapshotContributor>(this);
        builder.Add<IModClassifier>(this);
        builder.Add<ISessionParticipant>(this);
        builder.Add<IAppearanceProvider>(this);
        // SkinChanger may forget choices for MODs that are off in the party's set, so its file is kept whole.
        builder.Add(new PreservedFiles([Config]));
    }

    public ValueTask OnDisposeAsync(CancellationToken stop) => ValueTask.CompletedTask;

    public FeatureActivation Evaluate(IHostContext host) => host.SharedMods.Any(mod => mod.Id == SkinChanger)
        ? new(true, Reason: Tr.T("skin.reason")) : FeatureActivation.Inactive;

    // The skin engine travels with the skins it draws, so it is shared by default like them.
    public ModCategory? Classify(ModFacts mod) => mod.Id == SkinChanger ? ModCategory.CharacterSkin : null;

    // Looks travel through the session; the plan only says which file a guest without this plugin has to keep.
    public ExtensionData? Capture(IHostContext host) =>
        new(1, new System.Text.Json.Nodes.JsonObject()) { Preserve = [Config] };
    public ApplyOutcome Apply(ExtensionData data, ApplyPhase phase, IApplyScope scope) => ApplyOutcome.Done;
    public IReadOnlyList<string> Verify(ExtensionData data) => [];

    public void Joined(ISession session) => SkinShare.Joined(session);

    public int Order => 0;

    public AppearanceOffer? CharacterShown(Control screen, CharacterModel? character)
    {
        if (!SkinBridge.Ready) return null;
        HideSkinChanger(screen);
        if (character == null) return new(Tr.T("skin.offer"), []);
        string group = character.CardPool.Title;
        var skins = SkinBridge.CharacterSkins(group);
        string current = SkinBridge.CharacterSkin(group);
        int packs = SkinBridge.Rows(group).Where(row => row.Enabled).Select(row => row.Id.Split("::")[0]).Distinct().Count();
        return new(Tr.T("skin.offer"),
        [
            new(Tr.T("skin.tab.skin"), skins.FirstOrDefault(skin => skin.Id == current).Name ?? Tr.T("skin.standard")),
            new(Tr.T("skin.tab.cards"), packs == 0 ? Tr.T("skin.standard") : Tr.T("skin.offer.packs", packs)),
        ]);
    }

    public IAppearancePage Open(IAppearanceHost host) => new SkinPage(host);

    // Its controls stay in the tree (the screen opens its pack and merge dialogs through them), unseen.
    private static void HideSkinChanger(Node screen)
    {
        foreach (string name in Controls)
        foreach (var node in screen.FindChildren(name, "Control", true, false).OfType<Control>())
        {
            node.Visible = false;
            if (node.HasMeta("dps_hidden")) continue;
            node.SetMeta("dps_hidden", true);
            node.VisibilityChanged += () => { if (node.Visible) node.Visible = false; };
        }
    }
}
