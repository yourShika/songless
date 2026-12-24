namespace OpenMusic.Core.Support;

/// <summary>A failure that says a song can't play from its service however often it is tried
/// (<see cref="LoadFailures.IsFinal"/>): for the services' own exceptions, which this library doesn't know.</summary>
public interface IFinalLoadFailure;

/// <summary>Tells a song that can't play from one that can't play right now (Swift: <c>LoadFailures</c>).</summary>
public static class LoadFailures
{
    /// <summary>Whether trying the same song again is no use, so that another copy is looked for, or the song is passed over.
    /// The connection, YouTube's bot check, a missing sign-in, a busy or broken service and anything unknown aren't.</summary>
    public static bool IsFinal(Exception? error)
    {
        if (error is AggregateException { InnerExceptions.Count: 1 } one) error = one.InnerException;
        if (error is null || NetworkErrors.Is(error)) return false;
        if (YouTubeBotCheck.IsBotCheck(error.Message)) return false;
        return error switch
        {
            IFinalLoadFailure => true,
            ProviderException p => p.Kind is ProviderErrorKind.NotFound or ProviderErrorKind.Unplayable or ProviderErrorKind.NotSupported,
            _ => false,
        };
    }
}
