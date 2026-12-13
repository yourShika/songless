namespace Songless.Mobile.App;

/// <summary>What downloads, smart downloads and backups need of the phone.</summary>
public partial class Platform
{
    /// <summary>The connection costs by the megabyte (mobile data, a hotspot).</summary>
    public virtual bool IsMetered => false;
    /// <summary>The connection came, went, or is another one now. UI thread.</summary>
    public event Action? NetworkChanged;
    protected void TellNetwork() => NetworkChanged?.Invoke();

    /// <summary>The battery from 0 to 1 (null when it can't be told), whether it charges, and Android's battery saver.</summary>
    public virtual (double? Level, bool Charging, bool Saving) Battery => (null, true, false);

    /// <summary>What is free where the app keeps its files. Null when it can't be told.</summary>
    public virtual long? FreeBytes
    {
        get
        {
            try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(DataDirectory))!).AvailableFreeSpace; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        }
    }

    /// <summary>Songs are downloading: the app is kept running in the background, with this line in a notification. Null ends
    /// it.</summary>
    public virtual void KeepDownloading(string? line) { }
}
