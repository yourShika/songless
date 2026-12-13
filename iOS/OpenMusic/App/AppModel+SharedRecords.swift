import Foundation
import OpenMusicCore
import SonglessHubKit
import UIKit

/// The app's side of `SharedRecordStore`: where its files are, how they are read and written, Private Session.
/// Windows: AppServices.SharedRecords.cs.
extension AppModel {
    func installSharedRecords() {
        sharedRecords.isPrivate = { [weak self] in self?.privateSession.isOn == true || self?.player.isPrivate == true }
        sharedRecords.onDiagnostic = { diag("files", $0) }
        // iOS may end Songless there without a word.
        let store = sharedRecords
        NotificationCenter.default.addObserver(forName: UIApplication.didEnterBackgroundNotification, object: nil, queue: .main) { _ in
            MainActor.assumeIsolated { store.flush() }
        }
    }
}

extension SharedRecordStore {
    /// One file a collection, beside mixes.json.
    static var defaultDirectory: URL {
        FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0].appendingPathComponent("OpenMusic/shared", isDirectory: true)
    }

    /// What `SafeJSONFile` said about the files at launch.
    var fileProblems: [SafeJSONFile.Problem] { problems.compactMap { $0.details as? SafeJSONFile.Problem } }
}

/// The collections' files by the app's rules: never half-written, a `.bak` beside each, a damaged one set aside.
struct SafeRecordFiles: SharedRecordFiles {
    func read<Value>(_ url: URL, decode: (Data) throws -> (value: Value, skipped: Int)) -> (value: Value?, problem: SharedFileProblem?) {
        let read = SafeJSONFile.read(url, decode: decode)
        return (read.value, read.problem.map { SharedFileProblem(savesBlocked: $0.savesBlocked, details: $0) })
    }

    func write(_ data: Data, to url: URL) throws {
        try SafeJSONFile.write(data, to: url, options: [.completeFileProtectionUntilFirstUserAuthentication])
    }
}
