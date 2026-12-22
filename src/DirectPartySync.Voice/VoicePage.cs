using DirectPartySync.Contracts.Ui;
using DirectPartySync.Plugins;
using Godot;
using MegaCrit.Sts2.Core.Models;
using static DirectPartySync.Plugins.Paint;

namespace DirectPartySync.Voice;

// The voice tab of the appearance screen: which pack speaks for a character, the common switch and the volume.
internal sealed class VoicePage : IAppearancePage
{
    // While the screen is open a choice may still be taken back, so it is not passed on yet.
    internal static bool IsOpen { get; private set; }

    private readonly IAppearanceHost host;

    internal VoicePage(IAppearanceHost host)
    {
        this.host = host;
        note = new NoteLine(host);
        IsOpen = true;
    }

    private sealed class NoteLine(IAppearanceHost host)
    {
        internal string Text { get => host.Note; set => host.Note = value; }
    }

    // Godot has a control of the same name.
    private static Color Panel => Paint.Panel;

    private readonly Dictionary<CharacterModel, VoiceFrameworkAdapter.State> voiceBefore = [];
    private readonly NoteLine note;
    private string? speaking;

    private VBoxContainer content => host.Content;
    private CharacterModel? character => host.Character;
    private void Run(Action action) => host.Run(action);
    private void Draw() => host.Redraw();

    public bool HasPreview => false;
    public IReadOnlyList<AppearanceTab> Tabs => [new("voice", Tr.T("voice.tab"), () => Run(DrawVoices))];
    public IReadOnlyList<AppearanceTargets> Targets => [];
    public AppearanceReset? Reset => null;
    public void Redrawing() { }
    public void Heading() { }
    public void TargetChanged() { }

    public void Revert()
    {
        foreach (var (model, before) in voiceBefore)
        {
            var chosen = before.Packs.FirstOrDefault(pack => pack.Selected && Same(pack.Character, model));
            VoiceFrameworkAdapter.Save(before.Enabled, before.VolumeDb, chosen?.Character, chosen?.Id);
        }
    }

    public void Closed()
    {
        IsOpen = false;
        if (State() != null) Run(VoiceFrameworkAdapter.Stop);
    }

    internal static bool Same(string voiceCharacter, CharacterModel character) =>
        voiceCharacter.Equals(character.Id.Entry, StringComparison.OrdinalIgnoreCase);

    // Null when VoiceModFramework is not there or has not loaded its settings.
    internal static VoiceFrameworkAdapter.State? State()
    {
        try { return VoiceFrameworkAdapter.Read(); }
        catch (Exception) { return null; }
    }

    private void DrawVoices()
    {
        var model = character!;
        if (State() is not { } state)
        {
            content.AddChild(Text(Tr.T("voice.page.needFramework"), 22, Dim));
            return;
        }
        var enabled = new CheckBox { Text = Tr.T("voice.page.enable"), ButtonPressed = state.Enabled };
        enabled.Toggled += on => ChangeVoice(state, () => VoiceFrameworkAdapter.Save(on, state.VolumeDb, null, null));
        content.AddChild(enabled);
        var volume = new HBoxContainer();
        volume.AddThemeConstantOverride("separation", 16);
        volume.AddChild(Text(Tr.T("voice.page.volume", state.VolumeDb.ToString("0")), 20, Dim));
        var slider = new HSlider
        {
            MinValue = -40, MaxValue = 12, Step = 1, Value = state.VolumeDb,
            CustomMinimumSize = new Vector2(320, 32), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter
        };
        slider.DragEnded += changed =>
        {
            if (changed) ChangeVoice(state, () => VoiceFrameworkAdapter.Save(state.Enabled, (float)slider.Value, null, null));
        };
        volume.AddChild(slider);
        var zero = Flat(Tr.T("voice.page.resetVolume"), false,
            () => ChangeVoice(state, () => VoiceFrameworkAdapter.Save(state.Enabled, 0, null, null)), 20);
        zero.Disabled = state.VolumeDb == 0;
        volume.AddChild(zero);
        content.AddChild(volume);

        var packs = state.Packs.Where(pack => Same(pack.Character, model)).ToArray();
        if (packs.Length == 0)
            content.AddChild(Text(Tr.T("voice.page.noPacks"), 22, Dim));
        foreach (var pack in packs)
        {
            var row = new PanelContainer();
            row.AddThemeStyleboxOverride("panel", Card(pack.Selected ? Lit : Panel, 10));
            var line = new HBoxContainer();
            line.AddThemeConstantOverride("separation", 12);
            row.AddChild(line);
            var names = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            names.AddChild(Text(pack.Name, 24, Colors.White));
            var source = Text(Tr.T("voice.page.source", pack.Source), 18, Dim);
            source.ClipText = true;
            source.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            source.TooltipText = pack.Source;
            source.MouseFilter = Control.MouseFilterEnum.Pass;
            names.AddChild(source);
            var look = Paint.State(pack.Selected);
            names.AddChild(Text(look.Text, 18, look.Color));
            line.AddChild(names);
            line.AddChild(Audition(pack));
            if (!pack.Selected && !VoiceShare.Following)
                line.AddChild(Flat(Tr.T("voice.page.use"), true, () => ChangeVoice(state,
                    () => VoiceFrameworkAdapter.Save(state.Enabled, state.VolumeDb, pack.Character, pack.Id)), 22));
            content.AddChild(row);
        }
    }

    // One button: play, and while it is speaking, stop. It turns back by itself when the voice ends.
    private Button Audition(VoiceFrameworkAdapter.Pack pack)
    {
        string key = $"{pack.Character}/{pack.Id}";
        var button = Flat("▶", false, () => { }, 26);
        button.CustomMinimumSize = new Vector2(72, 52);
        void Show()
        {
            button.Text = speaking == key ? "■" : "▶";
            button.TooltipText = speaking == key ? Tr.T("voice.page.stop") : Tr.T("voice.page.preview");
        }
        button.Pressed += () => Run(() =>
        {
            bool stop = speaking == key;
            VoiceFrameworkAdapter.Stop();
            speaking = null;
            note.Text = "";
            if (!stop && VoiceFrameworkAdapter.Preview(pack.Character, pack.Id)) speaking = key;
            else if (!stop) note.Text = Tr.T("voice.page.noAudio");
            Show();
        });
        var watch = new Godot.Timer { WaitTime = 0.2, Autostart = true };
        watch.Timeout += () => Run(() =>
        {
            if (speaking == key && !VoiceFrameworkAdapter.Playing) speaking = null;
            Show();
        });
        button.AddChild(watch);
        Show();
        return button;
    }

    private void ChangeVoice(VoiceFrameworkAdapter.State before, Action change) => Run(() =>
    {
        voiceBefore.TryAdd(character!, before);
        change();
        note.Text = "";
        Draw();
    });
}
