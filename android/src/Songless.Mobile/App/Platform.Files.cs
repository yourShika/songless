using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace Songless.Mobile.App;

public partial class Platform
{
    /// <summary>The phone's own file picker. What was chosen comes back as copies in the cache folder, under their own
    /// names; empty when nothing was. The copies are the caller's to delete.</summary>
    /// <param name="types">MIME types, such as "application/json".</param>
    public virtual async Task<IReadOnlyList<string>> PickFileAsync(bool several, params string[] types)
    {
        if (TopLevel.GetTopLevel(Shell.Current)?.StorageProvider is not { CanOpen: true } storage) return [];
        var chosen = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = several, FileTypeFilter = [new FilePickerFileType("Songless") { MimeTypes = types }] });
        var paths = new List<string>();
        var folder = Path.Combine(CacheDirectory, "picked", Guid.NewGuid().ToString("N"));
        foreach (var file in chosen)
        {
            using (file)
            {
                // Each in a folder of its own: two may have the same name.
                var path = Path.Combine(folder, paths.Count.ToString(), string.Concat(file.Name.Split(Path.GetInvalidFileNameChars())));
                await using var from = await file.OpenReadAsync();
                await Task.Run(async () =>
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    await using var to = File.Create(path);
                    await from.CopyToAsync(to);
                });
                paths.Add(path);
            }
        }
        return paths;
    }

    /// <summary>Throws away what <see cref="PickFileAsync"/> copied.</summary>
    public void ForgetPicked()
    {
        try { Directory.Delete(Path.Combine(CacheDirectory, "picked"), recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The folder a file must lie in to be shared.</summary>
    public string ShareDirectory => Path.Combine(CacheDirectory, "shared");

    /// <summary>Opens the phone's share sheet with a file from <see cref="ShareDirectory"/>.</summary>
    public virtual void ShareFile(string path, string title, string type) { }
}
