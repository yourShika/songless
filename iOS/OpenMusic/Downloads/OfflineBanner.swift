import SwiftUI

/// A small pill at the top of every tab while the phone has no connection: says what still works and opens the
/// downloads. It slides away by itself when the connection is back.
struct OfflineBanner: ViewModifier {
    @Environment(AppModel.self) private var model

    func body(content: Content) -> some View {
        let offline = model.downloads.isOffline
        content
            .safeAreaInset(edge: .top, spacing: 0) {
                if offline {
                    Button { model.open(.downloads) } label: {
                        HStack(spacing: 7) {
                            Image(systemName: model.downloads.savedOnly ? "arrow.down.circle" : "wifi.slash")
                                .font(.footnote.weight(.bold))
                                .foregroundStyle(.orange)
                            Text(model.downloads.savedOnly ? "Saved Only" : "Offline")
                                .font(.footnote.weight(.semibold))
                            Text("Downloaded songs still play.")
                                .font(.footnote)
                                .foregroundStyle(.secondary)
                                .lineLimit(1)
                                .minimumScaleFactor(0.8)
                            Image(systemName: "chevron.right")
                                .font(.caption2.weight(.bold))
                                .foregroundStyle(.tertiary)
                        }
                        .padding(.horizontal, 14)
                        .padding(.vertical, 8)
                        .glassEffect(.regular.tint(.orange.opacity(0.25)).interactive(), in: .capsule)
                    }
                    .buttonStyle(.plain)
                    .padding(.top, 2)
                    .padding(.bottom, 4)
                    .transition(.move(edge: .top).combined(with: .opacity))
                    .accessibilityLabel(Text("Offline"))
                    .accessibilityValue(Text("Downloaded songs still play."))
                    .accessibilityHint(Text("Shows your downloads"))
                }
            }
            .animation(.spring(response: 0.4, dampingFraction: 0.85), value: offline)
    }
}

extension View {
    func offlineBanner() -> some View { modifier(OfflineBanner()) }
}
