using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using OpenMusic.Core.Library;
using SkiaSharp;

namespace Songless.Mobile.Lists;

/// <summary>Edit Details: the playlist's name, its description and its cover (a photo, or the songs' covers).</summary>
public sealed class MixDetailsSheet(Mix mix) : FormSheet
{
    private string _name = mix.Title, _about = mix.About ?? "";
    private byte[]? _cover = mix.Cover;
    private bool _loading;

    protected override string Title => L.T("Edit Details");
    protected override string DoneText => L.T("Save");

    private void Check() => CanDone = !_loading && !string.IsNullOrWhiteSpace(_name);

    protected override void Fill(Stack into)
    {
        var picture = Ui.Layers(Pages.MixPage.Cover(mix with { Cover = _cover }, 12), _loading ? new Spinner { Width = 28, Height = 28 }.Center() : null).Frame(160, 160).Center();
        var buttons = Ui.Row(22, Parts.TextButton(L.T("Choose Photo"), Choose));
        if (_cover is not null) buttons.Children.Add(Parts.TextButton(L.T("Remove Photo"), () => { _cover = null; Write(); }, Design.Look.Red));
        into.Children.Add(Ui.Column(12, picture, buttons.Center()).Pad(0, 6, 0, 24));
        Forms.Section(into, L.T("Name"), null, Forms.Line(L.T("Playlist Name"), _name, text => { _name = text; Check(); }, isName: true));
        var about = new TextArea(L.T("What's it for? (Optional)")) { Text = _about, MinHeight = 96, MaxHeight = 200 };
        about.TextChanged += (_, _) => _about = about.Text ?? "";
        Forms.Section(into, L.T("Description"), null, about.Named(L.T("Description")));
    }

    private async void Choose()
    {
        try
        {
            if (await Platform.Current.PickPhotoAsync() is not { } photo) return;
            _loading = true;
            Check();
            Write();
            if (await Task.Run(() => SquareJpeg(photo)) is { } square) _cover = square;
            else Model.Show(L.T("This photo can't be read."), "exclamationmark.triangle.fill");
        }
        catch (Exception e) { Model.Report(e); }
        finally
        {
            if (_loading)
            {
                _loading = false;
                Check();
                Write();
            }
        }
    }

    protected override void Done()
    {
        Model.Mixes.Edit(mix.Id, _name, _about, _cover);
        Close();
    }

    /// <summary>The middle square of the photo at 600 px, as JPEG: small enough to go to the other devices.</summary>
    internal static byte[]? SquareJpeg(byte[] photo)
    {
        using var data = SKData.CreateCopy(photo);
        using var codec = SKCodec.Create(data);
        if (codec is null) return null;
        // Read at a smaller size where the format can: a camera's photo has 50 million pixels.
        var scale = Math.Clamp(600f / Math.Min(codec.Info.Width, codec.Info.Height), 0, 1);
        var size = codec.GetScaledDimensions(scale);
        using var image = new SKBitmap(new SKImageInfo(size.Width, size.Height, SKImageInfo.PlatformColorType, SKAlphaType.Premul));
        if (codec.GetPixels(image.Info, image.GetPixels()) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) return null;
        const int target = 600;
        using var square = new SKBitmap(target, target);
        using (var canvas = new SKCanvas(square))
        {
            canvas.Clear(SKColors.White);
            canvas.Translate(target / 2f, target / 2f);
            // Phones keep a photo as the sensor saw it and write beside it how it was held.
            var (turn, mirror) = codec.EncodedOrigin switch
            {
                SKEncodedOrigin.TopRight => (0, true), SKEncodedOrigin.BottomRight => (180, false), SKEncodedOrigin.BottomLeft => (180, true),
                SKEncodedOrigin.LeftTop => (270, true), SKEncodedOrigin.RightTop => (90, false), SKEncodedOrigin.RightBottom => (90, true), SKEncodedOrigin.LeftBottom => (270, false),
                _ => (0, false),
            };
            if (mirror) canvas.Scale(-1, 1);
            canvas.RotateDegrees(mirror ? -turn : turn);
            var fill = (float)target / Math.Min(image.Width, image.Height);
            var (w, h) = (image.Width * fill, image.Height * fill);
            using var paint = new SKPaint { IsAntialias = true };
            using var still = SKImage.FromBitmap(image);
            canvas.DrawImage(still, new SKRect(-w / 2, -h / 2, w / 2, h / 2), new SKSamplingOptions(SKCubicResampler.Mitchell), paint);
        }
        using var made = SKImage.FromBitmap(square);
        using var jpeg = made.Encode(SKEncodedImageFormat.Jpeg, 80);
        return jpeg?.ToArray();
    }
}
