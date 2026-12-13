using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Support;
using Songless.Mobile.Lists;

namespace Songless.Mobile.App;

/// <summary>Playlists from and into files, and files another app hands over
/// (PlaylistTransfer.swift, ServicePages.swift).</summary>
public sealed partial class AppModel
{
    /// <summary>The transitions a <c>.songless</c> file carries. Null: this Songless has none, so none are written and a
    /// received file's aren't offered.</summary>
    internal FlowSettings? SharedFlow => Flow;

    public void Export(ConvertSource source) => ShowSheet(new ExportSheet(source));
    public void Import() => ShowSheet(new ImportSheet());

    /// <summary>A song's or an album's pages on the other services.</summary>
    internal ServicePages ServicePages => field ??= new(this, _data);
    public void ShowLinks(MediaItem item) => ShowSheet(new ShareLinksSheet(item));

    /// <summary>A playlist file another app handed over: a Songless playlist is shown first, a list's songs are looked up.</summary>
    public async void OpenPlaylistFile(string path)
    {
        await ReadyAsync();
        var found = await PlaylistTransfer.ReadAsync(path);
        Platform.Current.ForgetPicked();
        if (found.Playlist is { } playlist) ShowSheet(new SongFileSheet(playlist));
        else if (found.List is { } list) ShowSheet(new ImportSheet(list));
        else Show(found.Problem, "exclamationmark.triangle.fill");
    }

    /// <summary>Adds a file's playlist. One that is already here is replaced only when the listener chose that (the version
    /// before stays in Earlier Versions); else it becomes a playlist of its own.</summary>
    internal Mix AddShared(SharedPlaylist file, byte[]? cover, bool transitions, bool replace)
    {
        var here = Mixes.Get(file.Id);
        var now = DateTimeOffset.UtcNow;
        var mix = new Mix
        {
            Id = here is null || replace ? file.Id : Guid.NewGuid(), Title = file.Title, About = file.About, Cover = cover, Tracks = file.Tracks,
            Created = replace && here is not null ? here.Created : now, Pinned = replace ? here?.Pinned : null, Updated = now,
        };
        Mixes.Restore([mix]);
        if (transitions && SharedFlow is { } flow)
        {
            foreach (var (pair, choice) in file.TransitionsBeside(flow.PairTransitions, replace)) flow.PairTransitions[pair] = choice;
            if (file.Flow) flow.SetFlow(true, mix.Context);
            else flow.Changed?.Invoke();
        }
        Show(L.F("Added “%@”", mix.Title), "checkmark");
        return mix;
    }

    /// <summary>A list somebody shared from a message or a note: its songs are looked up.</summary>
    public void ImportText(string text)
    {
        var sheet = new ImportSheet();
        sheet.Type(text);
        ShowSheet(sheet);
    }
}
