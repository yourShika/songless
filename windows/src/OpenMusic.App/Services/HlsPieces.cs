using System.Runtime.InteropServices.WindowsRuntime;
using OpenMusic.Providers.YouTube.Playback;
using Windows.Media.Streaming.Adaptive;

namespace OpenMusic.App.Services;

/// <summary>Loads an HLS stream's pieces here. YouTube's are bare AAC sent without a type, which Media Foundation turns
/// down one after the other without ever failing (the song never starts); told the type, it plays them.</summary>
internal static class HlsPieces
{
    public static void Give(AdaptiveMediaSource source, IReadOnlyDictionary<string, string> headers) =>
        source.DownloadRequested += async (_, e) =>
        {
            if (e.ResourceType != AdaptiveMediaSourceResourceType.MediaSegment || e.ResourceByteRangeOffset is not null) return;
            var deferral = e.GetDeferral();
            try
            {
                var piece = await HttpRangeStream.FetchAsync(e.ResourceUri, headers, CancellationToken.None).ConfigureAwait(false);
                if (PackedAac.Is(piece)) e.Result.ContentType = PackedAac.MimeType;
                e.Result.Buffer = piece.AsBuffer();
            }
            catch (Exception x)
            {
                // Media Foundation then asks for it itself.
                Log.Info($"engine: couldn't load a piece of the stream ({x.GetType().Name}: {x.Message})");
            }
            finally
            {
                deferral.Complete();
            }
        };
}
