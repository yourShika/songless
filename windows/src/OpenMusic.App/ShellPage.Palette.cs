using OpenMusic.App.Controls;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App;

/// <summary>The command palette (Ctrl+K) over the window.</summary>
public sealed partial class ShellPage
{
    private CommandPalette? _palette;

    internal CommandPalette? Palette => _palette;

    public bool IsPaletteOpen => _palette?.IsOpen == true;

    public void TogglePalette()
    {
        if (IsPaletteOpen)
        {
            _palette!.Close();
            return;
        }
        if (IsOnboarding || IsRecapOpen) return;
        if (_palette is null)
        {
            _palette = new CommandPalette();
            Grid.SetRowSpan(_palette, 3);
            // Over full screen and its confirmations too.
            Canvas.SetZIndex(_palette, 2);
            Root.Children.Add(_palette);
        }
        _palette.Open();
    }

    /// <summary>The search page for <paramref name="words"/>, as typing them into the search box does.</summary>
    internal void SearchFor(string words)
    {
        SearchBox.Text = words;
        Search(words);
    }
}
