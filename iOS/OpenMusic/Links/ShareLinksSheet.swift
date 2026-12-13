import OpenMusicCore
import SwiftUI
import UIKit

/// Links for All Services: a song's or an album's page on its own service at once, the matching ones on the others as
/// they're found, and a songless:// link that plays it. One by one, or all in one text. A link that may be another recording
/// says so, here and in the text. A playlist has its own page and the songless:// link. Windows: ShareLinksDialog.cs.
struct ShareLinksSheet: View {
    let item: MediaItem
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var answers: [ProviderID: Answer] = [:]

    enum Answer {
        case looking, found(ShareLinks.Link), missing, noPage, signIn, failed
    }

    private var own: ProviderID { ServicePages.ownService(of: item) }

    /// The services with a row: the item's own, then the others that can be searched (not for a playlist: it is only on one).
    private var services: [ProviderID] {
        if case .playlist = item { return [own] }
        return [own] + model.providers.filter { $0.id != own && $0.capabilities.contains(.search) }.map(\.id)
    }

    private var links: [ShareLinks.Link] {
        services.compactMap { if case .found(let link) = answers[$0] { link } else { nil } }
    }

    private var artists: [ArtistRef] {
        switch item {
        case .track(let track): track.artists
        case .album(let album): album.artists
        case .playlist, .artist: []
        }
    }

    private var title: String {
        let name = if case .track(let track) = item { track.displayTitle } else { item.title }
        return artists.isEmpty ? name : name + " – " + artists.map(\.name).joined(separator: ", ")
    }

    /// Of the item's own page, else of the first copy found.
    private var songless: String? {
        guard let link = links.first else { return nil }
        if case .found = answers[own] {} else {
            if case .looking = answers[own] { return nil }
        }
        let name = if case .track(let track) = item { track.displayTitle } else { item.title }
        let words: String = if case .playlist = item { "" } else { ([name] + artists.prefix(1).map(\.name)).joined(separator: " ") }
        return ShareLinks.songless(for: link.url, words: words)
    }

    private var all: String {
        ShareLinks.text(title: title, links: links, songless: songless, unsure: String(localized: "not certain", bundle: .app))
    }

    var body: some View {
        NavigationStack {
            List {
                Section {
                    ForEach(services, id: \.self) { service in row(service) }
                    songlessRow
                } header: {
                    Text(verbatim: title).textCase(nil).lineLimit(2)
                } footer: {
                    if case .playlist = item { Text("A playlist is only on its own service. Convert Playlist makes a copy on another one.") }
                }
                Section {
                    Button("Copy All Links", systemImage: "doc.on.doc") { copy(all, says: String(localized: "All links copied", bundle: .app)) }
                    ShareLink(item: all, subject: Text(verbatim: title), preview: SharePreview(title)) { Label("Share…", systemImage: "square.and.arrow.up") }
                }
                .disabled(links.isEmpty)
            }
            .navigationTitle("Links for All Services")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .confirmationAction) { Button("Done") { dismiss() } } }
        }
        .presentationDetents([.medium, .large])
        .task {
            for service in services where answers[service] == nil { look(service) }
        }
    }

    private func row(_ service: ProviderID) -> some View {
        HStack(spacing: 12) {
            ServiceMark(id: service)
            VStack(alignment: .leading, spacing: 2) {
                Text(verbatim: service.displayName)
                line(answers[service] ?? .looking, service)
                    .font(.footnote)
                    .foregroundStyle(.secondaryText)
            }
            Spacer(minLength: 8)
            switch answers[service] ?? .looking {
            case .looking: ProgressView()
            case .found(let link): buttons(link.url, name: service.displayName) { model.copyLink(link.url) }
            case .failed: Button("Try Again") { look(service) }.buttonStyle(.borderless).frame(minHeight: 44)
            case .missing, .noPage, .signIn: EmptyView()
            }
        }
        .frame(minHeight: 44)
    }

    @ViewBuilder
    private func line(_ answer: Answer, _ service: ProviderID) -> some View {
        switch answer {
        case .looking: Text("Looking for the link…")
        case .found(let link):
            Text(verbatim: link.url.absoluteString).lineLimit(1).truncationMode(.middle)
            if !link.isSure { Label("May be another recording", systemImage: "questionmark.circle") }
        case .missing: Text("Not found.")
        case .noPage: Text("It has no page of its own.")
        case .signIn: Text("Sign in to \(service.displayName) in Settings to find its link.")
        case .failed: Text("Couldn't ask this service.")
        }
    }

    @ViewBuilder
    private var songlessRow: some View {
        if let songless {
            HStack(spacing: 12) {
                Image(systemName: "play.fill")
                    .foregroundStyle(Color.onAccent)
                    .frame(width: 30, height: 30)
                    .background(Color.songless, in: .rect(cornerRadius: 7))
                    .accessibilityHidden(true)
                VStack(alignment: .leading, spacing: 2) {
                    Text(verbatim: "Songless")
                    Text("Plays it at once, on any device with Songless").font(.footnote).foregroundStyle(.secondaryText)
                }
                Spacer(minLength: 8)
                if let url = URL(string: songless) {
                    buttons(url, name: "Songless") { copy(songless, says: String(localized: "Link Copied", bundle: .app)) }
                }
            }
            .frame(minHeight: 44)
        }
    }

    private func buttons(_ url: URL, name: String, copy: @escaping () -> Void) -> some View {
        HStack(spacing: 4) {
            Button(action: copy) { Image(systemName: "doc.on.doc").frame(width: 44, height: 44).contentShape(.rect) }
                .accessibilityLabel(Text("Copy Link: \(name)"))
            ShareLink(item: url, subject: Text(verbatim: title)) { Image(systemName: "square.and.arrow.up").frame(width: 44, height: 44).contentShape(.rect) }
                .accessibilityLabel(Text("Share Link: \(name)"))
        }
        .buttonStyle(.borderless)
    }

    private func copy(_ text: String, says: String) {
        UIPasteboard.general.string = text
        UINotificationFeedbackGenerator().notificationOccurred(.success)
        model.show(AppModel.Toast(text: says, symbol: "link"))
    }

    private func look(_ service: ProviderID) {
        answers[service] = .looking
        Task {
            do {
                if service == own {
                    let page = try await ServicePages.own(item, model: model)
                    answers[service] = page.map { .found(ShareLinks.Link(service: service, url: $0)) } ?? .noPage
                } else if let provider = model.browseProviders(.search).first(where: { $0.id == service }) {
                    answers[service] = try await ServicePages.find(item, on: provider, model: model).map(Answer.found) ?? .missing
                } else {
                    answers[service] = .signIn
                }
            } catch {
                answers[service] = .failed
            }
        }
    }
}

/// The sheet, on the root and in Now Playing; it shows on the one in front (`nowPlayingCardSheet` puts it there).
struct ShareLinksHost: ViewModifier {
    let inNowPlaying: Bool
    @Environment(AppModel.self) private var model

    func body(content: Content) -> some View {
        let active = model.isNowPlayingPresented == inNowPlaying
        content.sheet(item: Binding(get: { active ? model.linksItem : nil }, set: { model.linksItem = $0 })) { item in
            ShareLinksSheet(item: item)
                .sheetToasts(givesWay: true)
                .environment(\.locale, model.locale)
        }
    }
}
