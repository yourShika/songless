#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace OpenMusic.App.Services;

/// <summary>Debug self-test: whether this PC's WebView2 has the on-device translator (Edge's Translator API). Only asks for
/// its availability: nothing is downloaded and no text is handed over.</summary>
internal static class TranslatorProbe
{
    public static async Task RunAsync(Page page)
    {
        var folder = Path.Combine(Path.GetTempPath(), "songless-translator-probe");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "index.html"), "<!doctype html><title>probe</title>");
        var web = new WebView2 { Width = 1, Height = 1, Opacity = 0 };
        var host = (Panel)page.Content;
        host.Children.Add(web);
        try
        {
            var env = await CoreWebView2Environment.CreateWithOptionsAsync(null, Path.Combine(folder, "profile"), new CoreWebView2EnvironmentOptions());
            await web.EnsureCoreWebView2Async(env);
            web.CoreWebView2.SetVirtualHostNameToFolderMapping("songless.example", folder, CoreWebView2HostResourceAccessKind.Allow);
            var loaded = new TaskCompletionSource();
            web.CoreWebView2.NavigationCompleted += (_, _) => loaded.TrySetResult();
            var answer = new TaskCompletionSource<string>();
            web.CoreWebView2.WebMessageReceived += (_, e) => answer.TrySetResult(e.WebMessageAsJson);
            web.CoreWebView2.Navigate("https://songless.example/index.html");
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(20));
            await web.CoreWebView2.ExecuteScriptAsync("""
                (async () => {
                  const out = { secure: isSecureContext, translator: 'Translator' in self, detector: 'LanguageDetector' in self };
                  if (out.translator) for (const [a, b] of [['en','de'],['en','pl'],['ja','de']])
                    try { out[a + '-' + b] = await Translator.availability({ sourceLanguage: a, targetLanguage: b }); } catch (e) { out[a + '-' + b] = String(e); }
                  chrome.webview.postMessage(out);
                })();
                """);
            Log.Info($"selftest: translator {env.BrowserVersionString} {await answer.Task.WaitAsync(TimeSpan.FromSeconds(20))}");
        }
        catch (Exception e)
        {
            Log.Info($"selftest: translator probe failed ({e.GetType().Name}: {e.Message})");
        }
        finally
        {
            host.Children.Remove(web);
            web.Close();
        }
    }
}
#endif
