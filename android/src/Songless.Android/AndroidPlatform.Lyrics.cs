using System.Runtime.Versioning;
using Android.Content;
using Android.Icu.Util;
using Android.OS;
using Android.Views.TextClassifiers;
using Android.Views.Translation;
using Java.Util.Concurrent;
using Java.Util.Functions;
using Songless.Mobile.App;
using Translation = Songless.Mobile.App.Translation;
using TranslationState = Songless.Mobile.App.TranslationState;

namespace Songless.Droid;

// Android's own translator (since 12, where the maker of the phone put one in): it works on the phone, so no text leaves it.
public sealed partial class AndroidPlatform
{
    [SupportedOSPlatformGuard("android31.0")]
    private static bool MayTranslate => Build.VERSION.SdkInt >= BuildVersionCodes.S;

    public override Task<Translation> TranslateAsync(IReadOnlyList<string> texts, string to) =>
        MayTranslate && Translators is { } manager ? Task.Run(() => TranslateAsync(manager, texts, to)) : base.TranslateAsync(texts, to);

    [SupportedOSPlatform("android31.0")]
    private TranslationManager? Translators => _context.GetSystemService(Java.Lang.Class.FromType(typeof(TranslationManager))) as TranslationManager;

    [SupportedOSPlatform("android31.0")]
    private async Task<Translation> TranslateAsync(TranslationManager manager, IReadOnlyList<string> texts, string to)
    {
        // Asks the translator, so not on the UI thread.
        var able = manager.GetOnDeviceTranslationCapabilities((int)TranslationDataFormat.Text, (int)TranslationDataFormat.Text);
        if (able.Count == 0) return new(TranslationState.Unavailable);
        if (LanguageOf(texts) is not { } from) return new(TranslationState.UnknownLanguage);
        if (Same(from, to)) return new(TranslationState.NotNeeded, from);
        var pair = able.FirstOrDefault(c => Same(Tag(c.SourceSpec), from) && Same(Tag(c.TargetSpec), to));
        if (pair is null || (int)pair.State == 4) return new(TranslationState.Unsupported, from);
        if ((int)pair.State != 3) return new(TranslationState.NeedsDownload, from);
        using var thread = Executors.NewSingleThreadExecutor()!;
        try
        {
            var made = new TaskCompletionSource<Translator?>(TaskCreationOptions.RunContinuationsAsynchronously);
            manager.CreateOnDeviceTranslator(new TranslationContext.Builder(pair.SourceSpec, pair.TargetSpec).Build(), thread, new Told<Translator>(made.SetResult));
            if (await made.Task.WaitAsync(TimeSpan.FromSeconds(20)) is not { } translator) return new(TranslationState.Failed, from);
            try
            {
                var request = new TranslationRequest.Builder().SetTranslationRequestValues([.. texts.Select(t => TranslationRequestValue.ForText(t)!)]).Build();
                var answer = new TaskCompletionSource<TranslationResponse?>(TaskCreationOptions.RunContinuationsAsynchronously);
                translator.Translate(request, new CancellationSignal(), thread, new Told<TranslationResponse>(r => answer.TrySetResult(r)));
                var values = (await answer.Task.WaitAsync(TimeSpan.FromSeconds(60)))?.TranslationResponseValues;
                if (values is null) return new(TranslationState.Failed, from);
                string[] lines = [.. Enumerable.Range(0, texts.Count).Select(i => (values.Get(i) as TranslationResponseValue)?.Text?.ToString() ?? "")];
                return lines.Any(l => l.Length == 0) ? new(TranslationState.Failed, from) : new(TranslationState.Done, from, lines);
            }
            finally { translator.Destroy(); }
        }
        finally { thread.Shutdown(); }
    }

    [SupportedOSPlatform("android31.0")]
    private static string Tag(TranslationSpec? spec) => spec?.Locale?.ToLanguageTag() ?? "";

    /// <summary>"pt" and "pt-BR", but not the two ways to write Chinese.</summary>
    private static bool Same(string a, string b)
    {
        ULocale one = ULocale.AddLikelySubtags(ULocale.ForLanguageTag(a))!, two = ULocale.AddLikelySubtags(ULocale.ForLanguageTag(b))!;
        return one.Language == two.Language && (one.Language != "zh" || one.Script == two.Script);
    }

    /// <summary>The language most of the lines are in.</summary>
    [SupportedOSPlatform("android31.0")]
    private string? LanguageOf(IReadOnlyList<string> texts)
    {
        if (_context.GetSystemService(Context.TextClassificationService) is not TextClassificationManager { TextClassifier: { } classifier }) return null;
        var found = classifier.DetectLanguage(new TextLanguage.Request.Builder(string.Join('\n', texts.Take(80))).Build());
        return found.LocaleHypothesisCount > 0 && found.GetLocale(0) is { } best && found.GetConfidenceScore(best) > 0.4 ? best.ToLanguageTag() : null;
    }

    public override void OpenTranslationSettings()
    {
        if (!MayTranslate || Translators?.OnDeviceTranslationSettingsActivityIntent is not { } page) return;
        try { page.Send(); }
        catch (Android.App.PendingIntent.CanceledException e) { Log.Info("translation settings: " + e.GetType().Name); }
    }

    private sealed class Told<T>(Action<T?> told) : Java.Lang.Object, IConsumer where T : Java.Lang.Object
    {
        public void Accept(Java.Lang.Object? value) => told(value as T);
    }
}
