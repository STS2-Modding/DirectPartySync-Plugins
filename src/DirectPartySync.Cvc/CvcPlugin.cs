using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using DirectPartySync.Contracts;
using DirectPartySync.Plugins;
using Godot;
using MegaCrit.Sts2.Core.Modding;

namespace DirectPartySync.Cvc;

[ModInitializer(nameof(Initialize))]
public static class Entry
{
    private static IRegistration? registration;

    public static void Initialize()
    {
        try { registration = PartySync.Register(new CvcPlugin()); }
        catch (Exception error) { GD.PushWarning($"[DPS CVC] {error}"); }
    }
}

/// <summary>Gives guests the host's choice of which MODs CrossVersionCompat repairs, and compares the results.
/// It only reads and writes CVC's files; none of CVC's code is used.</summary>
internal sealed class CvcPlugin : IPartyPlugin, IFeature, ISnapshotContributor, IDependencyContributor, IDiagnosticsContributor, IModClassifier
{
    private const string Cvc = "CrossVersionCompat";
    private const string SelectionFile = "cross_version_compat_selection.json";
    private static readonly SafePath Selection = new(FileRoot.ModSettings, SelectionFile);

    public PluginDescriptor Descriptor { get; } = new("dps.cvc", "1.0.0", new ApiRange(new(0, 1), new(0, 2)),
        [new ModRequirement(Cvc)]);

    FeatureDescriptor IFeature.Descriptor { get; } = new("cvc-selection", new(1, 0), FeatureScope.RequiredWhenActive);

    public void Configure(IPluginBuilder builder)
    {
        builder.Add<IFeature>(this);
        builder.Add<ISnapshotContributor>(this);
        builder.Add<IDependencyContributor>(this);
        builder.Add<IDiagnosticsContributor>(this);
        builder.Add(new SettingsFiles([SelectionFile]));
        builder.Add<IModClassifier>(this);
    }

    public ValueTask OnDisposeAsync(CancellationToken stop) => ValueTask.CompletedTask;

    public FeatureActivation Evaluate(IHostContext host) => host.SharedMods.Any(mod => mod.Id == Cvc)
        ? new(true, Reason: Tr.T("cvc.reason")) : FeatureActivation.Inactive;

    public ModCategory? Classify(ModFacts mod) => mod.Id == Cvc ? ModCategory.Compatibility : null;

    public IEnumerable<string> Needs(IReadOnlyList<SharedMod> shared)
    {
        var evidence = Evidence();
        var ids = shared.Select(mod => mod.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return ModManager.GetLoadedMods().Any(mod => mod.manifest?.id is { } id && ids.Contains(id) &&
            (evidence.ContainsKey(id) || Repaired(mod))) ? [Cvc] : [];
    }

    public ExtensionData? Capture(IHostContext host)
    {
        var provider = ModManager.GetLoadedMods().FirstOrDefault(mod => mod.manifest?.id == Cvc);
        if (provider == null || !host.SharedMods.Any(mod => mod.Id == Cvc)) return null;
        var selected = Parse(File.Exists(Local) ? File.ReadAllText(Local) : null)["Overrides"] as JsonObject ?? new JsonObject();
        var evidence = Evidence();
        var overrides = new JsonObject();
        var observed = new JsonObject();
        foreach (var mod in host.SharedMods.Where(mod => mod.Id != Cvc))
        {
            overrides[mod.Id] = Flag(selected, mod.Id);
            if (evidence.TryGetValue(mod.Id, out string? state)) observed[mod.Id] = state;
        }
        return new ExtensionData(1, new JsonObject
        {
            ["provider"] = Cvc, ["version"] = provider.manifest!.version ?? "",
            ["overrides"] = overrides, ["observed"] = observed,
        });
    }

    public ApplyOutcome Apply(ExtensionData data, ApplyPhase phase, IApplyScope scope)
    {
        var wanted = Overrides(data);
        string? current = scope.Files.ReadText(Selection);
        var model = Parse(current);
        if (model["Overrides"] is not JsonObject overrides) model["Overrides"] = overrides = new JsonObject();
        bool changed = false;
        foreach (var (id, value) in wanted)
        {
            if (Flag(overrides, id) == value) continue;
            changed = true;
            if (value == null) overrides.Remove(id);
            else overrides[id] = value.Value;
        }
        if (!changed) return ApplyOutcome.Done;
        var writes = scope.Files.Begin(Tr.T("cvc.writeLabel"));
        writes.WriteJson(Selection, model.ToJsonString());
        scope.Commit(writes.Commit);
        // Before the restart one is coming anyway; after it, CVC has already read the old choice.
        return phase == ApplyPhase.AfterRestart ? ApplyOutcome.RestartRequired : ApplyOutcome.Done;
    }

    public IReadOnlyList<string> Verify(ExtensionData data)
    {
        var problems = new List<string>();
        var overrides = Parse(File.Exists(Local) ? File.ReadAllText(Local) : null)["Overrides"] as JsonObject ?? new JsonObject();
        foreach (var (id, value) in Overrides(data))
            if (Flag(overrides, id) != value) problems.Add(Tr.T("cvc.verify.targets", id));
        var local = Evidence();
        foreach (var (id, state) in Observed(data))
            if (local.TryGetValue(id, out var result) && result != state)
                problems.Add(Tr.T("cvc.verify.result", id));
        return problems;
    }

    public IEnumerable<string> Describe()
    {
        var evidence = Evidence();
        foreach (var mod in ModManager.Mods.Where(mod => mod.manifest?.id != null))
        {
            string id = mod.manifest!.id!;
            if (evidence.TryGetValue(id, out string? state))
                yield return Tr.T("cvc.describe.recorded", id, mod.manifest.minGameVersion ?? Tr.T("cvc.none"), state == "fault" ? Tr.T("cvc.state.fault") : Tr.T("cvc.state.recorded"));
            else if (Repaired(mod))
                yield return Tr.T("cvc.describe.repaired", id);
            else if (!string.IsNullOrWhiteSpace(mod.manifest.minGameVersion))
                yield return Tr.T("cvc.describe.required", id, mod.manifest.minGameVersion, mod.state);
        }
    }

    public IEnumerable<string> Review(ExtensionData data) => Observed(data)
        .Select(item => Tr.T("cvc.review", item.Id, item.State == "fault" ? Tr.T("cvc.review.fault") : Tr.T("cvc.review.recorded"))).ToArray();

    // The data comes from the host.
    private static Dictionary<string, bool?> Overrides(ExtensionData data)
    {
        if (data.Schema != 1 || data.Data["provider"]?.ToString() != Cvc || data.Data["overrides"] is not JsonObject map ||
            map.Any(pair => pair.Key == Cvc))
            throw new InvalidDataException(Tr.T("cvc.error.data"));
        return map.ToDictionary(pair => pair.Key, pair => pair.Value == null ? null : (bool?)pair.Value.GetValue<bool>());
    }

    private static IEnumerable<(string Id, string State)> Observed(ExtensionData data) =>
        (data.Data["observed"] as JsonObject ?? new JsonObject())
            .Select(pair => (pair.Key, pair.Value?.ToString() ?? ""));

    private static bool? Flag(JsonObject map, string id) => map[id] is JsonValue value && value.TryGetValue(out bool on) ? on : null;

    private static JsonObject Parse(string? text)
    {
        if (text == null) return new JsonObject();
        if (text.Length > 1024 * 1024) throw new InvalidDataException(Tr.T("cvc.error.tooBig"));
        return JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException(Tr.T("cvc.error.format"));
    }

    private static string Local => Path.Combine(OS.GetUserDataDir(), SelectionFile);

    private static Dictionary<string, string> Evidence()
    {
        var states = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string telemetry = Path.Combine(OS.GetUserDataDir(), "cross_version_compat_telemetry_last.jsonl");
        if (!File.Exists(telemetry) || new FileInfo(telemetry).Length > 8 * 1024 * 1024 ||
            File.GetLastWriteTimeUtc(telemetry) < Process.GetCurrentProcess().StartTime.ToUniversalTime()) return states;
        string? build = GameVersion();
        foreach (var row in File.ReadLines(telemetry))
        {
            try
            {
                var json = JsonNode.Parse(row) as JsonObject;
                if (json?["mod_id"]?.GetValue<string>() is not { Length: > 0 } id ||
                    json["game_version"]?.GetValue<string>() != build) continue;
                string? signal = json["event"]?.GetValue<string>();
                string? state = json["repair_state"]?.GetValue<string>();
                if (signal == "cvc_fault" || (json["attributes"]?["count_introduced"] is JsonValue val &&
                    val.TryGetValue(out int failures) && failures > 0))
                    states[id] = "fault";
                else if (state == "repaired" && !states.ContainsKey(id)) states[id] = "repaired";
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException) { }
        }
        return states;
    }

    private static string? GameVersion() => JsonNode.Parse(File.ReadAllText(Path.Combine(
        Path.GetDirectoryName(OS.GetExecutablePath())!, "release_info.json")))?["version"]?.GetValue<string>();

    // CVC writes telemetry only when it rebuilds; later starts load the cached copy silently.
    private static bool Repaired(Mod mod) => mod.assemblies.Any(assembly => !assembly.IsDynamic &&
        assembly.Location.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Contains("cvc_repaired", StringComparer.OrdinalIgnoreCase));
}
