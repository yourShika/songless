using System.Globalization;

namespace OpenMusic.Core.Support;

/// <summary>A graphics card as Windows tells them apart: the ids in Settings › Display › Graphics.</summary>
public readonly record struct GraphicsCard(uint Vendor, uint Device, uint Subsystem)
{
    /// <summary>Windows' own renderer on the processor ("Microsoft Basic Render Driver").</summary>
    public static readonly GraphicsCard Processor = new(0x1414, 0x8C, 0);

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Vendor:X}&{Device:X}&{Subsystem:X}");

    public static GraphicsCard? Parse(string text)
    {
        var ids = text.Split('&');
        return ids.Length == 3 && Id(ids[0]) is { } vendor && Id(ids[1]) is { } device && Id(ids[2]) is { } subsystem
            ? new GraphicsCard(vendor, device, subsystem) : null;

        static uint? Id(string s) => uint.TryParse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var id) ? id : null;
    }
}

/// <summary>What draws an app, as Windows keeps it per program (HKCU\Software\Microsoft\DirectX\UserGpuPreferences, the
/// list behind Settings › Display › Graphics): "SpecificAdapter=10DE&amp;2184&amp;3FC81458;GpuPreference=1073741824;". Songless
/// reads and writes that entry instead of keeping a second one, so what was picked in Windows shows here and stays.
/// It counts from the next start.</summary>
public static class GraphicsPreference
{
    public const string Key = @"Software\Microsoft\DirectX\UserGpuPreferences";
    /// <summary>GpuPreference for "this card".</summary>
    private const string Specific = "1073741824";

    /// <summary>The picks: "" Windows decides, "saving", "fast", or a card's ids.</summary>
    public const string Automatic = "", Saving = "saving", Fast = "fast";

    /// <summary>The pick in an entry (null: none).</summary>
    public static string Pick(string? entry)
    {
        var words = Words(entry);
        // A card goes first, as Windows has it.
        if (Value(words, "SpecificAdapter") is { } ids && GraphicsCard.Parse(ids) is { } card) return card.ToString();
        return Value(words, "GpuPreference") switch { "1" => Saving, "2" => Fast, _ => Automatic };
    }

    /// <summary>The entry with another pick; what else stands in it (Windows' own options for the program) stays. null:
    /// nothing left to keep.</summary>
    public static string? With(string? entry, string pick)
    {
        var words = Words(entry).Where(w => Name(w) is not ("SpecificAdapter" or "GpuPreference")).ToList();
        if (pick is Saving or Fast) words.Insert(0, $"GpuPreference={(pick == Saving ? 1 : 2)}");
        else if (GraphicsCard.Parse(pick) is { } card) words.InsertRange(0, [$"SpecificAdapter={card}", $"GpuPreference={Specific}"]);
        return words.Count == 0 ? null : string.Concat(words.Select(w => w + ";"));
    }

    private static string[] Words(string? entry) => (entry ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string Name(string word) => word.Split('=')[0];

    private static string? Value(string[] words, string name) =>
        words.FirstOrDefault(w => Name(w) == name) is { } word && word.Length > name.Length ? word[(name.Length + 1)..] : null;
}
