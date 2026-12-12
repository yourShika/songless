using System.Runtime.InteropServices.WindowsRuntime;
using OpenMusic.Core.Library;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics.Imaging;

namespace OpenMusic.App.Services;

// win-n-data: a Songless playlist's details (iOS MixViews.swift MixDetailsSheet): its name, a description and a cover
// photo, and Pin to Top / Unpin. All of it goes to the other devices with the playlist.
public static partial class MediaMenus
{
    public const string EditDetailsGlyph = "", PinGlyph = "", UnpinGlyph = "";

    private static void AddMixDetailsItems(MenuFlyout menu, Mix mix)
    {
        menu.Items.Add(Item(T("Edit Details…"), EditDetailsGlyph, "MenuEditMixDetails", () => _ = EditMixDetailsAsync(mix)));
        menu.Items.Add(mix.Pinned is null
            ? Item(T("Pin to Top"), PinGlyph, "MenuPinMix", () => S.Mixes.SetPinned(mix.Id, true))
            : Item(T("Unpin"), UnpinGlyph, "MenuUnpinMix", () => S.Mixes.SetPinned(mix.Id, false)));
        AddToolItems(menu, mix);
        AddPlaceItems(menu, ListedPlaylist.Of(mix)); // Move Up / Move Down among the pins, Move to Folder
        AddEarlierVersions(menu, mix);
    }

    /// <summary>Restore Earlier Version ›: versions that another device's change, a merge or a backup replaced in the last
    /// 30 days, by when. Nothing when there are none.</summary>
    private static void AddEarlierVersions(MenuFlyout menu, Mix mix)
    {
        var versions = S.Mixes.Versions(mix.Id);
        if (versions.Count == 0) return;
        var earlier = new MenuFlyoutSubItem { Text = T("Restore Earlier Version"), Icon = new FontIcon { Glyph = "\uE81C" } };
        AutomationProperties.SetAutomationId(earlier, "MenuEarlierVersions");
        foreach (var entry in versions)
        {
            var when = entry.At.ToLocalTime();
            var item = new MenuFlyoutItem
            {
                Text = $"{when.ToString("M", System.Globalization.CultureInfo.CurrentCulture)}, {when.ToString("t", System.Globalization.CultureInfo.CurrentCulture)} · {entry.Mix.Title} · {Pages.PageParts.Songs(entry.Mix.Tracks.Count)}",
            };
            item.Click += (_, _) =>
            {
                S.Mixes.RestoreVersion(entry);
                Shell.ShowNotice(Strings.F("Restored an earlier version of “{0}”", entry.Mix.Title), InfoBarSeverity.Success);
            };
            earlier.Items.Add(item);
        }
        menu.Items.Add(earlier);
    }

    /// <summary>Edit Details: the cover (a photo, or the songs' covers), the name and a description.</summary>
    public static async Task EditMixDetailsAsync(Mix mix)
    {
        // null: unchanged; empty: back to the songs' covers; else the new photo.
        byte[]? cover = null;
        var name = new TextBox { Header = T("Name"), Text = mix.Title, PlaceholderText = T("Playlist Name") };
        AutomationProperties.SetAutomationId(name, "MixDetailsName");
        var about = new TextBox
        {
            Header = T("Description"), Text = mix.About ?? "", PlaceholderText = T("What's it for? (Optional)"),
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 76, MaxHeight = 160,
        };
        AutomationProperties.SetAutomationId(about, "MixDetailsAbout");
        var preview = new Border { Width = 160, Height = 160, CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Center };
        var busy = new ProgressRing { IsActive = false, Width = 32, Height = 32 };
        var choose = new Button { Content = T("Choose Photo") };
        AutomationProperties.SetAutomationId(choose, "MixDetailsChoosePhoto");
        var remove = new Button { Content = T("Remove Photo") };
        AutomationProperties.SetAutomationId(remove, "MixDetailsRemovePhoto");
        Mix Shown() => cover is null ? mix : mix with { Cover = cover.Length == 0 ? null : cover };
        void ShowCover()
        {
            var shown = Shown();
            preview.Child = new Grid { Children = { Pages.PageParts.MixCover(shown, 160), busy } };
            remove.Visibility = shown.Cover is { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        }
        ShowCover();
        var photoButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Children = { choose, remove } };
        var content = new StackPanel { Spacing = 14, Width = 380, Children = { preview, photoButtons, name, about } };
        var dialog = new ContentDialog
        {
            Title = T("Edit Details"), Content = content,
            PrimaryButtonText = T("Save"), CloseButtonText = T("Cancel"), DefaultButton = ContentDialogButton.Primary,
        };
        void Validate() => dialog.IsPrimaryButtonEnabled = name.Text.Trim().Length > 0 && !busy.IsActive;
        name.TextChanged += (_, _) => Validate();
        remove.Click += (_, _) =>
        {
            cover = [];
            ShowCover();
        };
        choose.Click += async (_, _) =>
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.PicturesLibrary, ViewMode = Windows.Storage.Pickers.PickerViewMode.Thumbnail };
            foreach (var type in new[] { ".jpg", ".jpeg", ".png", ".heic", ".webp", ".bmp", ".gif" }) picker.FileTypeFilter.Add(type);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.MainWindow!.Hwnd);
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            busy.IsActive = true;
            Validate();
            try
            {
                using var stream = await file.OpenReadAsync();
                if (await SquareJpegAsync(stream) is { } jpeg) cover = jpeg;
                else Shell.ShowNotice(T("Couldn't read that photo."), InfoBarSeverity.Warning);
            }
            catch (Exception e)
            {
                Log.Info($"edit details: can't read {file.Name}: {e.Message}");
                Shell.ShowNotice(T("Couldn't read that photo."), InfoBarSeverity.Warning);
            }
            busy.IsActive = false;
            ShowCover();
            Validate();
        };
        name.Loaded += (_, _) => name.Focus(FocusState.Programmatic);
        if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return;
        S.Mixes.Edit(mix.Id, name.Text, about.Text, cover);
    }

    /// <summary>The middle square of a photo at up to 600 px, as JPEG (as the iPhone makes it): small enough to go to the
    /// other devices with the playlist.</summary>
    public static async Task<byte[]?> SquareJpegAsync(Windows.Storage.Streams.IRandomAccessStream input)
    {
        var decoder = await BitmapDecoder.CreateAsync(input);
        // Phones store photos sideways with an orientation tag; the square comes out upright.
        double width = decoder.OrientedPixelWidth, height = decoder.OrientedPixelHeight;
        var side = Math.Min(width, height);
        if (side < 1) return null;
        var target = (uint)Math.Min(600, side);
        var scale = target / side;
        var transform = new BitmapTransform
        {
            InterpolationMode = BitmapInterpolationMode.Fant,
            ScaledWidth = (uint)Math.Max(target, Math.Round(decoder.PixelWidth * scale)),
            ScaledHeight = (uint)Math.Max(target, Math.Round(decoder.PixelHeight * scale)),
        };
        var orientedWidth = (uint)Math.Max(target, Math.Round(width * scale));
        var orientedHeight = (uint)Math.Max(target, Math.Round(height * scale));
        transform.Bounds = new BitmapBounds { X = (orientedWidth - target) / 2, Y = (orientedHeight - target) / 2, Width = target, Height = target };
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform,
            ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
        using var output = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var options = new BitmapPropertySet { ["ImageQuality"] = new BitmapTypedValue(0.82, Windows.Foundation.PropertyType.Single) };
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, options);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, target, target, 96, 96, pixels.DetachPixelData());
        await encoder.FlushAsync();
        var bytes = new byte[output.Size];
        output.Seek(0);
        await output.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, Windows.Storage.Streams.InputStreamOptions.None);
        return bytes;
    }
}
