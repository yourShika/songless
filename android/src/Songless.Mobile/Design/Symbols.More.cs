namespace Songless.Mobile.Design;

public static partial class Symbols
{
    /// <summary>An icon's outline as SVG path data in a 256 x 256 box, for pictures drawn outside the app's window.</summary>
    public static string? PathData(string name) => Data.GetValueOrDefault(name);
}
