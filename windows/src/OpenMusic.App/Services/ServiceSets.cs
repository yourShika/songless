using OpenMusic.Core;

namespace OpenMusic.App.Services;

/// <summary>
/// Which services a cross-service page asks (AppModel.swift's <c>browseProviders</c> and <c>libraryProviders</c>), and a
/// key that changes when any of their accounts does, so a page drawn for other accounts loads again.
/// </summary>
public static class ServiceSets
{
    /// <summary>Services whose browse and search work without an account.</summary>
    public static bool WorksSignedOut(ProviderId id) => id is ProviderId.YouTubeMusic or ProviderId.SoundCloud;

    /// <summary>Services that can <paramref name="capability"/> for the listener: signed in, or working signed out.</summary>
    public static IReadOnlyList<IMusicProvider> Browse(ProviderCapabilities capability) =>
        App.Services.Providers.Where(p => p.Capabilities.HasFlag(capability) && (p.IsSignedIn || WorksSignedOut(p.Id))).ToList();

    /// <summary>Those of them whose music the listener wants suggested (Home, New, radios for Your Mix), the Main Service
    /// first.</summary>
    public static IReadOnlyList<IMusicProvider> Suggesting(ProviderCapabilities capability) =>
        App.Services.MainService.Shown(Browse(capability), p => p.Id);

    /// <summary>Signed-in services with a library.</summary>
    public static IReadOnlyList<IMusicProvider> Library =>
        App.Services.Providers.Where(p => p.IsSignedIn && p.Capabilities.HasFlag(ProviderCapabilities.Library)).ToList();

    /// <summary>The services and who each is signed in as: "youTubeMusic=Account:abc|spotify=SignedOut". Contains each
    /// service's raw id, so a cache key built from it goes when that service's account changes.</summary>
    public static string Accounts(IEnumerable<IMusicProvider> services) =>
        string.Join('|', services.Select(p => $"{p.Id.RawValue()}={p.Session.Identity.Kind}:{p.Session.Identity.AccountId}"));
}
