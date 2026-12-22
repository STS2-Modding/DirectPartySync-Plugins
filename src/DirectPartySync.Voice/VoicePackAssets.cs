using System.Text.Json;
using System.Text.Json.Nodes;
using DirectPartySync.Plugins;

namespace DirectPartySync.Voice;

internal sealed record VoiceDescriptor(string File, string Character, string[] Audio);

// VoiceModFramework descriptor v1.13: collect only explicitly referenced files.
internal static class VoicePackAssets
{
    internal static HashSet<string> Collect(string root, IEnumerable<VoiceDescriptor> descriptors)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var descriptor in descriptors)
        {
            string descriptorPath = Path.GetFullPath(Path.Combine(root, descriptor.File));
            CheckPath(root, descriptorPath);
            string directory = Path.GetDirectoryName(descriptorPath)!;
            var json = JsonNode.Parse(File.ReadAllText(descriptorPath)) as JsonObject
                ?? throw new InvalidDataException(Tr.T("voice.pack.descriptor"));
            result.Add(descriptorPath);
            foreach (string audio in descriptor.Audio)
            {
                string path = Path.GetFullPath(Path.Combine(root, audio));
                CheckPath(directory, path);
                if (Path.GetExtension(path).ToLowerInvariant() is not (".ogg" or ".mp3"))
                    throw new InvalidDataException(Tr.T("voice.pack.format"));
                result.Add(path);
            }
            string? Text(JsonNode? node) => node == null ? null
                : node is JsonValue value && value.TryGetValue(out string? text) ? text
                : throw new InvalidDataException(Tr.T("voice.pack.refNotText"));
            void AddFile(string? relative, string[] allowed)
            {
                if (string.IsNullOrWhiteSpace(relative)) return;
                if (Path.IsPathRooted(relative)) throw new InvalidDataException(Tr.T("voice.pack.absolute"));
                string path = Path.GetFullPath(Path.Combine(directory, relative));
                CheckPath(directory, path);
                if (!allowed.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) || !File.Exists(path))
                    throw new InvalidDataException(Tr.T("voice.pack.refFile", relative));
                result.Add(path);
            }
            foreach (string key in new[] { "icon_path", "bubble_texture", "bubble_shadow_texture" })
                AddFile(Text(json[key]), [".png", ".jpg", ".jpeg", ".webp"]);
            AddFile(Text(json["font_path"]), [".ttf", ".otf"]);
            if (json["font_paths"] is JsonObject fonts)
                foreach (var font in fonts) AddFile(Text(font.Value), [".ttf", ".otf"]);
            string? subtitle = Text(json["subtitle_dir"]) ?? Text(json["voices_dir"]);
            if (!string.IsNullOrWhiteSpace(subtitle))
            {
                if (Path.IsPathRooted(subtitle)) throw new InvalidDataException(Tr.T("voice.pack.subtitleAbsolute"));
                string folder = Path.GetFullPath(Path.Combine(directory, subtitle));
                CheckPath(directory, folder);
                if (Directory.Exists(folder))
                    foreach (string path in Directory.EnumerateFiles(folder, "subtitles_*.json"))
                    {
                        CheckPath(directory, path);
                        result.Add(path);
                    }
            }
        }
        return result;
    }

    /// <summary>The voice pack descriptions among these files: JSON that names a character and a folder of audio.</summary>
    internal static VoiceDescriptor[] Find(string root, IReadOnlyList<string> files)
    {
        string Local(string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
        return files.Where(file => Path.GetExtension(file).Equals(".json", StringComparison.OrdinalIgnoreCase) &&
            new FileInfo(file).Length <= 256 * 1024).Order().Select(Read).OfType<VoiceDescriptor>().ToArray();

        VoiceDescriptor? Read(string file)
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(file)) is not JsonObject json ||
                    json["character_id"] is not JsonValue id || !id.TryGetValue(out string? character) ||
                    json["voices_dir"] is not JsonValue directory || !directory.TryGetValue(out string? folder) ||
                    string.IsNullOrWhiteSpace(character) || string.IsNullOrWhiteSpace(folder) || Path.IsPathRooted(folder)) return null;
                string basePath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, folder));
                string prefix = Path.TrimEndingDirectorySeparator(basePath) + Path.DirectorySeparatorChar;
                if (!basePath.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return null;
                var audio = files.Where(path => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                    Path.GetExtension(path).ToLowerInvariant() is ".ogg" or ".wav" or ".mp3").Order().Select(Local).ToArray();
                return audio.Length == 0 ? null : new VoiceDescriptor(Local(file), character, audio);
            }
            catch (Exception error) when (error is JsonException or IOException or ArgumentException or NotSupportedException)
            { return null; }
        }
    }

    // Below the root, and not through a link that leads elsewhere.
    private static void CheckPath(string root, string path)
    {
        string top = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string full = Path.GetFullPath(path);
        if (!full.StartsWith(top + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Tr.T("voice.pack.outside", Path.GetFileName(path)));
        for (string? current = full; current != null && current.Length > top.Length; current = Path.GetDirectoryName(current))
            if ((File.Exists(current) || Directory.Exists(current)) &&
                File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException(Tr.T("voice.pack.link", Path.GetFileName(path)));
    }
}
