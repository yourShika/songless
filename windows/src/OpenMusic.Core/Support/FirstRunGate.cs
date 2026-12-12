namespace OpenMusic.Core.Support;

/// <summary>
/// Whether the Windows app's first-run setup shows at launch (docs/onboarding.md), decided from local state only, before
/// any network. The iPhone's twin is <c>FirstRun.showAtLaunch</c> (iOS/OpenMusic/Onboarding/FirstRunFlow.swift): shown
/// until finished or skipped, never once a service sign-in exists, and an install that was in use before the setup
/// existed is marked done without seeing it.
/// </summary>
public static class FirstRunGate
{
    public enum Decision
    {
        /// <summary>Finished or skipped before: nothing to do.</summary>
        Hidden,
        /// <summary>Show it, and remember that it is pending (closing the app during it doesn't lose it).</summary>
        Show,
        /// <summary>It was left for Spotify's steps in Settings: offer to go on with it, over Home.</summary>
        Resume,
        /// <summary>Don't show it, and mark it done so it never comes back by itself.</summary>
        MarkDone,
    }

    /// <param name="welcomeDone">The setup was finished or skipped (<c>welcomeDone</c> in settings.json).</param>
    /// <param name="pending">The setup was shown on a new install and not finished yet (<c>firstRunPending</c>).</param>
    /// <param name="isNewInstall">No settings file and nothing else of the app's in its folder but logs.</param>
    /// <param name="signedIn">A service is signed in, or saved secrets exist.</param>
    /// <param name="paused">The setup was left for Settings and not gone on with since (<c>setupPaused</c>). The sign-in
    /// it was left for doesn't end it: the step after it is still to come.</param>
    public static Decision Decide(bool welcomeDone, bool pending, bool isNewInstall, bool signedIn, bool paused = false)
    {
        if (welcomeDone) return Decision.Hidden;
        if (paused) return Decision.Resume;
        if (signedIn) return Decision.MarkDone;
        return isNewInstall || pending ? Decision.Show : Decision.MarkDone;
    }
}
