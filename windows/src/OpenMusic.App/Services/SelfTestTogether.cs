#if DEBUG
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace OpenMusic.App.Services;

/// <summary>
/// The self-test's commands for listening together (demo runs: everything stays on this PC). <c>party start</c> opens a
/// party, <c>party guests</c> lets two guests join over its own page, search, wish and vote, <c>party approve</c> turns
/// Approve Wishes First on, <c>party end</c> ends it; <c>party url</c> logs the address.
/// </summary>
internal static class SelfTestTogether
{
    public static async Task<bool> Run(string command, string arg)
    {
        if (command == "sync")
        {
            await SelfTestSync.Run(arg);
            return true;
        }
        if (command == "sync-measure")
        {
            await App.Services.Engine.MeasureTimingAsync();
            return true;
        }
        if (command != "party") return false;
        var party = App.Services.Party;
        switch (arg)
        {
            case "start": await party.OpenAsync(); break;
            case "approve":
                App.Services.Settings.Values.PartyApprove = true;
                party.OptionsChanged();
                break;
            case "guests": await Task.Run(() => GuestsAsync(party.Url!)); break;
            case "end": party.End(); break;
        }
        Log.Info($"selftest: party {party.Url} guests {party.State?.Guests.Count}, wishes {string.Join(", ", party.State?.Wishes.Select(w => $"{w.Track.Title} ({w.Guest}, {w.Status}, {w.Votes})") ?? [])}");
        return true;
    }

    private static async Task GuestsAsync(string url)
    {
        var page = new Uri(url);
        using var http = new HttpClient { BaseAddress = new Uri(page.GetLeftPart(UriPartial.Authority)) };
        async Task<JsonElement> Post(string? guest, string path, object body)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
            request.Headers.Add("X-Party", page.Fragment[1..]);
            if (guest is not null) request.Headers.Add("X-Guest", guest);
            using var response = await http.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            Log.Info($"selftest: party {path} {(int)response.StatusCode}");
            return text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text);
        }
        var anna = (await Post(null, "/api/join", new { name = "Anna" })).GetProperty("key").GetString();
        var ben = (await Post(null, "/api/join", new { name = "Ben" })).GetProperty("key").GetString();
        var songs = (await Post(anna, "/api/search", new { query = "love" })).GetProperty("songs");
        for (var i = 0; i < Math.Min(3, songs.GetArrayLength()); i++)
            await Post(i == 1 ? ben : anna, "/api/wish", new { @ref = songs[i].GetProperty("ref").GetString() });
        await Post(ben, "/api/vote", new { wish = "w3", on = true });
        await Task.Delay(500);
    }
}
#endif
