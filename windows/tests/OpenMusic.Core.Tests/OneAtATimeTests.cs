using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

public class OneAtATimeTests
{
    /// <summary>A playlist is being filled when its rules change: it is filled again with the new ones, whatever the first
    /// run did with the old ones.</summary>
    [Fact]
    public async Task WhatChangedMeanwhileRunsAgain()
    {
        var work = new OneAtATime<string>();
        var first = new TaskCompletionSource();
        var runs = new List<bool>();
        async Task Work(bool must)
        {
            runs.Add(must);
            if (runs.Count == 1) await first.Task;
        }
        var running = work.RunAsync("a", mustRun: false, Work);
        await work.RunAsync("a", mustRun: true, Work);
        await work.RunAsync("a", mustRun: true, Work);
        await work.RunAsync("a", mustRun: false, Work);
        Assert.Equal([false], runs);
        first.SetResult();
        await running;
        // Once for both.
        Assert.Equal([false, true], runs);
        await work.RunAsync("a", mustRun: false, Work);
        Assert.Equal([false, true, false], runs);
    }

    [Fact]
    public async Task AnotherLookDoesntRunAgain()
    {
        var work = new OneAtATime<string>();
        var first = new TaskCompletionSource();
        var runs = 0;
        var running = work.RunAsync("a", mustRun: true, _ => { runs++; return first.Task; });
        await work.RunAsync("a", mustRun: false, _ => { runs++; return Task.CompletedTask; });
        await work.RunAsync("b", mustRun: false, _ => { runs += 10; return Task.CompletedTask; });
        first.SetResult();
        await running;
        Assert.Equal(11, runs);
    }

    [Fact]
    public async Task ARunThatFailedIsDoneAgainWhenAskedTo()
    {
        var work = new OneAtATime<string>();
        var first = new TaskCompletionSource();
        var runs = 0;
        Task Work(bool _) => ++runs == 1 ? first.Task : Task.CompletedTask;
        var running = work.RunAsync("a", mustRun: false, Work);
        await work.RunAsync("a", mustRun: true, Work);
        first.SetException(new InvalidOperationException());
        await running;
        Assert.Equal(2, runs);
        // Without another one the failure is the caller's, and the key is free again.
        await Assert.ThrowsAsync<InvalidOperationException>(() => work.RunAsync("a", mustRun: false, _ => throw new InvalidOperationException()));
        await work.RunAsync("a", mustRun: false, Work);
        Assert.Equal(3, runs);
    }
}
