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
        // The track itself, fresh: its authorization expires, and signed in with Go+ it lists the full song.
        let full = try await client.track(id: id)
        guard let pick = Self.pick(full.media?.transcodings ?? []) else {
            diag("soundcloud", "no playable stream for \(id): \((full.media?.transcodings ?? []).map { "\($0.format.protocol) \($0.format.mimeType)" })")
            throw ProviderError.unplayable(String(localized: "SoundCloud has no stream this iPhone can play.", bundle: .app))
        }
        if pick.snipped == true || (full.policy == "SNIP" && pick.snipped != false) {
            diag("soundcloud", "\(id) is a Go+ preview only")
            throw ProviderError.unplayable(String(localized: "SoundCloud only has a 30-second preview of this song (Go+).", bundle: .app))
        }
        let url = try await client.streamURL(pick, trackAuthorization: full.trackAuthorization)
        let isFragmentedHLS = pick.format.protocol == "hls" && pick.format.mimeType.hasPrefix("audio/mp4")
        let stream = PlayableStream(
            url: url,
            expiresAt: Self.expiry(of: url),
            mimeType: pick.format.mimeType,
            bitrate: Self.kbps(pick) * 1000,
            duration: (full.fullDuration ?? full.duration).map { TimeInterval($0) / 1000 },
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
        let full = try await client.track(id: track.providerID)
        guard let pick = Self.pick(full.media?.transcodings ?? []) else {
            throw ProviderError.unplayable(String(localized: "SoundCloud has no stream this iPhone can play.", bundle: .app))
        }
        if pick.snipped == true || (full.policy == "SNIP" && pick.snipped != false) {
            throw ProviderError.unplayable(String(localized: "SoundCloud only has a 30-second preview of this song (Go+).", bundle: .app))
        }
        let url = try await client.streamURL(pick, trackAuthorization: full.trackAuthorization)
        let duration = (full.fullDuration ?? full.duration).map { TimeInterval($0) / 1000 }
        let mp3 = pick.format.mimeType.hasPrefix("audio/mpeg")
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

    /// The best encoding AVPlayer can play: AAC or MP3, as a plain file or unencrypted HLS. Opus (Ogg), the
    /// encrypted HLS variants and the adaptive master playlist are left out. A full song beats a preview.
    static func pick(_ transcodings: [SCTranscoding]) -> SCTranscoding? {
        let playable = transcodings.filter { t in
            guard t.format.protocol == "progressive" || t.format.protocol == "hls" else { return false }
            return t.format.mimeType.hasPrefix("audio/mpeg") || t.format.mimeType.hasPrefix("audio/mp4")
        }
        return playable.max { score($0) < score($1) }
    }

    private static func score(_ t: SCTranscoding) -> Int {
        (t.snipped == true ? 0 : 10_000) + kbps(t) * 2 + (t.format.protocol == "progressive" ? 1 : 0)
    }

    /// "aac_160k" → 160, "aac_96k" → 96; MP3 presets ("mp3_1_0") are 128 kbit/s.
    static func kbps(_ t: SCTranscoding) -> Int {
        let preset = t.preset ?? ""
        if preset.hasPrefix("aac_"), let n = Int(preset.dropFirst(4).prefix { $0.isNumber }) { return n }
        return t.format.mimeType.hasPrefix("audio/mpeg") ? 128 : 96
    }

    /// The link's own `expires=` (Unix time) when it has one; the CloudFront-signed MP3 links last about as long.
    static func expiry(of url: URL) -> Date {
        let expires = URLComponents(url: url, resolvingAgainstBaseURL: false)?.queryItems?
            .first { $0.name == "expires" }?.value.flatMap(TimeInterval.init)
        return expires.map { Date(timeIntervalSince1970: $0 - 60) } ?? Date().addingTimeInterval(20 * 60)
    }
}
