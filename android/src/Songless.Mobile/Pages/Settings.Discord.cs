using Avalonia.Controls;
using Avalonia.Media;
using Songless.Mobile.App;
using Songless.Mobile.Design;
using Songless.Mobile.Views;

namespace Songless.Mobile.Pages;

public sealed partial class SettingsSheet
{
    // MARK: Discord

    private Control? DiscordRow() => !DiscordPresence.IsAvailable ? null
        : Tile("Discord", "bubble.left.and.text.bubble.right.fill", Look.Tint("indigo"), L.T(Model.Discord.IsOn ? "On" : "Off"), () => Open("Discord", DiscordPage));

    private void DiscordPage(Stack into)
    {
        var words = Ui.Text(Model.Discord.Words, Style.Body, Look.Secondary, lines: 4);
        void Now() => words.Text = Model.Discord.Words;
        words.While(() => Model.Discord.Changed += Now, () => Model.Discord.Changed -= Now);
        Section(into, null, L.T("While Songless plays, your Discord profile shows the song, its artist and cover, and the time left. It needs the Discord app on this phone, signed in there. Songless sends Discord nothing while it's paused."),
            Switch(L.T("Show Songs on Discord"), Model.Discord.IsOn, Model.Discord.Turn), words.Pad(16, 14, 16, 14));
    }
}
