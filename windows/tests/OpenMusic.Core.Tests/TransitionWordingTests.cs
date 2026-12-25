using System.Text.Json;
using Songless.Mobile.PlayerViews;

namespace OpenMusic.Core.Tests;

/// <summary>What a transition is called (<see cref="TransitionWording"/>). The shared cases are in
/// Tests/SonglessLogicTests/Fixtures/transition-wording.json, which the iPhone runs too (TransitionWordingTests.swift).</summary>
public class TransitionWordingTests
{
    [Fact]
    public void SharedCases()
    {
        var cases = JsonDocument.Parse(T.Fixture("swift/transition-wording")).RootElement.GetProperty("cases").EnumerateArray().ToList();
        Assert.True(cases.Count >= 20, $"{cases.Count}");
        foreach (var one in cases)
        {
            var text = one.GetProperty("text").GetString();
            var choice = one.GetProperty("choice").Deserialize(FlowJsonContext.Default.TransitionChoice)!;
            var words = TransitionWording.Of(choice, one.GetProperty("pair").GetBoolean());
            Assert.Equal(text, Text(words));
            Assert.Equal([text, .. one.TryGetProperty("shorter", out var shorter) ? shorter.EnumerateArray().Select(s => s.GetString()) : []], words.Forms().Select(Text));
            string? Raw(string name) => one.TryGetProperty(name, out var value) ? value.GetString() : null;
            bool Says(string name) => one.TryGetProperty(name, out var value) && value.GetBoolean();
            Assert.Equal((Raw("blend"), Raw("style"), one.TryGetProperty("beats", out var beats) ? beats.GetInt32() : null, Says("custom"), Says("automaticLength")),
                (words.Blend?.RawValue(), words.Style?.RawValue(), words.Beats, words.IsCustom, words.SaysAutomaticLength));
        }
    }

    /// <summary>In the order the apps put them (FlowText.Line on Windows and Android).</summary>
    private static string Text(TransitionWording words) => string.Join(" · ", new[]
    {
        words.IsOwn ? "Your Transition" : null, words.IsCustom ? "Custom" : null,
        words.Blend is { } blend ? blend == FlowBlend.Harmonic ? "Harmonic Blend" : blend.RawValue() : null,
        words.Style switch { null => null, TransitionStyle.Auto => "Flow (Automatic)", TransitionStyle.Blend => "Blend", TransitionStyle.Fade => "Crossfade", TransitionStyle.Cut => "Cut on the Beat", { } style => style.RawValue() },
        words.Beats is { } beats ? $"{beats} beats" : null, words.SaysAutomaticLength ? "Automatic Length" : null,
    }.OfType<string>());

    // MARK: What the editor keeps

    private static readonly FlowInfo A = new() { Intro = TransitionPlacesTests.Song(120, 0.1, (119, 0.3, 0.25, 0.1)), Tail = TransitionPlacesTests.Song(120, 120.1, (100, 0.3, 0.25, 0.1), (18, 0.01, 0.05, 0.02)), Length = 180 };
    private static readonly FlowInfo B = new() { Intro = TransitionPlacesTests.Song(122, 0.2, (16, 0.01, 0.05, 0.02), (75, 0.3, 0.25, 0.1)), Tail = TransitionPlacesTests.Song(122, 140, (110, 0.3, 0.25, 0.1)), Lead = 0.2, Length = 200 };
    private static readonly TransitionPair Pair = new(A, B, 180, 1, 1, false)
    {
        Around = (place, first) => new((first ? A : B) with { Place = place is null ? null : first ? A.Tail : B.Intro }, null, true),
    };

    /// <summary>One change in the editor for the songs "a" and "b", kept as Save keeps it, and the settings read again from
    /// disk.</summary>
    private static (FlowSettings Flow, TransitionChoice Kept) Saved(FlowVersion version, Func<TransitionChoice, FlowPlan, TransitionChoice> change, bool isKnown = true)
    {
        var taste = version == FlowVersion.Experimental ? new FlowTaste() : null;
        var opened = new TransitionChoice { Version = version };
        var choice = change(opened, Pair.Plan(opened, taste)!);
        var flow = new FlowSettings { Flow = true, Version = version };
        flow.SetTransition(TransitionPair.Kept(choice, Pair.Plan(choice, taste), version, isKnown), "a", "b");
        flow = JsonSerializer.Deserialize(JsonSerializer.Serialize(flow, FlowJsonContext.Default.FlowSettings), FlowJsonContext.Default.FlowSettings)!.Normalize();
        return (flow, flow.TransitionBetween("a", "b")!);
    }

    /// <summary>Whatever is changed for two songs, and however little: it is the listener's own, never reads as Flow's, and is
    /// what plays.</summary>
    [Theory]
    [InlineData(FlowVersion.Classic)]
    [InlineData(FlowVersion.Experimental)]
    public void EveryChangeInTheEditorReadsAsTheListenersOwn(FlowVersion version)
    {
        var gentle = version == FlowVersion.Experimental;
        var curve = TransitionMix.Of(TransitionStyle.Blend) with
        {
            CustomVolume = new(new TransitionCurve { Points = [new(0, 1), new(0.4, 0.9), new(1, 0)] }, new TransitionCurve { Points = [new(0, 0), new(1, 1)] }),
        };

        // Only a curve: the parts are the listener's, and the style is Blend because they need one. Without that it is no other.
        foreach (var style in new[] { TransitionStyle.Blend, TransitionStyle.Auto })
            Own((choice, _) => choice with { Style = style, Mix = curve }, kept => kept.Style == style && kept.Mix is not null, _ => "Your Transition");
        // Only a place, of either song: with the way and the length it had.
        foreach (var first in new[] { true, false })
            Own((choice, shown) => Pair.Placed(choice, shown, true, first, _ => first ? 130_100 : 12_000)!, kept => kept is { Style: TransitionStyle.Auto, HasPlace: true, Beats: > 0 }, kept => $"Your Transition{Way(kept)} · {kept.Beats} beats");
        // Only a length.
        Own((choice, _) => choice with { Beats = 24 }, kept => kept is { Style: TransitionStyle.Auto, Beats: 24 }, kept => $"Your Transition{Way(kept)} · 24 beats");
        // A style.
        Own((choice, _) => new TransitionChoice { Style = TransitionStyle.Echo, Beats = 8, Version = FlowVersion.Classic }, kept => kept.Style == TransitionStyle.Echo, _ => "Your Transition · echo · 8 beats");
        // Saved as it was.
        Own((choice, _) => choice, kept => kept is { Style: TransitionStyle.Auto, IsAutomaticLength: true }, kept => "Your Transition" + Way(kept));
        // Another variant than the one Flow picks.
        if (gentle)
            Own((choice, shown) => choice with { Blend = Pair.Variants(choice, new FlowTaste()).Select(p => p.Score!.Blend).First(b => b != shown.Score!.Blend) }, kept => kept.Blend is not null, kept => "Your Transition" + Way(kept));

        string Way(TransitionChoice kept)
        {
            Assert.Equal(gentle, kept.Blend is not null);
            return kept.Blend is { } blend ? " · " + (blend == FlowBlend.Harmonic ? "Harmonic Blend" : blend.RawValue()) : "";
        }

        void Own(Func<TransitionChoice, FlowPlan, TransitionChoice> change, Func<TransitionChoice, bool> isWhat, Func<TransitionChoice, string> text)
        {
            var (flow, kept) = Saved(version, change);
            Assert.True(isWhat(kept), JsonSerializer.Serialize(kept, FlowJsonContext.Default.TransitionChoice));
            Assert.True(flow.IsPairTransition("a", "b"));
            Assert.Equal(kept, flow.ResolvedTransition("a", "b", null));
            Assert.Equal(text(kept), Text(TransitionWording.Of(kept, isOwn: true)));
            Assert.NotEqual(TransitionStyle.Auto, TransitionWording.Of(kept, isOwn: true).Style);
        }
    }

    /// <summary>Saved before the beat at the place was known: nothing but the place is kept.</summary>
    [Fact]
    public void AMovedPlaceWhoseBeatIsNotKnownIsTheListenersOwn()
    {
        var (_, kept) = Saved(FlowVersion.Classic, (choice, shown) => Pair.Placed(choice, shown, false, true, _ => 90_000)!, isKnown: false);
        Assert.True(kept is { Style: TransitionStyle.Auto, IsAutomaticLength: true, Recipe: null, Mix: null, HasPlace: true }, kept.ToString());
        Assert.Equal("Your Transition", Text(TransitionWording.Of(kept, isOwn: true)));
    }

    /// <summary>Only the two songs it was made for, in that order; one picked for the song alone and the default are none.</summary>
    [Fact]
    public void OnlyThePairIsTheListenersOwn()
    {
        var flow = new FlowSettings { Flow = true };
        flow.SetTransition(new TransitionChoice { Style = TransitionStyle.Echo }, after: "a");
        Assert.False(flow.IsPairTransition("a", "b"));
        flow.SetTransition(new TransitionChoice(), from: "a", to: "b");
        Assert.True(flow.IsPairTransition("a", "b"));
        Assert.False(flow.IsPairTransition("b", "a"));
        Assert.False(flow.IsPairTransition("a", "c"));
        Assert.False(flow.IsPairTransition("a", null));
        flow.SetTransition(null, from: "a", to: "b");
        Assert.False(flow.IsPairTransition("a", "b"));
    }
}
