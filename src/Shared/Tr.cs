using System.Reflection;
using Godot;

namespace DirectPartySync.Plugins;

/// <summary>Text for the player: <c>Tr.T("area.name", args)</c>. The languages are the ones embedded in the plugin
/// that compiled this file; the game's language is read at each call, so a change shows at the next text.
/// Compiled into each plugin that has texts.</summary>
internal static class Tr
{
    private static readonly Translations Languages = Translations.Load(Assembly.GetExecutingAssembly());

    /// <summary>The text for <paramref name="key"/> with <c>{0}</c>, <c>{1}</c>... filled in. Never empty, never throws.</summary>
    internal static string T(string key, params object?[] args) => Languages.Get(Locale(), key, args);

    private static string? Locale()
    {
        try { return TranslationServer.GetLocale(); }
        catch (Exception) { return null; }
    }
}
