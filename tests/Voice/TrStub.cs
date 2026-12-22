namespace DirectPartySync.Plugins;

/// <summary>Stands in for the game-side text lookup (src/Shared/Tr.cs needs Godot): the key is enough here.</summary>
internal static class Tr
{
    internal static string T(string key, params object?[] args) => key;
}
