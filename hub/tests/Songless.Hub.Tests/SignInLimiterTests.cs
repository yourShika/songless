using Songless.Hub.Accounts;
using Songless.Hub.Engine;

namespace Songless.Hub.Tests;

/// <summary>The limits on guessing (PROTOCOL.md section 4a).</summary>
public class SignInLimiterTests
{
    private const long Second = 1000, Minute = 60 * Second, Hour = 60 * Minute;
    private readonly SignInLimiter _limiter = new();
    private long _now = 1_000_000_000_000;

    private long? Try(string name = "anna", HubDoor door = HubDoor.Internet, string source = "internet") => _limiter.Begin(door, source, name, _now, out _);

    private void TryAfterWaiting(string name = "anna", HubDoor door = HubDoor.Internet, string source = "internet")
    {
        if (Try(name, door, source) is not { } wait) return;
        _now += wait;
        Assert.Null(Try(name, door, source));
    }

    [Fact]
    public void Five_are_free_then_the_wait_doubles_up_to_a_quarter_of_an_hour()
    {
        for (var i = 0; i < 5; i++) Assert.Null(Try());
        foreach (var wait in new[] { 30 * Second, Minute, 2 * Minute, 4 * Minute, 8 * Minute, 15 * Minute, 15 * Minute, 15 * Minute })
        {
            Assert.Equal(wait, Try());
            _now += wait - 1;
            Assert.Equal(1, Try()); // tried in between: not looked at, and no longer wait for it
            _now += 1;
            Assert.Null(Try());
        }
    }

    [Fact]
    public void It_is_forgotten_a_day_after_the_last_failure_or_on_success()
    {
        for (var i = 0; i < 8; i++) TryAfterWaiting();
        Assert.NotNull(Try());
        _now += 24 * Hour;
        for (var i = 0; i < 5; i++) Assert.Null(Try());
        Assert.NotNull(Try());

        _now += 30 * Second;
        Assert.Null(_limiter.Begin(HubDoor.Internet, "internet", "anna", _now, out var right));
        _limiter.Succeeded(right!);
        for (var i = 0; i < 5; i++) Assert.Null(Try());
    }

    [Fact]
    public void Guessing_from_the_internet_never_shuts_the_door_at_home()
    {
        for (var i = 0; i < 100; i++) Try($"name{i}");
        Assert.NotNull(Try("another"));
        for (var i = 0; i < 6; i++) Try("anna");
        Assert.Null(Try("anna", HubDoor.Home, "192.168.1.20"));
    }

    [Fact]
    public void From_the_internet_sixty_fail_in_ten_minutes_whatever_the_name()
    {
        for (var i = 0; i < 60; i++)
        {
            Assert.Null(Try($"name{i}"));
            _now += Second;
        }
        Assert.Equal(9 * Minute, Try("anna"));
        _now += 9 * Minute;
        Assert.Null(Try("anna"));
        Assert.NotNull(Try("another"));
    }

    [Fact]
    public void At_home_an_address_has_twenty_in_ten_minutes()
    {
        for (var i = 0; i < 20; i++) Assert.Null(Try($"name{i}", HubDoor.Home, "192.168.1.20"));
        Assert.Equal(10 * Minute, Try("anna", HubDoor.Home, "192.168.1.20"));
        Assert.Null(Try("anna", HubDoor.Home, "192.168.1.21"));
    }

    [Fact]
    public void One_that_was_never_checked_leaves_everything_as_it_was()
    {
        for (var i = 0; i < 4; i++) Assert.Null(Try());
        for (var i = 0; i < 100; i++)
        {
            Assert.Null(_limiter.Begin(HubDoor.Internet, "internet", "anna", _now, out var started));
            _limiter.TakeBack(started!);
        }
        Assert.Equal(4, _limiter.CountOf(HubDoor.Internet, "anna"));
        Assert.Null(Try());
        Assert.NotNull(Try());

        // The wait still counts from the last real failure.
        _now += 30 * Second;
        Assert.Null(_limiter.Begin(HubDoor.Internet, "internet", "anna", _now, out var late));
        _limiter.TakeBack(late!);
        Assert.Null(Try());
    }

    [Fact]
    public void Unlocking_lets_the_owner_in_again()
    {
        for (var i = 0; i < 60; i++) TryAfterWaiting($"name{i % 7}");
        for (var i = 0; i < 6; i++) Try("anna", HubDoor.Home, "192.168.1.20");
        _limiter.Unlock("anna");
        Assert.Null(Try());
        Assert.Null(Try("anna", HubDoor.Home, "192.168.1.20"));
    }

    [Fact]
    public void A_thousand_names_are_remembered_and_the_oldest_goes_first()
    {
        for (var i = 0; i < 5; i++) Assert.Null(Try("anna"));
        for (var i = 0; i < SignInLimiter.MaxRemembered; i++)
        {
            _now += 11 * Second; // never sixty in ten minutes
            Assert.Null(Try($"name{i}"));
        }
        Assert.Equal(0, _limiter.CountOf(HubDoor.Internet, "anna"));
        Assert.Equal(1, _limiter.CountOf(HubDoor.Internet, "name1"));
        // A password in the name field isn't kept whole.
        Assert.Null(Try(new string('x', 4000)));
    }
}
