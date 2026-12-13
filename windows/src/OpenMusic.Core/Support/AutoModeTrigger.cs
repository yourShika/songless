namespace OpenMusic.Core.Support;

// Port of Sources/SonglessLogic/AutoModeTrigger.swift.

/// <summary>When Auto Mode opens and closes by itself: the chosen car or speaker connects, or goes. A phone never lets an
/// app come to the front on its own, so with Songless in the background it opens the next time Songless is in front, as long
/// as the car is still connected.</summary>
public sealed class AutoModeTrigger
{
    /// <param name="Opens">Open when a chosen output connects.</param>
    /// <param name="Resumes">Go on playing then.</param>
    /// <param name="Closes">Close again when it goes.</param>
    public readonly record struct Rules(bool Opens, bool Resumes, bool Closes);

    public enum Act { Open, Resume, Close }

    /// <summary>A phone call switches a car from music to hands-free and back, which looks like going and coming.</summary>
    public static readonly TimeSpan Flicker = TimeSpan.FromSeconds(15);
    /// <summary>The automation's link and the sound of the same connection come this close together.</summary>
    private static readonly TimeSpan LinkReach = TimeSpan.FromSeconds(30);

    private bool _connected, _started;
    private DateTimeOffset? _leftAt;
    /// <summary>Connected, but Songless wasn't in front yet.</summary>
    private bool _owed, _resumeOwed;
    /// <summary>Auto Mode came up by itself, so it may go by itself.</summary>
    private bool _openedItself;
    /// <summary>songless://auto came before the car did.</summary>
    private DateTimeOffset? _linkedAt;

    /// <summary>Call with every change of the output, and when Songless comes to the front or goes.</summary>
    /// <param name="busy">Something is open that Auto Mode must not push away (signing in, the first run).</param>
    public IReadOnlyList<Act> Update(bool connected, bool inFront, Rules rules, DateTimeOffset at, bool busy = false)
    {
        var acts = new List<Act>();
        if (connected != _connected)
        {
            _connected = connected;
            if (connected)
            {
                var wasFlicker = _leftAt is { } left && at - left < Flicker;
                _leftAt = null;
                if (_linkedAt is { } linked && at - linked < LinkReach) _openedItself = true;
                _linkedAt = null;
                if (!wasFlicker)
                {
                    _owed = true;
                    // Connected while Songless runs in the background: the music can start at once. Found connected as
                    // Songless starts: only when it is really opened, not when something else woke it.
                    var now = rules.Resumes && _started && !inFront;
                    if (now) acts.Add(Act.Resume);
                    _resumeOwed = rules.Resumes && !now;
                }
            }
            else
            {
                _leftAt = at;
                _owed = _resumeOwed = false;
            }
        }
        if (!_connected && _openedItself && _leftAt is { } gone && at - gone >= Flicker)
        {
            _openedItself = false;
            _leftAt = null;
            if (rules.Closes) acts.Add(Act.Close);
        }
        if (_owed && inFront && !busy)
        {
            _owed = false;
            if (_resumeOwed && rules.Resumes) acts.Add(Act.Resume);
            _resumeOwed = false;
            if (rules.Opens)
            {
                acts.Add(Act.Open);
                _openedItself = true;
            }
        }
        _started = true;
        return acts;
    }

    /// <summary>Opened or closed by hand: it doesn't close by itself then, and doesn't come back before the next
    /// connection.</summary>
    public void ChangedByHand()
    {
        _owed = _openedItself = false;
        _linkedAt = null;
    }

    /// <summary>Opened by songless://auto, which is how an automation opens it for the car: the same as opening by itself when
    /// a chosen output is connected (or connects right after), otherwise as by hand.</summary>
    public IReadOnlyList<Act> OpenedByLink(Rules rules, DateTimeOffset at)
    {
        if (!_connected)
        {
            ChangedByHand();
            _linkedAt = at;
            return [];
        }
        var resumes = _owed && _resumeOwed && rules.Resumes;
        _owed = _resumeOwed = false;
        _openedItself = true;
        return resumes ? [Act.Resume] : [];
    }

    /// <summary>The same for a device however it is connected: a car's music and hands-free outputs share one address
    /// ("AA:BB:CC:DD:EE:FF-tacl", "…-tsco"), and the car's own screen is one choice whatever the car.</summary>
    public static string Key(string uid, bool isCarScreen)
    {
        if (isCarScreen) return "carplay";
        var address = uid.Length >= 17 ? uid[..17] : uid;
        var parts = address.Split(':');
        return parts.Length == 6 && parts.All(p => p.Length == 2 && p.All(char.IsAsciiHexDigit)) ? address.ToUpperInvariant() : uid;
    }
}

/// <summary>The wide button under Auto Mode's controls, by the names of the settings.</summary>
public static class AutoModeButton
{
    public const string Downloads = "downloads", Liked = "liked", Radio = "radio", None = "none";
    public static readonly IReadOnlyList<string> All = [Downloads, Liked, Radio, None];
    public static string Valid(string? name) => name is not null && All.Contains(name) ? name : Downloads;
}
