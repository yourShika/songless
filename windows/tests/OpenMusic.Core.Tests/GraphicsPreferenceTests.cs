using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

public class GraphicsPreferenceTests
{
    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("GpuPreference=0;", "")]
    [InlineData("GpuPreference=1;", "saving")]
    [InlineData("GpuPreference=2;AppStatus=4;", "fast")]
    [InlineData("SpecificAdapter=10DE&2184&3FC81458;GpuPreference=1073741824;", "10DE&2184&3FC81458")]
    [InlineData("SpecificAdapter=1414&8C&0;GpuPreference=1073741824;", "1414&8C&0")]
    [InlineData("SpecificAdapter=rubbish;GpuPreference=1073741824;", "")]
    [InlineData("SpecificAdapter;GpuPreference", "")]
    [InlineData("SwapEffectUpgradeEnable=1;", "")]
    public void ReadsWhatWindowsKeeps(string? entry, string pick) => Assert.Equal(pick, GraphicsPreference.Pick(entry));

    [Theory]
    [InlineData(null, "10DE&2184&3FC81458", "SpecificAdapter=10DE&2184&3FC81458;GpuPreference=1073741824;")]
    [InlineData("GpuPreference=2;AppStatus=4;", "1414&8C&0", "SpecificAdapter=1414&8C&0;GpuPreference=1073741824;AppStatus=4;")]
    [InlineData("SpecificAdapter=1414&8C&0;GpuPreference=1073741824;AppStatus=4;", "", "AppStatus=4;")]
    [InlineData("SpecificAdapter=1414&8C&0;GpuPreference=1073741824;", "", null)]
    [InlineData("SwapEffectUpgradeEnable=0;GpuPreference=1;", "fast", "GpuPreference=2;SwapEffectUpgradeEnable=0;")]
    [InlineData(null, "", null)]
    [InlineData(null, "rubbish", null)]
    public void WritesAPickAndKeepsTheRest(string? entry, string pick, string? written)
    {
        Assert.Equal(written, GraphicsPreference.With(entry, pick));
        if (pick != "rubbish") Assert.Equal(pick, GraphicsPreference.Pick(written));
    }

    [Fact]
    public void TheProcessorIsWindowsOwnRenderer() => Assert.Equal("1414&8C&0", GraphicsCard.Processor.ToString());
}
