using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

public class AutostartTests
{
    private const string Exe = @"C:\Apps\Songless\Songless.exe";

    private sealed class Store : IAutostartStore
    {
        public string? Command { get; set; }
        public byte[]? Approval { get; set; }
    }

    [Fact]
    public void TurningItOnWritesTheQuotedProgramWithTheFlag()
    {
        var store = new Store();
        var autostart = new Autostart(store, Exe);
        Assert.Equal(Autostart.Status.Off, autostart.State);
        autostart.TurnOn();
        Assert.Equal($"\"{Exe}\" --autostart", store.Command);
        Assert.Equal(Autostart.Status.On, autostart.State);
        autostart.TurnOff();
        Assert.Null(store.Command);
        Assert.Equal(Autostart.Status.Off, autostart.State);
    }

    [Theory]
    [InlineData(2, Autostart.Status.On)]
    [InlineData(6, Autostart.Status.On)]
    [InlineData(3, Autostart.Status.BlockedByWindows)]
    [InlineData(7, Autostart.Status.BlockedByWindows)]
    public void TaskManagersChoiceShows(byte mark, Autostart.Status expected)
    {
        var store = new Store { Command = $"\"{Exe}\" --autostart", Approval = [mark, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8] };
        Assert.Equal(expected, new Autostart(store, Exe).State);
    }

    [Fact]
    public void AChoiceWithoutAnEntryIsJustOffAndTurningOffForgetsIt()
    {
        var store = new Store { Approval = [3] };
        var autostart = new Autostart(store, Exe);
        Assert.Equal(Autostart.Status.Off, autostart.State);
        autostart.TurnOff();
        Assert.Null(store.Approval);
    }

    [Fact]
    public void AnotherCopysEntryIsNotOnAndTurningItOnTakesItOver()
    {
        var store = new Store { Command = "\"D:\\Unzipped\\Songless.exe\" --autostart" };
        var autostart = new Autostart(store, Exe);
        autostart.Repair(_ => true);
        Assert.Equal(Autostart.Status.OtherCopy, autostart.State);
        store.Approval = [3]; // neither starts
        Assert.Equal(Autostart.Status.Off, autostart.State);
        store.Approval = null;
        autostart.TurnOn();
        Assert.Equal(Autostart.Status.On, autostart.State);
        store.Command = $"\"{Exe.ToUpperInvariant()}\" --autostart";
        Assert.Equal(Autostart.Status.On, autostart.State);
    }

    [Fact]
    public void AnEntryIsRepairedOnlyWhenItsProgramIsGone()
    {
        var old = "\"C:\\Old\\Songless.exe\" --autostart";
        var store = new Store { Command = old };
        var autostart = new Autostart(store, Exe);
        Assert.False(autostart.Repair(_ => true));
        Assert.Equal(old, store.Command);
        Assert.True(autostart.Repair(_ => false));
        Assert.Equal($"\"{Exe}\" --autostart", store.Command);
        Assert.False(new Autostart(new Store(), Exe).Repair(_ => false));
    }

    [Fact]
    public void RepairKeepsTaskManagersChoice()
    {
        var store = new Store { Command = "\"C:\\Old\\Songless.exe\" --autostart", Approval = [3] };
        var autostart = new Autostart(store, Exe);
        autostart.Repair(_ => false);
        Assert.Equal(Autostart.Status.BlockedByWindows, autostart.State);
    }

    [Fact]
    public void TheUninstallerTakesOutOnlyItsOwnEntry()
    {
        var store = new Store { Command = $"\"{Exe.ToUpperInvariant()}\" --autostart", Approval = [2] };
        Assert.True(new Autostart(store, Exe).RemoveOwn());
        Assert.Null(store.Command);
        Assert.Null(store.Approval);
        store.Command = "\"D:\\Other\\Songless.exe\" --autostart";
        Assert.False(new Autostart(store, Exe).RemoveOwn());
        Assert.NotNull(store.Command);
    }

    [Theory]
    [InlineData("\"C:\\My Apps\\a.exe\" --x", "C:\\My Apps\\a.exe")]
    [InlineData("C:\\My Apps\\a.exe --x", "C:\\My Apps\\a.exe")]
    [InlineData("a b", "a")]
    [InlineData("", null)]
    [InlineData("\"broken", null)]
    public void TheProgramOfACommandLine(string command, string? program) => Assert.Equal(program, Autostart.ProgramOf(command));

    [Theory]
    [InlineData("\"C:\\a.exe\" --autostart", true)]
    [InlineData("--autostart", true)]
    [InlineData("--autostarted", false)]
    [InlineData("songless://toggle", false)]
    [InlineData(null, false)]
    public void AStartAtSignInIsRecognized(string? arguments, bool expected) => Assert.Equal(expected, Autostart.IsAutostart(arguments));
}
