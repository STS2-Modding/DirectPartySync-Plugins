using System.Text.Json;
using DirectPartySync.Contracts;
using Godot;

namespace DirectPartySync.Voice;

// Which pack speaks for a character is the host's choice for as long as a guest is in the party. The switch and
// the volume stay the player's. What the guest had is kept in a file until it has been put back.
internal static class VoiceShare
{
    private static readonly Channel<Dictionary<string, string>> Picks = new("picks", 1, 0, 8000);
    private static ISession? session;
    private static string published = "", applied = "";
    private static int ticks;

    // A guest whose voice packs are the host's.
    internal static bool Following { get; private set; }

    private static string BackupFile => Path.Combine(PartySync.DataFolder, "voice-before.json");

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

    internal static void Start()
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        var timer = new Godot.Timer { Name = "DpsVoiceShare", WaitTime = 0.5, Autostart = true };
        timer.Timeout += () =>
        {
            try { Tick(); }
            catch (Exception error) { GD.PushWarning($"[DPS VoiceShare] {error}"); timer.Stop(); }
        };
        tree.Root.CallDeferred(Node.MethodName.AddChild, timer);
    }

    private static void Tick()
    {
        if (VoicePage.State() is not { } state) return; // VoiceModFramework is not there, or not ready
        if (session is not { Ended.IsCancellationRequested: false } here)
        {
            // A crash or a quit inside a lobby leaves the backup behind.
            Restore();
            return;
        }
        if (VoicePage.IsOpen) return;
        ticks++;
        var owner = here.Peers.FirstOrDefault(peer => peer.IsHost);
        if (owner == null) return;
        if (here.Self.IsHost)
        {
            if (published.Length > 0 && ticks % 4 != 0) return;
            var mine = Selected(state);
            string whole = JsonSerializer.Serialize(mine);
            if (whole == published) return;
            published = whole;
            here.State.Publish(Picks, mine);
        }
        else if (here.State.TryGet(owner, Picks, out var wanted))
        {
            string whole = JsonSerializer.Serialize(wanted);
            if (whole == applied) return;
            applied = whole;
            Backup(state);
            Speak(wanted);
            Following = true;
            PartySync.Tools?.RefreshCharacterSelect();
        }
    }

    private static Dictionary<string, string> Selected(VoiceFrameworkAdapter.State state) =>
        state.Packs.Where(pack => pack.Selected).ToDictionary(pack => pack.Character, pack => pack.Id);

    private static void Speak(Dictionary<string, string> voices)
    {
        if (VoicePage.State() is not { } state) return;
        foreach (var (character, id) in voices)
            if (state.Packs.Any(pack => pack.Character == character && pack.Id == id && !pack.Selected))
                VoiceFrameworkAdapter.Save(state.Enabled, state.VolumeDb, character, id);
    }

    private static void Backup(VoiceFrameworkAdapter.State state)
    {
        if (File.Exists(BackupFile)) return; // an earlier one is still waiting to be put back, and it is the real one
        Directory.CreateDirectory(PartySync.DataFolder);
        File.WriteAllText(BackupFile, JsonSerializer.Serialize(Selected(state)));
    }

    private static void Restore()
    {
        if (!File.Exists(BackupFile)) return;
        Speak(JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(BackupFile)) ?? []);
        File.Delete(BackupFile);
    }

    private static void Leave()
    {
        published = applied = "";
        if (!Following) return;
        Following = false;
        Restore();
    }
}
