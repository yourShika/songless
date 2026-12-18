namespace OpenMusic.Core.Tests;

public class OutputMemoryTests
{
    private readonly Dictionary<string, OutputSound> _book = [];
    private readonly EqualizerSettings _eq = new();
    private double _volume = 0.5;
    private int _restored;
    private bool _on = true;
    private DateTimeOffset _now = DateTimeOffset.UnixEpoch;

    private OutputMemory Make(bool withVolume = true) => new(() => _on, () => _book, () => _eq,
        withVolume ? () => _volume : null, withVolume ? v => _volume = v : null, () => _restored++, () => _now);

    [Fact]
    public void EachOutputKeepsItsOwnSound()
    {
        var memory = Make();
        memory.Switched("speakers");
        _volume = 0.9;
        _eq.Pick(EqualizerPreset.BassBoost);
        memory.Changed();
        memory.Switched("headphones");
        // New: it starts with what plays now.
        Assert.Equal(0.9, _volume);
        Assert.Equal(0, _restored);
        _volume = 0.3;
        _eq.Pick(EqualizerPreset.Vocal);
        memory.Changed();
        memory.Switched("speakers");
        Assert.Equal(0.9, _volume);
        Assert.Equal(EqualizerPreset.BassBoost, _eq.CurrentPreset);
        Assert.Equal(1, _restored);
        memory.Switched("headphones");
        Assert.Equal(0.3, _volume);
        Assert.Equal(EqualizerPreset.Vocal, _eq.CurrentPreset);
    }

    [Fact]
    public void OffLeavesEverythingAlone()
    {
        var memory = Make();
        _on = false;
        memory.Switched("speakers");
        memory.Changed();
        Assert.Empty(_book);
        _book["headphones"] = new OutputSound { Volume = 0.1 };
        memory.Switched("headphones");
        Assert.Equal(0.5, _volume);
        Assert.Equal(0, _restored);
    }

    [Fact]
    public void WithoutAVolumeOfItsOwnOnlyTheEqualizerTravels()
    {
        var memory = Make(withVolume: false);
        memory.Switched("phone");
        _eq.Pick(EqualizerPreset.Rock);
        memory.Changed();
        memory.Switched("car");
        _eq.Pick(EqualizerPreset.Loudness);
        memory.Changed();
        memory.Switched("phone");
        Assert.Equal(EqualizerPreset.Rock, _eq.CurrentPreset);
        Assert.Null(_book["phone"].Volume);
    }

    [Fact]
    public void KeepsTheOutputsUsedLast()
    {
        var memory = Make();
        for (var i = 0; i < OutputMemory.Kept + 3; i++)
        {
            _now = _now.AddMinutes(1);
            memory.Switched($"out{i}");
        }
        Assert.Equal(OutputMemory.Kept, _book.Count);
        Assert.False(_book.ContainsKey("out0"));
        Assert.True(_book.ContainsKey($"out{OutputMemory.Kept + 2}"));
    }
}
