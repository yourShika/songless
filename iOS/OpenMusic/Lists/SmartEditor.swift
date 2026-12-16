import OpenMusicCore
import SwiftUI

/// The rules of a smart playlist: examples to start from, the rules, the order and how many, and under it the songs they
/// find right now; how many that are stays at the bottom while the rules change. Windows: SmartPage.xaml.cs.
struct SmartEditor: View {
    /// Nil: a new playlist.
    let id: UUID?
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss

    struct Row: Identifiable, Hashable {
        let id = UUID()
        var rule: SmartRules.Rule
    }

    @State private var name = ""
    /// The name an example gave, so that another example may change it.
    @State private var named = ""
    /// Order, limit and the rest; the rules themselves are in `rows`.
    @State private var base = SmartRules()
    @State private var rows: [Row] = []
    @State private var found: [Track] = []
    @State private var isLooking = true
    @State private var artists: [String] = []
    @State private var seed = UUID()
    @State private var isSaving = false
    @State private var isReady = false

    static let kinds: [SmartRules.Kind] = [.played, .unheard, .yearAgo, .liked, .added, .artist, .title, .service, .length, .tempo, .key, .energy, .downloaded]

    private var rules: SmartRules {
        var rules = base
        rules.rules = rows.map(\.rule)
        return rules
    }

    private var isEmpty: Bool { rows.allSatisfy { !$0.rule.isComplete } }

    private struct Asked: Hashable {
        var rules: SmartRules
        /// The liked songs are still being read: what they add shows as it comes.
        var liked: Int
        var isReady: Bool
    }

    var body: some View {
        NavigationStack {
            Form {
                if id == nil { start }
                Section("Rules") {
                    Picker("Songs Must Fit", selection: $base.all) {
                        Text("All Rules").tag(true)
                        Text("Any Rule").tag(false)
                    }
                }
                ForEach($rows) { $row in
                    Section {
                        RuleFields(rule: $row.rule, artists: artists)
                        Button("Remove Rule", role: .destructive) { remove(row.id) }
                            .accessibilityLabel(Text("Remove the rule “\(SmartText.name(SmartRules.Kind(rawValue: row.rule.kind) ?? .artist))”"))
                    }
                }
                Section { Button("Add Rule", systemImage: "plus", action: add) }
                order
                songs
            }
            .navigationTitle(id == nil ? "New Smart Playlist" : "Smart Playlist")
            .navigationBarTitleDisplayMode(.inline)
            .scrollDismissesKeyboard(.interactively)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Cancel", role: .cancel) { dismiss() } }
                ToolbarItem(placement: .confirmationAction) {
                    Button(id == nil ? "Create" : "Save", action: save).disabled(isEmpty || isSaving)
                }
            }
            .safeAreaInset(edge: .bottom) { count }
        }
        .onAppear(perform: load)
        .task(id: Asked(rules: rules, liked: model.likedSongs.revision, isReady: isReady)) {
            guard isReady else { return }
            isLooking = true
            try? await Task.sleep(for: .milliseconds(300))
            guard !Task.isCancelled else { return }
            let songs = await model.lists.smart.preview(rules, seed: seed)
            guard !Task.isCancelled else { return }
            found = songs
            isLooking = false
        }
        .task { artists = await model.lists.smart.artists() }
    }

    // MARK: Parts

    @ViewBuilder private var start: some View {
        Section {
            TextField("Playlist Name", text: $name)
        } footer: {
            Text("The playlist fills itself with songs Songless knows: the ones you played, liked, downloaded or have in a Songless playlist.")
        }
        Section("Start From") {
            ScrollView(.horizontal) {
                HStack(alignment: .top, spacing: 10) {
                    ForEach(SmartText.examples) { example in
                        Button { take(example) } label: { ExampleCard(example: example) }
                            .buttonStyle(.plain)
                    }
                }
                .padding(.horizontal, 16)
            }
            .scrollIndicators(.hidden)
            .listRowInsets(EdgeInsets(top: 10, leading: 0, bottom: 10, trailing: 0))
        }
    }

    private var order: some View {
        Section {
            Picker("Order", selection: $base.order) {
                ForEach(SmartRules.Order.allCases, id: \.self) { Text(SmartText.name($0)).tag($0.rawValue) }
            }
            NumberField(label: "At Most", empty: "No Limit", value: Binding(get: { base.limit.map(Double.init) }, set: { base.limit = $0.map { Int(min($0, 100_000)) } }))
            Picker("Counted In", selection: Binding(get: { base.isInMinutes }, set: { base.unit = $0 ? "minutes" : nil })) {
                Text("Songs").tag(false)
                Text("Minutes").tag(true)
            }
        } header: {
            Text("Songs")
        } footer: {
            Text(notes.joined(separator: "\n"))
        }
    }

    private var notes: [String] {
        var notes: [String] = []
        let measured: Set<String> = [SmartRules.Kind.tempo.rawValue, SmartRules.Kind.key.rawValue, SmartRules.Kind.energy.rawValue]
        if rows.contains(where: { measured.contains($0.rule.kind) }) || base.order == SmartRules.Order.tempo.rawValue {
            notes.append(String(localized: "Songless knows a song's tempo once Flow measured it, when it played or was downloaded. Nothing is loaded to measure it.", bundle: .app))
        }
        if rows.contains(where: { $0.rule.kind == SmartRules.Kind.energy.rawValue }) {
            notes.append(String(localized: "Energy is a rough guess from tempo, loudness and brightness, 0 calm to 100 driving.", bundle: .app))
        }
        if rows.contains(where: { $0.rule.kind == SmartRules.Kind.added.rawValue }) || base.order == SmartRules.Order.newest.rawValue {
            notes.append(String(localized: "The services don't say when you added a song. It counts from the day Songless first saw it.", bundle: .app))
        }
        return notes
    }

    @ViewBuilder private var songs: some View {
        if !found.isEmpty {
            Section("Songs Found") {
                ForEach(found) { ListedSong(track: $0) }
            }
        }
    }

    private var count: some View {
        HStack(spacing: 10) {
            if isLooking { ProgressView().controlSize(.small) }
            Text(countText).font(.subheadline.weight(.semibold)).multilineTextAlignment(.center)
        }
        .padding(.horizontal, 18)
        .padding(.vertical, 12)
        .glassEffect()
        .padding(.bottom, 8)
        .accessibilityElement(children: .combine)
        .accessibilityAddTraits(.updatesFrequently)
    }

    private var countText: String {
        if isEmpty { return String(localized: "Add a rule to see songs here.", bundle: .app) }
        if found.isEmpty { return isLooking ? String(localized: "Songs Found", bundle: .app) : String(localized: "No song fits right now.", bundle: .app) }
        let songs = String(localized: "\(found.count) songs", bundle: .app)
        let length = Duration.seconds(found.reduce(0) { $0 + ($1.duration ?? 0) })
            .formatted(.units(allowed: [.hours, .minutes], width: .abbreviated).locale(AppLanguage.locale))
        return String(localized: "Finds now: \(songs + ", " + length)", bundle: .app)
    }

    // MARK: Changing

    private func load() {
        guard !isReady else { return }
        if let id, let known = model.lists.smart.rules(of: id) {
            seed = id
            show(known)
        } else {
            take(SmartText.examples[0])
        }
        isReady = true
    }

    private func show(_ rules: SmartRules) {
        base = rules
        base.rules = []
        rows = rules.rules.map { Row(rule: $0) }
    }

    /// Starts over from an example; the name follows, unless the listener wrote one.
    private func take(_ example: SmartText.Example) {
        show(example.rules)
        guard name == named || name.trimmingCharacters(in: .whitespaces).isEmpty else { return }
        name = example.title
        named = example.title
    }

    private func add() {
        let kind = Self.kinds.first { kind in !rows.contains { $0.rule.kind == kind.rawValue } } ?? .artist
        rows.append(Row(rule: RuleFields.fresh(kind)))
    }

    private func remove(_ id: UUID) { rows.removeAll { $0.id == id } }

    private func save() {
        isSaving = true
        let rules = rules
        Task {
            defer { isSaving = false }
            if let id {
                dismiss()
                return await model.lists.smart.set(rules, for: id)
            }
            let title = name.trimmingCharacters(in: .whitespaces)
            guard let mix = await model.lists.smart.create(title: title.isEmpty ? named : title, rules: rules, seed: seed) else {
                return model.show(AppModel.Toast(text: String(localized: "There is no room for more smart playlists.", bundle: .app), symbol: "exclamationmark.triangle.fill"))
            }
            dismiss()
            model.open(.mix(mix.id))
        }
    }
}

private struct ExampleCard: View {
    let example: SmartText.Example
    @ScaledMetric(relativeTo: .subheadline) private var width: CGFloat = 190

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Image(systemName: example.symbol).font(.title3).foregroundStyle(.tint).accessibilityHidden(true)
            Text(example.title).font(.subheadline.weight(.semibold))
            Text(example.detail).font(.footnote).foregroundStyle(.secondaryText)
        }
        .multilineTextAlignment(.leading)
        .frame(width: min(width, 300), alignment: .topLeading)
        .frame(maxHeight: .infinity, alignment: .topLeading)
        .padding(12)
        .background(.quaternary.opacity(0.6), in: .rect(cornerRadius: 12))
        .contentShape(.rect)
        .accessibilityElement(children: .combine)
    }
}

/// One rule: what it is about, and the fields that go with that.
private struct RuleFields: View {
    @Binding var rule: SmartRules.Rule
    let artists: [String]
    @Environment(AppModel.self) private var model
    @FocusState private var isTyping: Bool

    /// A rule as it starts: it already says something, where that is possible.
    static func fresh(_ kind: SmartRules.Kind) -> SmartRules.Rule {
        switch kind {
        case .played, .unheard, .added: .init(kind, days: 30)
        case .yearAgo: .init(kind, days: 3)
        case .service: .init(kind, text: ProviderID.youtubeMusic.rawValue)
        case .tempo: .init(kind, from: 100, to: 130)
        case .key: .init(kind, text: "8A")
        case .energy: .init(kind, from: 60, to: 100)
        case .length: .init(kind, from: 120, to: 300)
        case .liked, .downloaded, .artist, .title: .init(kind)
        }
    }

    private var kind: SmartRules.Kind { SmartRules.Kind(rawValue: rule.kind) ?? .artist }

    var body: some View {
        Picker("Rule", selection: Binding(get: { kind }, set: { if $0 != kind { rule = Self.fresh($0) } })) {
            ForEach(SmartEditor.kinds, id: \.self) { Text(SmartText.name($0)).tag($0) }
        }
        switch kind {
        case .played:
            choice("How Often", yes: "At Least", no: "Fewer Than")
            NumberField(label: "Times", value: Binding(get: { Double(rule.count ?? 1) }, set: { rule.count = $0.map { Int(min($0, 10_000)) } }))
            days("In the Last Days", empty: "Ever")
        case .unheard:
            days("Days")
        case .yearAgo:
            choice("Condition", yes: "Yes", no: "No")
            days("Days Before and After")
        case .added:
            choice("When", yes: "In the Last", no: "Longer Ago Than")
            days("Days")
        case .liked, .downloaded:
            choice("Condition", yes: "Yes", no: "No")
        case .artist, .title:
            choice("Condition", yes: "Contains", no: "Doesn't Contain")
            TextField(kind == .artist ? "Artist" : "Words", text: Binding(get: { rule.text ?? "" }, set: { rule.text = $0 }))
                .autocorrectionDisabled()
                .focused($isTyping)
            if kind == .artist, isTyping {
                ForEach(suggestions, id: \.self) { artist in
                    Button(artist) {
                        rule.text = artist
                        isTyping = false
                    }
                }
            }
        case .service:
            choice("Condition", yes: "Is", no: "Is Not")
            Picker("Service", selection: Binding(get: { rule.text ?? "" }, set: { rule.text = $0 })) {
                ForEach(ProviderID.allCases, id: \.self) { Text(verbatim: $0.displayName).tag($0.rawValue) }
            }
        case .length:
            NumberField(label: "From (Minutes)", empty: "Any", value: minutes(\.from))
            NumberField(label: "To (Minutes)", empty: "Any", value: minutes(\.to))
        case .tempo:
            NumberField(label: "From (BPM)", empty: "Any", value: $rule.from)
            NumberField(label: "To (BPM)", empty: "Any", value: $rule.to)
        case .key:
            choice("Condition", yes: "Is", no: "Is Not")
            Picker("Key", selection: Binding(get: { SongTraits.key(camelot: rule.text ?? "") ?? 7 }, set: { rule.text = SongTraits.camelot($0) })) {
                ForEach(0..<24, id: \.self) { Text(verbatim: SmartText.keyName($0)).tag($0) }
            }
            if rule.not != true {
                Toggle("Also Keys That Go With It", isOn: Binding(get: { rule.count == 1 }, set: { rule.count = $0 ? 1 : nil }))
            }
        case .energy:
            NumberField(label: "From (0–100)", empty: "Any", value: $rule.from)
            NumberField(label: "To (0–100)", empty: "Any", value: $rule.to)
        }
    }

    private var suggestions: [String] {
        let typed = (rule.text ?? "").trimmingCharacters(in: .whitespaces)
        guard !typed.isEmpty else { return [] }
        return Array(artists.lazy.filter { $0 != typed && $0.localizedStandardContains(typed) }.prefix(5))
    }

    private func choice(_ label: LocalizedStringKey, yes: LocalizedStringKey, no: LocalizedStringKey) -> some View {
        Picker(label, selection: Binding(get: { rule.not == true }, set: { rule.not = $0 ? true : nil })) {
            Text(yes).tag(false)
            Text(no).tag(true)
        }
    }

    private func days(_ label: LocalizedStringKey, empty: LocalizedStringKey = "") -> some View {
        NumberField(label: label, empty: empty, value: Binding(get: { rule.days.map(Double.init) }, set: { rule.days = $0.map { Int(min($0, 3650)) } }))
    }

    private func minutes(_ field: WritableKeyPath<SmartRules.Rule, Double?>) -> Binding<Double?> {
        Binding(get: { rule[keyPath: field].map { ($0 / 60 * 100).rounded() / 100 } }, set: { rule[keyPath: field] = $0.map { $0 * 60 } })
    }
}

/// A number on the right of its label, taken as it is typed; empty is no number.
private struct NumberField: View {
    let label: LocalizedStringKey
    var empty: LocalizedStringKey = ""
    @Binding var value: Double?
    @State private var text = ""
    @FocusState private var isTyping: Bool

    var body: some View {
        LabeledContent {
            TextField(empty, text: $text)
                .keyboardType(.decimalPad)
                .multilineTextAlignment(.trailing)
                .focused($isTyping)
                .accessibilityLabel(Text(label))
        } label: {
            Text(label)
        }
        .contentShape(.rect)
        .onTapGesture { isTyping = true }
        .onAppear { text = written }
        .onChange(of: text) {
            let number = read
            if number != value { value = number }
        }
        .onChange(of: value) { if !isTyping { text = written } }
        .onChange(of: isTyping) { if !isTyping { text = written } }
    }

    private var written: String { value.map { SmartText.number($0) } ?? "" }

    private var read: Double? {
        let trimmed = text.trimmingCharacters(in: .whitespaces).replacingOccurrences(of: ",", with: ".")
        return Double(trimmed).flatMap { $0 >= 0 && $0.isFinite ? $0 : nil }
    }
}

/// A song in a list that only shows it: cover, title, artist and its service, with something on the right.
struct ListedSong<Trailing: View>: View {
    let track: Track
    @ViewBuilder let trailing: Trailing

    var body: some View {
        HStack(spacing: 12) {
            ArtworkView(artwork: track.artwork, points: 44).frame(width: 44, height: 44).clipShape(.rect(cornerRadius: 6)).accessibilityHidden(true)
            VStack(alignment: .leading, spacing: 2) {
                Text(track.displayTitle).lineLimit(1)
                HStack(spacing: 5) {
                    ServiceTag(provider: track.provider)
                    Text(track.artistLine).font(.subheadline).foregroundStyle(.secondaryText).lineLimit(1)
                }
            }
            Spacer(minLength: 4)
            trailing
        }
        .accessibilityElement(children: .combine)
    }
}

extension ListedSong where Trailing == EmptyView {
    init(track: Track) { self.init(track: track) { EmptyView() } }
}

/// A song with a check in front; the whole row switches it.
struct CheckedSong: View {
    let track: Track
    var note = ""
    @Binding var isOn: Bool

    var body: some View {
        Button { isOn.toggle() } label: {
            HStack(spacing: 12) {
                Image(systemName: isOn ? "checkmark.circle.fill" : "circle")
                    .font(.title3)
                    .foregroundStyle(isOn ? AnyShapeStyle(.tint) : AnyShapeStyle(.secondaryText))
                ListedSong(track: track) {
                    if !note.isEmpty { Text(note).font(.caption).foregroundStyle(.secondaryText).multilineTextAlignment(.trailing) }
                }
            }
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(isOn ? .isSelected : [])
    }
}
