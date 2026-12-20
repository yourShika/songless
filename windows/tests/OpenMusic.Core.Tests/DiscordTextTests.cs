using OpenMusic.Core.Discord;

namespace OpenMusic.Core.Tests;

/// <summary>The texts of the Discord status (the iPhone's tests check the same in DiscordTextTests.swift).</summary>
public class DiscordTextTests
{
    private static string Many(char letter, int count) => new(letter, count);

    [Fact]
    public void WhatFitsStaysAsItIs()
    {
        Assert.Equal("♪ A made-up line", DiscordText.Clip("♪ A made-up line"));
        Assert.Equal(Many('a', 128), DiscordText.Clip(Many('a', 128)));
        Assert.Equal(Many('ł', 64), DiscordText.Clip(Many('ł', 64)));
        // Discord wants at least two.
        Assert.Equal("X ", DiscordText.Clip("X"));
        Assert.Equal("É ", DiscordText.Clip("É"));
        Assert.Equal("雨 ", DiscordText.Clip("雨"));
        Assert.Equal("  ", DiscordText.Clip(""));
    }

    [Fact]
    public void CountsBytes()
    {
        // 100 letters, but 200 bytes: 62 of them (124) and "…" (3).
        Assert.Equal(Many('ł', 62) + "…", DiscordText.Clip(Many('ł', 100)));
        // An emoji is kept whole or not at all.
        Assert.Equal(Many('a', 110) + "…", DiscordText.Clip(Many('a', 110) + "👨‍👩‍👧" + "b"));
    }

    [Fact]
    public void EndsAtAWord()
    {
        var clipped = DiscordText.Clip("♪ " + string.Concat(Enumerable.Repeat("słowo ", 30)));
        Assert.True(DiscordText.Size(clipped) <= 128);
        Assert.EndsWith("słowo…", clipped);
        // No comma before the "…".
        Assert.Equal(Many('a', 120) + "…", DiscordText.Clip(Many('a', 120) + ", bbbbbbbbbbbbbbbb"));
        // One very long word is cut.
        Assert.Equal("Oh " + Many('a', 122) + "…", DiscordText.Clip("Oh " + Many('a', 200)));
    }
}
