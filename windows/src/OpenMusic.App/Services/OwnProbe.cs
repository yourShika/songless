using System.Runtime.InteropServices;
using Windows.Media.Core;
using Windows.Storage.Streams;

namespace OpenMusic.App.Services;

/// <summary>Whether this PC can play a file: a second of its sound is decoded, without a player and without a sound. Media
/// Foundation's source reader opens a file the way playback does and takes some 20 ms; <see cref="FlowDecoder"/>'s
/// transcoder takes ten times that.</summary>
internal static partial class OwnProbe
{
    private const uint FirstAudio = 0xFFFFFFFD, AllStreams = 0xFFFFFFFE;
    private const uint EndOfStream = 2, HasError = 1;
    /// <summary>In 100 ns.</summary>
    private const long Second = 10_000_000;

    private static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
        Audio = new("73647561-0000-0010-8000-00aa00389b71"), Float = new("00000003-0000-0010-8000-00aa00389b71");

    [LibraryImport("mfplat.dll")] private static partial int MFStartup(uint version, uint flags);
    [LibraryImport("mfplat.dll")] private static partial int MFCreateMediaType(out nint type);
    [LibraryImport("mfplat.dll")] private static partial int MFCreateMFByteStreamOnStreamEx(nint stream, out nint bytes);
    [LibraryImport("mfreadwrite.dll")] private static partial int MFCreateSourceReaderFromByteStream(nint bytes, nint attributes, out nint reader);

    private static readonly Lazy<bool> Started = new(() => MFStartup(0x20070, 0) >= 0);

    /// <summary>Longer than any file takes, also on a slow drive: it has been read just before.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    /// <summary>Blocks until it is known, <see cref="Limit"/> at most: Media Foundation never comes back from some files (a tiny MP3 with
    /// an empty artist field), and it can't be stopped from outside.</summary>
    public static bool Plays(OwnAudio file, CancellationToken ct)
    {
        // The pool's thread: a new one for each file would take longer than the file does.
        var plays = Task.Run(() => OwnFiles.Lowered(() => PlaysAsync(file, ct).GetAwaiter().GetResult()), CancellationToken.None);
        try
        {
            if (plays.Wait((int)Limit.TotalMilliseconds, ct)) return plays.Result;
            Log.Info($"own files: a file ({file.ContentType}) gives no answer, it is left out");
        }
        catch (AggregateException e)
        {
            throw e.InnerException!;
        }
        finally
        {
            // The thread that hangs lets go of the file and ends with the next thing it asks for.
            if (!plays.IsCompleted) file.Break();
            _ = plays.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }
        return false;
    }

    private static Task<bool> PlaysAsync(OwnAudio file, CancellationToken ct) =>
        // Windows reads Ogg with an extension from the Store, which only its players find.
        file.ContentType == "audio/ogg" ? OpensAsync(file, ct) : Task.FromResult(Decodes(file, ct));

    private static async Task<bool> OpensAsync(OwnAudio file, CancellationToken ct)
    {
        using var source = MediaSource.CreateFromStream(file, file.ContentType);
        try
        {
            await source.OpenAsync().AsTask(ct);
            return source.State == MediaSourceState.Opened;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return false;
        }
    }

    private static unsafe bool Decodes(IRandomAccessStream file, CancellationToken ct)
    {
        if (!Started.Value) return false;
        nint stream = 0, bytes = 0, reader = 0, type = 0;
        try
        {
            stream = WinRT.MarshalInterface<IRandomAccessStream>.FromManaged(file);
            if (MFCreateMFByteStreamOnStreamEx(stream, out bytes) < 0 || MFCreateSourceReaderFromByteStream(bytes, 0, out reader) < 0) return false;
            // A cover may come as a video stream.
            if (Select(reader, AllStreams, 0) < 0 || Select(reader, FirstAudio, 1) < 0 || MFCreateMediaType(out type) < 0) return false;
            // Asking for samples brings the decoder; without one for the format this fails.
            if (Set(type, MajorType, Audio) < 0 || Set(type, Subtype, Float) < 0
                || ((delegate* unmanaged<nint, uint, nint, nint, int>)Method(reader, 7))(reader, FirstAudio, 0, type) < 0) return false;
            for (var heard = false; ;)
            {
                ct.ThrowIfCancellationRequested();
                uint flags;
                long time;
                nint sample = 0;
                if (((delegate* unmanaged<nint, uint, uint, uint*, uint*, long*, nint*, int>)Method(reader, 9))(reader, FirstAudio, 0, null, &flags, &time, &sample) < 0
                    || (flags & HasError) != 0) return false;
                heard |= sample != 0;
                Release(sample);
                if (time >= Second || (flags & EndOfStream) != 0) return heard;
            }
        }
        finally
        {
            Release(type);
            Release(reader);
            Release(bytes);
            Release(stream);
        }
    }

    // COM by hand: these few calls don't make an interface each worth it.

    private static unsafe nint Method(nint it, int slot) => (*(nint**)it)[slot];

    private static unsafe int Select(nint reader, uint stream, int on) => ((delegate* unmanaged<nint, uint, int, int>)Method(reader, 4))(reader, stream, on);

    private static unsafe int Set(nint type, Guid key, Guid value) => ((delegate* unmanaged<nint, Guid*, Guid*, int>)Method(type, 24))(type, &key, &value);

    private static void Release(nint it)
    {
        if (it != 0) Marshal.Release(it);
    }
}
