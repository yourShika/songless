namespace Songless.Mobile.App;

public enum TranslationState
{
    Done, Failed,
    /// <summary>Sung in the language asked for already.</summary>
    NotNeeded,
    /// <summary>The phone can, once these languages are loaded.</summary>
    NeedsDownload,
    /// <summary>The phone translates, but not this pair.</summary>
    Unsupported,
    UnknownLanguage,
    /// <summary>This phone has no translator of its own.</summary>
    Unavailable,
}

/// <param name="Lines">One text for each given, in their order.</param>
public sealed record Translation(TranslationState State, string? From = null, IReadOnlyList<string>? Lines = null);

public partial class Platform
{
    /// <summary>Translates on the phone itself; no text leaves it.</summary>
    public virtual Task<Translation> TranslateAsync(IReadOnlyList<string> texts, string to) => Task.FromResult(new Translation(TranslationState.Unavailable));
    /// <summary>The phone's own page for the languages it translates.</summary>
    public virtual void OpenTranslationSettings() { }
}
