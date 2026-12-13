using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace Songless.Mobile.App;

/// <summary>A folder the listener picked. Songless may use it after a restart too.</summary>
public interface IPickedFolder
{
    /// <summary>For <see cref="Platform.OpenFolderAsync"/>.</summary>
    string Key { get; }
    string Name { get; }
    Task<IReadOnlyList<string>> NamesAsync();
    /// <summary>Throws <see cref="DirectoryNotFoundException"/> when the folder is gone or closed to Songless. A file that
    /// couldn't be written to its end is taken away again. Returns the name it got.</summary>
    Task<string> WriteAsync(string name, byte[] data);
    Task DeleteAsync(string name);
}

public partial class Platform
{
    private static IStorageProvider? Storage => TopLevel.GetTopLevel(Shell.Current)?.StorageProvider;

    /// <summary>Asks where a file is to be saved, and saves it there. False when the listener went back.</summary>
    public virtual async Task<bool> SaveDocumentAsync(string name, string type, byte[] data)
    {
        if (Storage is not { CanSave: true } storage) return false;
        using var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions { SuggestedFileName = name, FileTypeChoices = [new FilePickerFileType("Songless") { MimeTypes = [type] }] });
        if (file is null) return false;
        await Task.Run(async () =>
        {
            await using var to = await file.OpenWriteAsync();
            await to.WriteAsync(data);
        });
        return true;
    }

    /// <summary>Asks for a folder. Null when the listener went back.</summary>
    public virtual async Task<IPickedFolder?> PickFolderAsync()
    {
        if (Storage is not { CanPickFolder: true } storage) return null;
        if ((await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions())).FirstOrDefault() is not { } folder) return null;
        return await folder.SaveBookmarkAsync() is { } key ? new PickedFolder(folder, key, NameOf(folder)) : null;
    }

    /// <summary>A folder picked before, by its <see cref="IPickedFolder.Key"/>.</summary>
    public virtual async Task<IPickedFolder?> OpenFolderAsync(string key) =>
        Storage is { } storage && await storage.OpenFolderBookmarkAsync(key) is { } folder ? new PickedFolder(folder, key, NameOf(folder)) : null;

    /// <summary>A picked folder as the phone's Files app calls it.</summary>
    protected virtual string NameOf(IStorageFolder folder) => folder.Name;

    /// <summary>Off the UI thread: a folder may be a cloud service's.</summary>
    private sealed class PickedFolder(IStorageFolder folder, string key, string name) : IPickedFolder
    {
        public string Key => key;
        public string Name => name;

        public Task<IReadOnlyList<string>> NamesAsync() => Task.Run(async () =>
        {
            var names = new List<string>();
            await foreach (var item in folder.GetItemsAsync())
                if (item is IStorageFile) names.Add(item.Name);
            return (IReadOnlyList<string>)names;
        });

        public Task<string> WriteAsync(string file, byte[] data) => Task.Run(async () =>
        {
            IStorageFile? made;
            try
            {
                made = await folder.CreateFileAsync(file);
            }
            // Android has many ways to say that a folder was deleted, moved or closed again; what helps is always the same.
            catch (Exception e) { throw new DirectoryNotFoundException(e.Message, e); }
            if (made is null) throw new DirectoryNotFoundException();
            try
            {
                await using (var to = await made.OpenWriteAsync()) await to.WriteAsync(data);
                return made.Name;
            }
            catch
            {
                try { await made.DeleteAsync(); } catch (Exception e) { Log.Error("half a file", e); }
                throw;
            }
        });

        public Task DeleteAsync(string file) => Task.Run(async () =>
        {
            await foreach (var item in folder.GetItemsAsync())
            {
                if (item is not IStorageFile || item.Name != file) continue;
                await item.DeleteAsync();
                return;
            }
        });
    }
}
