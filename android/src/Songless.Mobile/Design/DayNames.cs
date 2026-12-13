namespace Songless.Mobile.Design;

/// <summary>Days as they are written in the app's language.</summary>
public static class DayNames
{
    /// <summary>"Nov 30", "30. Nov.", "30 lis".</summary>
    public static string Short(DateTime date) => date.ToString(L.Current switch { "de" => "d. MMM", "pl" => "d MMM", _ => "MMM d" }, L.Culture);

    /// <summary>"Mar 4, 2015", "4. Mär. 2015".</summary>
    public static string Dated(DateTime date) => date.ToString(L.Current switch { "de" => "d. MMM yyyy", "pl" => "d MMM yyyy", _ => "MMM d, yyyy" }, L.Culture);

    /// <summary>"November 14", "14. November".</summary>
    public static string Long(DateTime date) => date.ToString(L.Current switch { "de" => "d. MMMM", "pl" => "d MMMM", _ => "MMMM d" }, L.Culture);

    /// <summary>"9 PM", "21 Uhr", "21:00".</summary>
    public static string Hour(int hour) => L.Current switch { "de" => $"{hour} Uhr", "pl" => $"{hour}:00", _ => new DateTime(2026, 1, 1, hour, 0, 0).ToString("h tt", L.Culture) };

    /// <summary>A name that starts a line.</summary>
    public static string Capital(string text) => text.Length == 0 ? text : char.ToUpper(text[0], L.Culture) + text[1..];
}
