namespace Songless.Mobile.App;

public partial class Platform
{
    /// <summary>Mobile data, or a Wi-Fi the listener told Android to be careful with.</summary>
    public virtual bool IsMetered => false;
    /// <summary>Battery Saver is on.</summary>
    public virtual bool SavesEnergy => false;
    /// <summary>The app is on screen.</summary>
    public virtual bool IsInForeground => true;
    /// <summary>Calls on the UI thread when the connection or Battery Saver changed.</summary>
    public virtual void WatchConditions(Action changed) { }

    /// <summary>Whether Songless may show notifications; Android asks the listener the first time.</summary>
    public virtual Task<bool> AllowNoticesAsync() => Task.FromResult(true);
    /// <summary>A notification that opens one of the app's pages (<see cref="AppModel.OpenFrom"/>).</summary>
    public virtual void Tell(string title, string text, string opens) { }
}
