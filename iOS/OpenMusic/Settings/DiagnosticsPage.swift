import OpenMusicCore
import SwiftUI
import UIKit

/// Settings › Diagnostics Log: the recent log, newest at the bottom, live. Copy or share it to report a problem.
struct DiagnosticsPage: View {
    @State private var lines: [DiagnosticsLog.Line] = []
    @State private var copied = false

    var body: some View {
        ScrollViewReader { proxy in
            List {
                if lines.isEmpty {
                    Text("Nothing logged yet. Play a song, then come back.")
                        .foregroundStyle(.secondaryText)
                }
                ForEach(lines) { line in
                    Text(DiagnosticsLog.shared.render(line))
                        .font(.system(.caption2, design: .monospaced))
                        .foregroundStyle(line.area == "earlier" ? .secondaryText : .primary)
                        .textSelection(.enabled)
                        .listRowInsets(EdgeInsets(top: 3, leading: 12, bottom: 3, trailing: 12))
                        .id(line.id)
                }
            }
            .listStyle(.plain)
            .onChange(of: lines.last?.id) { _, last in
                if let last { proxy.scrollTo(last, anchor: .bottom) }
            }
        }
        .navigationTitle("Diagnostics Log")
        .navigationBarTitleDisplayMode(.inline)
        .toolbar {
            ToolbarItemGroup(placement: .primaryAction) {
                Button(copied ? "Copied" : "Copy", systemImage: copied ? "checkmark" : "doc.on.doc") {
                    UIPasteboard.general.string = DiagnosticsLog.shared.text
                    copied = true
                }
                ShareLink(item: DiagnosticsLog.shared.text) {
                    Label("Share", systemImage: "square.and.arrow.up")
                }
                Button("Clear", systemImage: "trash", role: .destructive) {
                    DiagnosticsLog.shared.clear()
                    lines = []
                }
            }
        }
        .task {
            // Live while open: new lines show up as they happen.
            while !Task.isCancelled {
                let now = DiagnosticsLog.shared.snapshot
                if now.last?.id != lines.last?.id || now.count != lines.count { lines = now }
                try? await Task.sleep(for: .seconds(1))
            }
        }
    }
}
