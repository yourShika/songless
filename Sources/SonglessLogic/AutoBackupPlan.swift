import Foundation

/// When the weekly backup is due, what its files are called and which old ones go. The apps do the writing
/// (`AutoBackup` on the iPhone, `AutoBackup` in windows/src/OpenMusic.App/Services).
/// Port: windows/src/OpenMusic.Core/Library/AutoBackupPlan.cs, with the same cases (Fixtures/auto-backup.json).
public enum AutoBackupPlan {
    /// Days between two backups.
    public static let interval: TimeInterval = 7 * 86_400
    /// The files kept in the folder, per device.
    public static let keep = 5

    /// The app a file comes from: an iPhone and a PC can share a folder (iCloud Drive) without taking each other's files.
    public enum Source: String, CaseIterable, Sendable {
        case iPhone, Windows
    }

    /// Due a week after the last one, at once when there was none, and when the last one is dated in the future (the clock
    /// was wrong).
    public static func isDue(last: Date?, now: Date) -> Bool {
        guard let last else { return true }
        let age = now.timeIntervalSince(last)
        return age >= interval || age < -3600
    }

    /// "Songless iPhone Backup 2026-12-12 18-30-05.json", in the calendar's time zone.
    public static func fileName(_ source: Source, at date: Date, calendar: Calendar = .current) -> String {
        var gregorian = Calendar(identifier: .gregorian)
        gregorian.timeZone = calendar.timeZone
        let c = gregorian.dateComponents([.year, .month, .day, .hour, .minute, .second], from: date)
        func two(_ n: Int?) -> String { let n = n ?? 0; return n < 10 ? "0\(n)" : "\(n)" }
        return "\(prefix(source))\(c.year ?? 2000)-\(two(c.month))-\(two(c.day)) \(two(c.hour))-\(two(c.minute))-\(two(c.second)).json"
    }

    /// The files this device wrote (`written`) beyond the newest `keep`. Everything else stays: a backup saved by hand, and
    /// those of another iPhone or PC that shares the folder.
    public static func surplus(_ names: [String], source: Source, written: some Sequence<String>, keep: Int = AutoBackupPlan.keep) -> [String] {
        let mine = Set(written)
        let own = names.filter { isOwn($0, source: source) && mine.contains($0) }.sorted(by: >)
        return Array(own.dropFirst(keep))
    }

    /// The names a device remembers as its own after it wrote `file` and deleted `gone`.
    public static func remembered(_ written: [String], adding file: String, without gone: [String]) -> [String] {
        Array((written.filter { $0 != file && !gone.contains($0) } + [file]).suffix(50))
    }

    static func isOwn(_ name: String, source: Source) -> Bool {
        let start = prefix(source)
        guard name.hasPrefix(start), name.hasSuffix(".json") else { return false }
        let stamp = name.dropFirst(start.count).dropLast(5)
        // "2026-12-12 18-30-05"
        let pattern = "dddd-dd-dd dd-dd-dd"
        return stamp.count == pattern.count && zip(stamp, pattern).allSatisfy { c, p in
            p == "d" ? ("0"..."9").contains(c) : c == p
        }
    }

    private static func prefix(_ source: Source) -> String { "Songless \(source.rawValue) Backup " }
}
