namespace OpenMusic.Core.Support;

/// <summary>What a click on the song notification asks for: the notification itself brings the window up, its buttons
/// act without it.</summary>
public enum NotificationAction
{
    Open,
    Like,
    Next,
}

public static class NotificationActions
{
    public const string Key = "action";
    public const string SongKey = "song";

    public static string Name(NotificationAction action) => action.ToString().ToLowerInvariant();

    /// <summary>The click's arguments as Windows hands them back; anything unknown opens the window, as the notification
    /// always did.</summary>
    public static (NotificationAction Action, string? Song) Read(IEnumerable<KeyValuePair<string, string>>? arguments)
    {
        var action = NotificationAction.Open;
        string? song = null;
        foreach (var (key, value) in arguments ?? [])
        {
            if (key == Key) action = value switch { "like" => NotificationAction.Like, "next" => NotificationAction.Next, _ => NotificationAction.Open };
            else if (key == SongKey) song = value;
        }
        return (action, song);
    }
}
