using Xunit;

namespace OpenMusic.Providers.YouTube.Tests;

/// <summary>A Canvas cut that fails after its song was skipped: nobody waits for it any more.</summary>
public sealed class CanvasCutTests : IDisposable
{
    private readonly string _partial = Path.Combine(Path.GetTempPath(), $"songless-cut-{Guid.NewGuid():N}.part.mp4");

    public void Dispose() => File.Delete(_partial);

    [Fact]
    public async Task AFailureComesBackAndTheUnfinishedFileGoes()
    {
        await File.WriteAllTextAsync(_partial, "half");
        var abandoned = false;
        var failure = await CanvasCut.RunAsync(() => throw new HttpRequestException("503"), _partial, _ => abandoned = true, CancellationToken.None);
        Assert.Equal("503", failure?.Message);
        Assert.False(File.Exists(_partial));
        Assert.False(abandoned);
        Assert.Null(await CanvasCut.RunAsync(() => Task.CompletedTask, _partial, _ => { }, CancellationToken.None));
    }

    [Fact]
    public async Task AFailureAfterTheSkipIsLookedAt()
    {
        await File.WriteAllTextAsync(_partial, "half");
        using var skip = new CancellationTokenSource();
        var gate = new TaskCompletionSource();
        var heard = new TaskCompletionSource<Exception>();
        var cut = CanvasCut.RunAsync(async () =>
        {
            await gate.Task;
            throw new HttpRequestException("gone");
        }, _partial, e => heard.SetResult(e), skip.Token);
        await skip.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cut);
        gate.SetResult();
        Assert.Equal("gone", (await heard.Task.WaitAsync(TimeSpan.FromSeconds(10))).Message);
        Assert.False(File.Exists(_partial));
    }
}
