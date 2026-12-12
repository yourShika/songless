import SwiftUI
import UIKit

/// The Songless ribbon, from the app icon (a transparent PNG in the app bundle).
struct SonglessSymbol: View {
    var body: some View {
        if let image = UIImage(named: "SonglessSymbol") {
            Image(uiImage: image).resizable().scaledToFit()
        } else {
            Image(systemName: "waveform").resizable().scaledToFit().foregroundStyle(Color.songless)
        }
    }
}

/// Covers the app from launch until Home has its shelves, then opens into it: the ribbon grows and fades while
/// the page underneath comes forward. Lifts after about 1.5 seconds at the latest: Home then shows the shape of its
/// shelves (`HomeSkeleton`) until they are there. With Reduce Motion it stays still and only fades.
struct LaunchCurtain: View {
    let ready: Bool
    /// Seconds it stays at most, and at least (to be seen as a moment, not a flash).
    private static let longest = 1.5, shortest = 0.7
    @Environment(\.accessibilityReduceMotion) private var reduceMotion
    @State private var lifted = false
    @State private var gone = false
    @State private var breathe = false
    @State private var shown = Date()

    var body: some View {
        if !gone {
            ZStack {
                Color.songlessDeep
                RadialGradient(colors: [Color.songlessGlow.opacity(breathe ? 0.55 : 0.3), .clear],
                               center: .center, startRadius: 10, endRadius: 360)
                VStack(spacing: 22) {
                    SonglessSymbol()
                        .frame(width: 150, height: 150)
                        .scaleEffect(reduceMotion ? 1 : lifted ? 2.6 : (breathe ? 1.04 : 0.96))
                        .rotationEffect(.degrees(reduceMotion ? 0 : breathe ? 4 : -4))
                        .shadow(color: Color.songless.opacity(0.5), radius: breathe ? 30 : 14)
                    // Thin, wide and quiet like the icon's glass ribbon, catching the same sea-green light.
                    Text(verbatim: "SONGLESS")
                        .font(.system(size: 22, weight: .ultraLight))
                        .tracking(11)
                        .foregroundStyle(LinearGradient(colors: [.white.opacity(0.95), Color.songless.opacity(0.9)],
                                                        startPoint: .leading, endPoint: .trailing))
                        .shadow(color: Color.songless.opacity(0.45), radius: 10)
                        .opacity(lifted ? 0 : 1)
                }
            }
            .ignoresSafeArea()
            .opacity(lifted ? 0 : 1)
            .allowsHitTesting(!lifted)
            .onAppear {
                guard !reduceMotion else { return }
                withAnimation(.easeInOut(duration: 1.4).repeatForever(autoreverses: true)) { breathe = true }
            }
            .task(id: ready) {
                let left = (ready ? Self.shortest : Self.longest) - Date().timeIntervalSince(shown)
                if left > 0 { try? await Task.sleep(for: .seconds(left)) }
                // Home became ready meanwhile: the task that started then goes on (also while the curtain lifts).
                guard !Task.isCancelled else { return }
                withAnimation(.easeIn(duration: 0.55)) { lifted = true }
                try? await Task.sleep(for: .seconds(0.6))
                guard !Task.isCancelled else { return }
                gone = true
            }
        }
    }
}

/// Home while it loads: the shape of its shelves, softly shimmering, instead of an empty page.
struct HomeSkeleton: View {
    @State private var phase = false
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 28) {
                ForEach(0..<4, id: \.self) { row in
                    VStack(alignment: .leading, spacing: 12) {
                        RoundedRectangle(cornerRadius: 5).frame(width: row.isMultiple(of: 2) ? 150 : 110, height: 18)
                        HStack(spacing: 12) {
                            ForEach(0..<3, id: \.self) { _ in
                                VStack(alignment: .leading, spacing: 6) {
                                    RoundedRectangle(cornerRadius: 8).frame(width: 150, height: 150)
                                    RoundedRectangle(cornerRadius: 4).frame(width: 110, height: 11)
                                    RoundedRectangle(cornerRadius: 4).frame(width: 70, height: 10)
                                }
                            }
                        }
                    }
                }
            }
            .padding(.horizontal, 20)
            .padding(.top, 8)
            .foregroundStyle(Color.songlessGlow.opacity(phase ? 0.30 : 0.14))
            .frame(maxWidth: .infinity, alignment: .leading)
        }
        .scrollDisabled(true)
        .onAppear { if !reduceMotion { withAnimation(.easeInOut(duration: 0.9).repeatForever(autoreverses: true)) { phase = true } } }
        .accessibilityLabel("Loading")
    }
}
