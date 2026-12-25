import Foundation

/// Which words a transition is told in ("Your Transition · Blend · 16 beats"), without the words themselves: the apps put
/// them in, in this order, with " · " between them. Cases shared with Windows and Android: Fixtures/transition-wording.json.
/// Port: windows/src/OpenMusic.Core/Playback/Flow/TransitionWording.cs.
public struct TransitionWording: Sendable, Hashable {
    /// "Your Transition": made for these two songs.
    public var isOwn: Bool
    /// The way of Flow Experimental kept in it.
    public var blend: FlowBlend?
    /// The style picked, or "Flow (Automatic)" where nothing is the listener's own.
    public var style: TransitionStyle?
    /// "Custom": picked part by part, and not for two songs.
    public var isCustom = false
    /// A length someone fixed.
    public var beats: Int?
    /// "Automatic Length" behind a style.
    public var saysAutomaticLength = false

    /// All of it, then shorter for where that doesn't fit: of one made for two songs the length goes first, then the way. That it
    /// is the listener's own stays, and is what ends in "…" where not even that fits. Anything else has no shorter form.
    public var forms: [TransitionWording] {
        guard isOwn else { return [self] }
        var timeless = self
        timeless.beats = nil
        return [self, timeless, TransitionWording(isOwn: true)].reduce(into: []) { if $0.last != $1 { $0.append($1) } }
    }
}

extension TransitionChoice {
    /// What there is to say about it. `isOwn`: it was made for the two songs (`PlaybackSettings.transition(from:to:)`), not picked
    /// for one song or for all. Such a one never reads as Flow's: with only a place moved or a curve drawn its style may still be
    /// the automatic one.
    public func wording(isOwn: Bool) -> TransitionWording {
        var words = TransitionWording(isOwn: isOwn)
        // Its own parts play, whatever style they were made from.
        if mix != nil {
            words.isCustom = !isOwn
        } else if version == .experimental, let blend {
            words.blend = blend
        } else if style != .auto || !isOwn {
            words.style = style
        }
        // A cut has no length, and a way of Flow Experimental alone says enough.
        if style != .cut, isOwn || words.blend == nil {
            if !isAutomaticLength { words.beats = beats } else { words.saysAutomaticLength = !isOwn && !words.isCustom && style != .auto }
        }
        return words
    }
}
