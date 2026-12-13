using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.App;

/// <summary>Linked playlists as the listener meets them: what a look brought, and the end of a link (LinkViews.swift).</summary>
public sealed partial class AppModel
{
    /// <summary>A Songless playlist's page opened: a smart one fills itself, a linked one looks.</summary>
    public async void ListOpened(Guid id)
    {
        try
        {
            await ReadyAsync();
            await Smart.OpenedAsync(id);
            if (Mixes.Get(id) is { } mix && await Links.OpenedAsync(id) is { } outcome) Tell(outcome, mix, always: false);
        }
        catch (Exception e) { Log.Error("playlist opened", e); }
    }

    /// <summary>Looks now, and says what came of it.</summary>
    public async void CheckLink(Mix mix) => Tell(await Links.CheckAsync(mix.Id), mix, always: true);

    /// <param name="always">Also when nothing changed (the listener asked).</param>
    private void Tell(PlaylistLinks.Outcome outcome, Mix mix, bool always)
    {
        if (outcome.Error is { } error)
        {
            if (always) Show(error, "exclamationmark.triangle.fill");
            return;
        }
        var parts = new List<string>();
        if (outcome.Added > 0) parts.Add(L.F("%lld new songs came in", outcome.Added));
        if (outcome.Removed > 0) parts.Add(L.F("%lld songs were removed", outcome.Removed));
        if (parts.Count > 0) Show($"{mix.Title}: {string.Join(", ", parts)}", "link");
        else if (always) Show(L.F("Nothing new for “%@”", mix.Title), "link");
    }

    public void Unlink(Guid id)
    {
        if (Mixes.Get(id) is { } mix) Show(L.F("“%@” isn't linked anymore and keeps its songs.", mix.Title), "link", Links.Unlink(id));
    }
}
