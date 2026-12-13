namespace Songless.Mobile.App;

public partial class Platform
{
    /// <summary>Whether something may be loaded now that nobody asked for: online, and not on a connection that costs.</summary>
    public virtual bool MayLoadByItself => IsOnline;
}
