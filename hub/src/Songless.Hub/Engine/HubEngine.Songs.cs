using Songless.Hub.Protocol;
using Songless.Hub.Storage;

namespace Songless.Hub.Engine;

/// <summary>Song files from device to device (PROTOCOL.md section 7d): asks go to the device that has the song, its parts
/// back to the one that asked. The hub keeps nothing of them.</summary>
internal sealed partial class HubEngine
{
    /// <summary>Asks a device may have open: two downloads at a time need two.</summary>
    private const int MaxOpenAsks = 4;

    private sealed record OpenAsk(string AskId, HubSession Asker, string? RequestId, string Target, long ExpiresAt);

    private readonly Dictionary<string, OpenAsk> _asks = new(StringComparer.Ordinal);

    private void SongAskLocked(HubSession session, Envelope envelope)
    {
        var data = envelope.DataAs<SongAskData>() ?? throw Validation.Bad("song.ask needs data");
        if (string.IsNullOrEmpty(data.Song) || data.Song.Length > LibraryStore.MaxIdLength || data.Song.Any(char.IsControl)) throw Validation.Bad("song is missing or too long");
        if (data.Formats is null or { Count: 0 or > 16 } || data.Formats.Any(f => f is not { Length: > 0 and <= 8 })) throw Validation.Bad("formats must name 1–16 file extensions");
        if (data.Offset is < 0 or >= SongFiles.MaxBytes) throw Validation.Bad("offset is out of range");
        if (data.Hash is { Length: > 64 }) throw Validation.Bad("hash is too long");
        CheckTargetLocked(session.DeviceId!, data.Target);
        var target = _online[data.Target];
        // Songs stay at home, also when the device itself may be controlled from outside.
        if (target.Door == HubDoor.Internet) throw new HubRequestException(ErrorCodes.TargetOffline, $"{Name(data.Target)} isn't at home");
        if (target.Commands?.Contains(SongFiles.Gives) != true)
            throw new HubRequestException(ErrorCodes.CommandFailed, $"{Name(data.Target)} gives no songs", SongFileReasons.Off);
        if (_asks.Values.Count(a => a.Asker == session) >= MaxOpenAsks)
            throw new HubRequestException(ErrorCodes.CommandFailed, "too many parts asked for at once", SongFileReasons.Busy);
        var ask = new OpenAsk("s_" + NewId(12), session, envelope.Id, data.Target, Now + (long)_options.CommandTimeout.TotalMilliseconds);
        _asks[ask.AskId] = ask;
        SendLocked(target, Envelope.Create(MessageTypes.SongAsked, new SongAskedData
        {
            AskId = ask.AskId, From = session.DeviceId!, Song = data.Song, Formats = data.Formats, Offset = data.Offset, Hash = data.Hash, ExpiresAt = ask.ExpiresAt,
        }));
    }

    private void SongPartLocked(HubSession session, Envelope envelope)
    {
        var data = envelope.DataAs<SongPartData>() ?? throw Validation.Bad("song.part needs data");
        // One that came too late has nobody waiting any more.
        if (!_asks.TryGetValue(data.AskId ?? "", out var ask) || ask.Target != session.DeviceId) return;
        _asks.Remove(ask.AskId);
        if (data.Reason is { Length: > 0 } reason) FailLocked(ask, ErrorCodes.CommandFailed, "the song isn't given", reason.Length > Validation.MaxShortLength ? SongFileReasons.Failed : reason);
        else ReplyOkLocked(ask.Asker, ask.RequestId, data);
    }

    private void FailLocked(OpenAsk ask, string code, string message, string? reason = null) => SendErrorLocked(ask.Asker, ask.RequestId, code, message, reason);

    /// <summary>The device that should give the parts is gone.</summary>
    private void FailAsksForLocked(string target, string code, string message)
    {
        foreach (var ask in _asks.Values.Where(a => a.Target == target).ToList())
        {
            _asks.Remove(ask.AskId);
            FailLocked(ask, code, message);
        }
    }

    private void ExpireAsksLocked(long now)
    {
        foreach (var ask in _asks.Values.Where(a => a.ExpiresAt <= now || a.Asker.Closing).ToList())
        {
            _asks.Remove(ask.AskId);
            FailLocked(ask, ErrorCodes.Timeout, $"{Name(ask.Target)} didn't answer in time");
        }
    }
}
