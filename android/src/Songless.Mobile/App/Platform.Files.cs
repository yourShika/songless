namespace Songless.Mobile.App;

/// <summary>A file the listener picked, or one another app handed over. It is read when someone asks for it.</summary>
/// <param name="Name">As the phone shows it, with its ending.</param>
/// <param name="ReadAsync">The whole file; throws when it is larger than allowed or can't be read.</param>
public sealed record PickedFile(string Name, Func<long, Task<byte[]>> ReadAsync);

/// <summary>Android's own document picker, photo picker and share sheet. No permission is needed: the listener points at
/// the one file.</summary>
public partial class Platform
{
    /// <summary>Opens the document picker. Null when nothing was picked.</summary>
    /// <param name="types">The kinds of files offered, as MIME types; none: all.</param>
    public virtual Task<PickedFile?> PickFileAsync(params string[] types) => Task.FromResult<PickedFile?>(null);

    /// <summary>Asks where a file is to be saved and writes it there. False when the listener went back; throws when it
    /// couldn't be written.</summary>
    public virtual Task<bool> SaveFileAsync(string name, string type, byte[] data) => Task.FromResult(false);

    /// <summary>Hands a file to another app over the share sheet.</summary>
    /// <param name="text">What is sent along, for apps that show it beside the file.</param>
    public virtual void ShareFile(string name, string type, byte[] data, string? text = null) { }

    /// <summary>Opens the photo picker: the photo's bytes, or null.</summary>
    public virtual Task<byte[]?> PickPhotoAsync() => Task.FromResult<byte[]?>(null);
}
