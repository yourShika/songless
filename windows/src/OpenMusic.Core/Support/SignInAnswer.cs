using System.Text.Json.Nodes;

namespace OpenMusic.Core;

/// <summary>What YouTube's account answer (<c>account/account_menu</c>) says about the saved sign-in when it names no
/// account. Same rule as the iPhone's SignInAnswer (Sources/SonglessLogic).</summary>
public static class SignInAnswer
{
    /// <summary>Whether the answer itself says nobody is signed in. Anything else without an account is an answer Songless
    /// can't read, which says nothing about the sign-in.</summary>
    public static bool SaysSignedOut(JsonObject root)
    {
        if (root["responseContext"] is not JsonObject context) return false;
        if (context["mainAppWebResponseContext"] is JsonObject main && main["loggedOut"] is JsonValue v && v.TryGetValue<bool>(out var out_) && out_) return true;
        if (context["serviceTrackingParams"] is not JsonArray services) return false;
        foreach (var service in services)
        {
            if (service is not JsonObject s || s["params"] is not JsonArray list) continue;
            foreach (var entry in list)
            {
                if (entry is JsonObject e && Text(e["key"]) == "logged_in") return Text(e["value"]) == "0";
            }
        }
        return false;
    }

    static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}
