using OpenMusic.Core;
using Songless.Devices;

namespace Songless.Mobile.Pages;

public sealed partial class PlaylistPage
{
    private DownloadRow? _downloads;

    /// <summary>Loads the pages left, for Download and Keep Downloaded, and returns every song.</summary>
    private async Task<IReadOnlyList<Track>> LoadAllAsync()
    {
        while (_loading) await Task.Delay(100);
        if (Model.Provider(playlist.Provider) is not { } provider) return [.. _tracks];
        _loading = true;
        try
        {
            while (_next is { } next)
            {
                var page = await provider.KeptTracksAsync(next);
                _next = page.Continuation == next ? null : page.Continuation;
                _tracks.AddRange(page.Items);
                if (_list is not null) _list.Count = _tracks.Count;
            }
        }
        finally { _loading = false; }
        return [.. _tracks];
    }
}
