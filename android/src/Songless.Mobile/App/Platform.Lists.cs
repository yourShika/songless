namespace Songless.Mobile.App;

public partial class Platform
{
    /// <summary>Whether something may be loaded now that nobody asked for: online, and not on a connection that costs.</summary>
    public virtual bool MayLoadByItself => IsOnline;

    /// <summary>A photo the listener picks: its bytes, or null.</summary>
    public virtual async Task<byte[]?> PickPhotoAsync()
    {
        if (await PickFileAsync(false, "image/*") is not [var path, ..]) return null;
        try { return await File.ReadAllBytesAsync(path); }
        finally { ForgetPicked(); }
    }
}
