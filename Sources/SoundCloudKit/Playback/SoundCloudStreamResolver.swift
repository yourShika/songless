import Foundation
import OpenMusicCore

/// Turns a SoundCloud track into a URL AVPlayer plays: the track's `media.transcodings` list its encodings; asking one
/// of them (with the track's `track_authorization`) returns a short-lived HLS playlist or MP3 link.
public actor SoundCloudStreamResolver: StreamResolver, DownloadPlanning {
    let client: SoundCloudClient
    private var cache: [String: PlayableStream] = [:]

    init(client: SoundCloudClient) {
        self.client = client
    }

    public func resolveStream(for track: Track) async throws -> PlayableStream {
        try await resolveStream(for: track, forceRefresh: false)
    }

    public func resolveStream(for track: Track, forceRefresh: Bool) async throws -> PlayableStream {
        let id = track.providerID
        if !forceRefresh, let hit = cache[id], let expiry = hit.expiresAt, expiry.timeIntervalSinceNow > 60 { return hit }
        let (full, pick, url) = try await stream(for: id)
        let isFragmentedHLS = pick.format.protocol == "hls" && pick.format.mimeType.hasPrefix("audio/mp4")
        let stream = PlayableStream(
            url: url,
            expiresAt: Self.expiry(of: url),
            mimeType: pick.format.mimeType,
            bitrate: Self.kbps(pick) * 1000,
            duration: LoopCheck.length(full),
            // AAC over HLS is fragmented MP4 (`init.mp4` + `.m4s`): Skip Silence can read its first and last segments.
            silenceSource: isFragmentedHLS ? .hls(url: url, headers: [:]) : nil
        )
        cache[id] = stream
        if cache.count > 40 { cache = cache.filter { ($0.value.expiresAt ?? .distantPast) > Date() } }
        return stream
    }

    /// The song's audio for offline listening: an MP3 file as it is, or an HLS stream's header and segments, which
    /// joined make one fragmented MP4 (AAC) or MP3 file.
    public func downloadPlan(for track: Track) async throws -> DownloadPlan {
        let (full, pick, url) = try await stream(for: track.providerID)
        let duration = LoopCheck.length(full)
        let mp3 = Self.mediaType(pick) == "audio/mpeg"
        let label = "\(pick.preset ?? "?") \(pick.format.protocol)"
        if pick.format.protocol == "progressive" {
            return DownloadPlan(parts: [DownloadPlan.Part(url: url)], fileExtension: mp3 ? "mp3" : "m4a", duration: duration, label: label)
        }
        let (data, response) = try await URLSession.shared.data(from: url)
        guard (response as? HTTPURLResponse)?.statusCode == 200 else { throw ProviderError.network("SoundCloud playlist") }
        let text = String(decoding: data, as: UTF8.self)
        if mp3 {
            // MP3 over HLS: the segments are plain MP3 frames, joined as they are.
            let segments = text.split(whereSeparator: \.isNewline).map { $0.trimmingCharacters(in: .whitespaces) }
                .filter { !$0.isEmpty && !$0.hasPrefix("#") }
                .compactMap { URL(string: $0, relativeTo: url)?.absoluteURL }
            guard !segments.isEmpty else { throw ProviderError.unplayable("empty playlist") }
            return DownloadPlan(parts: segments.map { DownloadPlan.Part(url: $0) }, fileExtension: "mp3", duration: duration, label: label)
        }
        let playlist = try HLSMediaPlaylist(text, base: url)
        func part(_ url: URL, _ range: ClosedRange<Int>?) -> DownloadPlan.Part {
            DownloadPlan.Part(url: url, headers: range.map { ["Range": "bytes=\($0.lowerBound)-\($0.upperBound)"] } ?? [:])
        }
        let parts = [part(playlist.map, playlist.mapRange)] + playlist.segments.map { part($0.url, $0.range) }
        return DownloadPlan(parts: parts, fileExtension: "m4a", segmented: true, duration: duration, label: label + ", \(parts.count) parts")
    }

    /// The track, fresh (its authorization expires, and signed in with Go+ it lists the full song), its best stream
    /// that answers, and that stream's URL. Throws `SoundCloudUnavailable` (and remembers it) when SoundCloud has no
    /// stream for this iPhone at all, so the player asks for the YouTube Music copy.
    private func stream(for id: String) async throws -> (SCTrack, SCTranscoding, URL) {
        if let known = SoundCloudUnavailable.remembered(id) {
            diag("soundcloud", "\(id): \(known.reason.rawValue), remembered → stand-in")
            throw known
        }
        let full: SCTrack
        do {
            full = try await client.track(id: id)
        } catch ProviderError.notFound {
            throw unavailable(.missing, id, "the track answers 404")
        }
        // A long set lists its songs there: nothing more is asked for.
        TracklistStore.note(full.description, duration: full.duration.map { Double($0) / 1000 }, for: "\(ProviderID.soundcloud.rawValue):\(id)")
        let transcodings = full.media?.transcodings ?? []
        let streams = Self.playable(transcodings)
        let facts = "policy=\(full.policy ?? "?") monetization=\(full.monetizationModel ?? "?")"
        guard let best = streams.first else {
            if full.policy == "BLOCK" { throw unavailable(.blocked, id, facts) }
            if Self.isProtected(transcodings) { throw unavailable(.protected, id, "\(facts), only encrypted streams") }
            diag("soundcloud", "no playable stream for \(id): \(transcodings.map { "\($0.format.protocol) \($0.format.mimeType)" })")
            throw ProviderError.unplayable(String(localized: "SoundCloud has no stream this iPhone can play.", bundle: .app))
        }
        if best.snipped == true || (full.policy == "SNIP" && best.snipped != false) {
            diag("soundcloud", "\(id) is a Go+ preview only")
            throw ProviderError.unplayable(String(localized: "SoundCloud only has a 30-second preview of this song (Go+).", bundle: .app))
        }
        // A stream that answers 404 (some uploads list encodings that were never made): the next one.
        for pick in streams.prefix(4) where pick.snipped != true || best.snipped == true {
            do {
                async let looked: Void = LoopCheck.now(full)
                let url = try await client.streamURL(pick, trackAuthorization: full.trackAuthorization)
                await looked
                return (full, pick, url)
            } catch ProviderError.notFound {
                diag("soundcloud", "\(id): \(pick.preset ?? "?") \(pick.format.protocol) answers 404, trying the next stream")
            }
        }
        throw unavailable(full.policy == "BLOCK" ? .blocked : .missing, id, "\(facts), every stream answers 404")
    }

    private func unavailable(_ reason: SoundCloudUnavailable.Reason, _ id: String, _ why: String) -> SoundCloudUnavailable {
        diag("soundcloud", "\(id): \(why) → \(reason.rawValue), stand-in")
        SoundCloudUnavailable.remember(reason, for: id)
        cache[id] = nil
        return SoundCloudUnavailable(reason)
    }

    /// The encodings AVPlayer can play, best first: AAC or MP3, as a plain file or unencrypted HLS. Opus (Ogg), the
    /// encrypted HLS variants and the adaptive master playlist (`abr_sq`, "audio/mpegurl": its URL answers 404) are
    /// left out. A full song beats a preview.
    static func playable(_ transcodings: [SCTranscoding]) -> [SCTranscoding] {
        transcodings.filter { t in
            guard t.format.protocol == "progressive" || t.format.protocol == "hls" else { return false }
            return ["audio/mpeg", "audio/mp4"].contains(mediaType(t))
        }
        .sorted { score($0) > score($1) }
    }

    static func pick(_ transcodings: [SCTranscoding]) -> SCTranscoding? { playable(transcodings).first }

    /// Only DRM-encrypted streams: label uploads SoundCloud plays in its own apps. Never decrypted here; the song
    /// plays from YouTube Music instead.
    static func isProtected(_ transcodings: [SCTranscoding]) -> Bool {
        playable(transcodings).isEmpty && transcodings.contains { $0.format.protocol.contains("encrypted") }
    }

    /// "audio/mp4; codecs=\"mp4a.40.2\"" → "audio/mp4". Compared whole: "audio/mpegurl" is no "audio/mpeg".
    static func mediaType(_ t: SCTranscoding) -> String {
        (t.format.mimeType.split(separator: ";").first.map(String.init) ?? "").trimmingCharacters(in: .whitespaces).lowercased()
    }

    private static func score(_ t: SCTranscoding) -> Int {
        (t.snipped == true ? 0 : 10_000) + kbps(t) * 2 + (t.format.protocol == "progressive" ? 1 : 0)
    }

    /// "aac_160k" → 160, "aac_96k" → 96; MP3 presets ("mp3_1_0") are 128 kbit/s.
    static func kbps(_ t: SCTranscoding) -> Int {
        let preset = t.preset ?? ""
        if preset.hasPrefix("aac_"), let n = Int(preset.dropFirst(4).prefix { $0.isNumber }) { return n }
        return mediaType(t) == "audio/mpeg" ? 128 : 96
    }

    /// The link's own `expires=` (Unix time) when it has one; the CloudFront-signed MP3 links last about as long.
    static func expiry(of url: URL) -> Date {
        let expires = URLComponents(url: url, resolvingAgainstBaseURL: false)?.queryItems?
            .first { $0.name == "expires" }?.value.flatMap(TimeInterval.init)
        return expires.map { Date(timeIntervalSince1970: $0 - 60) } ?? Date().addingTimeInterval(20 * 60)
    }
}
