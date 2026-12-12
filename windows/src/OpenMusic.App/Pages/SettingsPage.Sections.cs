namespace OpenMusic.App.Pages;

/// <summary>Settings' sections, for the command palette.</summary>
public sealed partial class SettingsPage
{
    internal static IEnumerable<(string Key, string Glyph, string Title, string Caption)> Sections() =>
        Categories().Select(c => (c.Key, c.Glyph, c.Title, c.Caption));
}
