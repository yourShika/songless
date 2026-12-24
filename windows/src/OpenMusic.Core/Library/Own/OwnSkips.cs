namespace OpenMusic.Core.Library;

/// <summary>Songs of the listener's in the queue that will be skipped (<see cref="PlayerController.IsPassedOver"/>), because the
/// file is gone or broken and has no match. Once the file is there again (a card, a drive, a folder that was moved) or a match
/// was found, the song is tried again before its turn. Swift: <c>AppModel.lookAtOwnSkips</c>.</summary>
/// <param name="isHere">The song plays from its file.</param>
/// <param name="matchOf">What plays for it otherwise.</param>
public sealed class OwnSkips
{
    private readonly PlayerController _player;
    private readonly Func<Track, bool> _isHere;
    private readonly Func<Track, Track?> _matchOf;
    private readonly Dictionary<Guid, (bool IsHere, string? Match)> _skipped = [];

    public OwnSkips(PlayerController player, Func<Track, bool> isHere, Func<Track, Track?> matchOf)
    {
        (_player, _isHere, _matchOf) = (player, isHere, matchOf);
        player.PassedOver += (uid, song) =>
        {
            if (song.IsOwn) _skipped[uid] = StateOf(song);
        };
    }

    /// <summary>Files or matches changed.</summary>
    public void LookAgain()
    {
        foreach (var (uid, was) in _skipped.ToList())
        {
            if (!_player.IsPassedOver(uid) || _player.Queue.FirstOrDefault(e => e.Uid == uid) is not { } entry)
            {
                _skipped.Remove(uid);
                continue;
            }
            var song = entry.PlaysFor ?? entry.Track;
            var now = StateOf(song);
            _skipped[uid] = now;
            // Only for something new to play: a broken file is told once, not with every change.
            if (now.IsHere && !was.IsHere || now.Match is not null && now.Match != was.Match) _player.ChooseCopy(null, song);
        }
    }

    private (bool IsHere, string? Match) StateOf(Track song) => (_isHere(song), _matchOf(song)?.Id);
}
