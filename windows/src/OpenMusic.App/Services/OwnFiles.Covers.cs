using System.Collections.Concurrent;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace OpenMusic.App.Services;

/// <summary>The covers of the listener's files: drawn again as a JPEG of at most 1000 pixels into <c>own-covers</c>, one for all
/// songs with the same picture, so that nothing shows what is in a file as it stands there.</summary>
public sealed partial class OwnFiles
{
    private const int CoverSide = 1000;
    /// <summary>A small file can hold a picture of a size no PC has the memory for.</summary>
    private const long MaxPixels = 40_000_000;
    private const int MaxCoverFile = 12 * 1024 * 1024;
    private static readonly string[] CoverNames = ["cover", "folder", "front"];

    /// <summary>The cover's file name in <c>own-covers</c>; null when the picture can't be read.</summary>
    private string? Cover(byte[] picture, ConcurrentDictionary<string, string?> known)
    {
        var name = Convert.ToHexStringLower(SHA256.HashData(picture))[..40] + ".jpg";
        return known.GetOrAdd(name, _ =>
        {
            var file = Path.Combine(_covers, name);
            if (File.Exists(file)) return name;
            try
            {
                if (DrawAsync(picture).GetAwaiter().GetResult() is not { } jpeg) return null;
                Directory.CreateDirectory(_covers);
                // Two readers may draw the same one.
                var temp = $"{file}.{Environment.CurrentManagedThreadId}.tmp";
                File.WriteAllBytes(temp, jpeg);
                File.Move(temp, file, overwrite: true);
                return name;
            }
            catch (Exception e)
            {
                // The other reader was faster, and its picture is the same.
                if (File.Exists(file)) return name;
                Log.Info($"own files: a cover couldn't be read ({e.GetType().Name})");
                return null;
            }
        });
    }

    /// <summary>A picture in the song's folder, as other players look for it.</summary>
    private string? CoverBeside(string folder, ConcurrentDictionary<string, string?> known) => known.GetOrAdd("folder " + folder, _ =>
    {
        foreach (var file in CoverNames.SelectMany(n => new[] { $"{n}.jpg", $"{n}.png" }).Select(n => new FileInfo(Path.Combine(folder, n))))
        {
            try
            {
                if (file is { Exists: true, Length: > 0 and <= MaxCoverFile } && !IsCloud(file.Attributes) && Cover(File.ReadAllBytes(file.FullName), known) is { } cover) return cover;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Info($"own files: a cover couldn't be read ({e.GetType().Name})");
            }
        }
        return null;
    });

    private static async Task<byte[]?> DrawAsync(byte[] picture)
    {
        using var input = new InMemoryRandomAccessStream();
        await input.WriteAsync(picture.AsBuffer());
        input.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(input);
        if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0 || (long)decoder.PixelWidth * decoder.PixelHeight > MaxPixels) return null;
        var scale = Math.Min(1.0, (double)CoverSide / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        var transform = new BitmapTransform
        {
            InterpolationMode = BitmapInterpolationMode.Fant,
            ScaledWidth = (uint)Math.Max(1, Math.Round(decoder.PixelWidth * scale)), ScaledHeight = (uint)Math.Max(1, Math.Round(decoder.PixelHeight * scale)),
        };
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        var isTurned = decoder.OrientedPixelWidth != decoder.PixelWidth;
        var (width, height) = isTurned ? (transform.ScaledHeight, transform.ScaledWidth) : (transform.ScaledWidth, transform.ScaledHeight);
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output,
            new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(0.85, Windows.Foundation.PropertyType.Single) });
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, width, height, 96, 96, pixels.DetachPixelData());
        await encoder.FlushAsync();
        var bytes = new byte[output.Size];
        output.Seek(0);
        await output.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return bytes;
    }

    /// <summary>The picture behind an address of <see cref="OwnCover"/>: a file here, or an address on the web. Null: none.</summary>
    internal (string? File, Uri? Web)? PictureOf(Uri address) =>
        OwnCover.SongOf(address) is not { } id ? null
            : Library.Picture(OwnSong.IdPrefix + id) is { } picture ? (picture.File is { } name && Path.GetFileName(name) == name ? Path.Combine(_covers, name) : null, picture.Web)
            : _elsewhere.TryGetValue(id, out var web) ? (null, web) : null;

    /// <summary>The covers of songs whose files were never here, as another device or a playlist file knows them.</summary>
    private readonly Dictionary<string, Uri> _elsewhere = new(StringComparer.Ordinal);

    /// <summary>A song came into sight: its cover on the web, when nothing here knows a better one.</summary>
    private void NoteCover(Track track)
    {
        if (Library.Song(track.Id) is not null || _elsewhere.ContainsKey(track.ProviderID) || track.Artwork?.WebUrl(600) is not { } web) return;
        _elsewhere[track.ProviderID] = web;
        CoverChanged?.Invoke(track.ProviderID);
    }

    /// <summary>Covers no song has any more go.</summary>
    private async Task CleanCoversAsync()
    {
        // With a list that was read in part, a cover that seems unused may not be.
        if (Library.Problem is not null) return;
        var used = Library.All.Select(s => s.Cover).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        await Task.Run(() =>
        {
            try
            {
                if (!Directory.Exists(_covers)) return;
                foreach (var file in new DirectoryInfo(_covers).EnumerateFiles())
                    if (!used.Contains(file.Name)) file.Delete();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Info($"own files: old covers couldn't be deleted ({e.GetType().Name})");
            }
        });
    }
}
