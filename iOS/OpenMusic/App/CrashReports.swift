import Foundation
import MetricKit
import OpenMusicCore

/// Crashes iOS reports back (MetricKit, at the next launch): what killed the app and where, into the diagnostics log,
/// so a crash can be found from the log the listener shares.
final class CrashReports: NSObject, MXMetricManagerSubscriber {
    static let shared = CrashReports()

    func start() {
        MXMetricManager.shared.add(self)
        // Payloads that arrived before this launch subscribed.
        didReceive(MXMetricManager.shared.pastDiagnosticPayloads)
    }

    nonisolated func didReceive(_ payloads: [MXDiagnosticPayload]) {
        for payload in payloads {
            for crash in payload.crashDiagnostics ?? [] {
                var parts: [String] = []
                if let type = crash.exceptionType { parts.append("exception \(type)") }
                if let code = crash.exceptionCode { parts.append("code \(code)") }
                if let signal = crash.signal { parts.append("signal \(signal)") }
                if let reason = crash.terminationReason { parts.append(reason) }
                if let message = crash.exceptionReason?.composedMessage { parts.append(message) }
                parts.append("version \(crash.applicationVersion)")
                diag("crash", "\(payload.timeStampEnd.formatted(date: .abbreviated, time: .standard)): " + parts.joined(separator: ", "))
                for line in Self.frames(crash.callStackTree.jsonRepresentation()).prefix(24) { diag("crash", line) }
            }
        }
    }

    /// The crashed thread's frames as "binary +offset", innermost first.
    nonisolated static func frames(_ json: Data) -> [String] {
        guard let root = try? JSONSerialization.jsonObject(with: json) as? [String: Any],
              let stacks = root["callStacks"] as? [[String: Any]] else { return [] }
        let crashed = stacks.first { ($0["threadAttributed"] as? Bool) == true } ?? stacks.first
        var out: [String] = []
        var frame = (crashed?["callStackRootFrames"] as? [[String: Any]])?.first
        while let current = frame {
            let binary = current["binaryName"] as? String ?? "?"
            let offset = current["offsetIntoBinaryTextSegment"] as? Int ?? 0
            out.append("  \(binary) +0x\(String(offset, radix: 16))")
            frame = (current["subFrames"] as? [[String: Any]])?.first
        }
        return out
    }
}
