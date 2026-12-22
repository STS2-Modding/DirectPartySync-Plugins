// The files a voice pack description points to: only what it names, and nothing from outside it.
using System.Diagnostics;
using DirectPartySync.Voice;

string root = Path.Combine(Path.GetTempPath(), "DPSVoice-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    string audio = Path.Combine(root, "voice.ogg");
    File.WriteAllBytes(audio, [1, 2, 3, 4, 5]);
    File.WriteAllText(Path.Combine(root, "Required.json"), """{"id":"Required"}""");
    string voiceRoot = Path.Combine(root, "voice-fixture");
    Directory.CreateDirectory(Path.Combine(voiceRoot, "audio"));
    File.Copy(audio, Path.Combine(voiceRoot, "audio", "voice.ogg"));
    File.WriteAllText(Path.Combine(voiceRoot, "audio", "subtitles_ja.json"), "{}");
    File.WriteAllText(Path.Combine(voiceRoot, "audio", "private.json"), "{}");
    string voiceDescriptor = Path.Combine(voiceRoot, "voicepack.json");
    File.WriteAllText(voiceDescriptor, """{"character_id":"REGENT","voices_dir":"audio"}""");
    var descriptor = new VoiceDescriptor("voicepack.json", "REGENT", ["audio/voice.ogg"]);
    var collected = VoicePackAssets.Collect(voiceRoot, [descriptor]);
    if (collected.Count != 3 || collected.Any(path => path.EndsWith("private.json")))
        throw new InvalidOperationException("Voice collection included unexpected files");
    void Rejected(string label, Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException($"Accepted: {label}");
    }
    File.WriteAllText(Path.Combine(root, "private.png"), "secret");
    File.WriteAllText(Path.Combine(voiceRoot, "outside.ogg"), "secret");
    File.WriteAllText(Path.Combine(voiceRoot, "audio", "tool.exe"), "no");
    string absolute = Path.Combine(root, "private.png").Replace("\\", "/");
    foreach (var (label, field) in new[]
    {
        ("parent traversal", "\"icon_path\":\"../private.png\""),
        ("absolute path", $"\"icon_path\":\"{absolute}\""),
        ("missing referenced file", "\"icon_path\":\"audio/missing.png\""),
        ("disallowed extension", "\"icon_path\":\"audio/tool.exe\""),
        ("font traversal", "\"font_paths\":{\"jpn\":\"../private.ttf\"}"),
        ("subtitle traversal", "\"subtitle_dir\":\"..\""),
        ("non-string reference", "\"icon_path\":5")
    })
    {
        File.WriteAllText(voiceDescriptor, "{\"character_id\":\"REGENT\",\"voices_dir\":\"audio\"," + field + "}");
        Rejected(label, () => VoicePackAssets.Collect(voiceRoot, [descriptor]));
    }
    File.WriteAllText(voiceDescriptor, """{"character_id":"REGENT","voices_dir":"audio"}""");
    Rejected("audio outside the package", () => VoicePackAssets.Collect(voiceRoot, [descriptor with { Audio = ["../voice.ogg"] }]));
    Rejected("non-audio listed as audio", () => VoicePackAssets.Collect(voiceRoot, [descriptor with { Audio = ["audio/private.json"] }]));
    Rejected("descriptor outside the package", () => VoicePackAssets.Collect(voiceRoot, [descriptor with { File = "../Required.json" }]));
    string linked = Path.Combine(voiceRoot, "linked");
    string elsewhere = Path.Combine(root, "elsewhere");
    Directory.CreateDirectory(elsewhere);
    File.Copy(audio, Path.Combine(elsewhere, "voice.ogg"));
    using (var link = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{linked}\" \"{elsewhere}\"")
        { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!)
        link.WaitForExit();
    if (!Directory.Exists(linked)) throw new InvalidOperationException("Junction fixture was not created");
    Rejected("audio through a junction", () => VoicePackAssets.Collect(voiceRoot, [descriptor with { Audio = ["linked/voice.ogg"] }]));
    Directory.Delete(linked);
    File.WriteAllText(voiceDescriptor, """{"character_id":"REGENT","voices_dir":"audio"}""");
    var found = VoicePackAssets.Find(voiceRoot, Directory.GetFiles(voiceRoot, "*", SearchOption.AllDirectories));
    if (found is not [{ Character: "REGENT", File: "voicepack.json", Audio: ["audio/voice.ogg"] }])
        throw new InvalidOperationException("The voice pack description was not found as written");
    Console.WriteLine("PASS: voice asset collection rejects traversal, absolute, linked, missing and foreign file types");
}
finally { Directory.Delete(root, true); }
