import Foundation

extension PlayedSongs {
    /// The kept audio of a song as a stream.
    public func stream(of track: Track) -> PlayableStream? {
        song(track).map { PlayableStream(url: $0.url, loudnessDB: $0.entry.loudnessDB, mimeType: Self.mimeType($0.url), duration: $0.entry.duration) }
    }

    private static func mimeType(_ file: URL) -> String {
        switch file.pathExtension.lowercased() {
        case "mp3": "audio/mpeg"
        case "wav": "audio/wav"
        default: "audio/mp4"
        }
    }

    /// The song's audio from another of the listener's devices, before its service is asked; nil when none has it. Any
    /// time it comes it is kept.
    public func streamFromElsewhere(_ track: Track) async -> PlayableStream? {
        guard let elsewhere, wants(track), await elsewhere(track) else { return nil }
        return stream(of: track)
    }

    /// Keeps a song that was just heard. `plan`: where its audio is, from the answer it was played from.
    @discardableResult
    public func keep(_ track: Track, cellular: Bool, plan: @escaping @Sendable () async throws -> DownloadPlan) async -> Bool {
        let kept = await keep(track) { folder in
            let plan = try await plan()
            // Characters of a file name only; YouTube's ids have no others.
            let name = track.providerID.filter { $0.isLetter || $0.isNumber || $0 == "-" || $0 == "_" } + "." + plan.fileExtension
            let file = folder.appendingPathComponent(name)
            FileManager.default.createFile(atPath: file.path, contents: nil)
            do {
                let out = try FileHandle(forWritingTo: file)
                defer { try? out.close() }
                var bytes: Int64 = 0
                for part in plan.parts {
                    var request = URLRequest(url: part.url, timeoutInterval: 60)
                    for (name, value) in part.headers { request.setValue(value, forHTTPHeaderField: name) }
                    request.allowsExpensiveNetworkAccess = cellular
                    request.allowsConstrainedNetworkAccess = cellular
                    let (data, response) = try await URLSession.shared.data(for: request)
                    guard let status = (response as? HTTPURLResponse)?.statusCode, status == 206 || (status == 200 && plan.parts.count == 1),
                          data.count > 0 else { throw URLError(.badServerResponse) }
                    try out.write(contentsOf: plan.segmented ? FragmentedMP4.strippingSegmentBoxes(data) : data)
                    bytes += Int64(data.count)
                }
                return Fetched(file: name, bytes: bytes, duration: plan.duration, loudnessDB: plan.loudnessDB)
            } catch {
                try? FileManager.default.removeItem(at: file)
                throw error
            }
        }
        if kept { diag("player", "\(track.title): kept for the next time (\(count) songs, \(totalBytes / Self.megabyte) MB)") }
        return kept
    }
}
