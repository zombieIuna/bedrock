import SwiftUI

// Game recordings from every linked PC: grouped by game, with their hashes and the verified-session app list.
// The videos stay on the PCs; pictures come through the pinned link.
struct GameGroup: Identifiable { let id: String; let game: String; let account: String?; let list: [GameSession] }

struct GamesView: View {
    @EnvironmentObject var m: AppModel
    @State private var query = ""
    var sessions: [GameSession] {
        let all = (m.state.sessions ?? []).sorted { ($0.started ?? $0.created ?? "") < ($1.started ?? $1.created ?? "") } // oldest first, like on the PC
        guard !query.isEmpty else { return all }
        let q = query.lowercased()
        return all.filter { s in
            let fields: [String?] = [s.game?.name, s.title, s.pc, s.sha256, s.metaSha256, s.game?.placeId.map { String($0) }]
            return fields.compactMap { $0 }.contains { $0.lowercased().contains(q) }
        }
    }
    var groups: [GameGroup] {
        var order: [String] = []; var by: [String: [GameSession]] = [:]
        // one section per game and account (accounts are told apart by their keyed hash, so renames don't split them)
        for s in sessions { let k = "\(s.game?.name ?? "Desktop")|\(s.account ?? "")"; if by[k] == nil { order.append(k) }; by[k, default: []].append(s) }
        let named = order.sorted { $0.lowercased() < $1.lowercased() }
        return named.map { k in
            let list = by[k] ?? []; let acc = list.first?.account
            let label = acc == nil ? nil : (list.first { $0.username != nil }?.username ?? "Account " + String(acc!.prefix(6)).uppercased())
            return GameGroup(id: k, game: list.first?.game?.name ?? "Desktop", account: label, list: list)
        }
    }
    var body: some View {
        NavigationStack {
            List {
                ForEach(groups) { g in
                    Section {
                        ForEach(g.list, id: \.key) { s in
                            NavigationLink { SessionDetail(s: s) } label: { SessionRow(s: s) }
                        }
                    } header: {
                        HStack(spacing: 8) {
                            GameIcon(universe: g.list.first?.game?.universeId, size: 22)
                            Text(g.game)
                            if let a = g.account { Text("· \(a)").foregroundStyle(.secondary) }
                            Spacer()
                            Text("\(g.list.count) · \(timecode(g.list.reduce(0.0) { $0 + ($1.duration ?? 0) }))").font(.caption2)
                        }
                    }
                }
            }
            .overlay {
                if sessions.isEmpty {
                    ContentUnavailableView(m.links.isEmpty ? "Not paired" : query.isEmpty ? "No recordings yet" : "Nothing matches", systemImage: "gamecontroller",
                        description: Text(m.links.isEmpty ? "Pair with Bedrock on your PC to see your game recordings and their hashes." : "Recordings made with Bedrock on your PCs show up here, with their hashes."))
                }
            }
            .searchable(text: $query, prompt: "Game, place id or hash")
            .refreshable { await m.sync() }
            .navigationTitle("Games")
            .toolbar { ToolbarItem(placement: .topBarTrailing) { SyncBadge() } }
        }
    }
}

struct SessionThumb: View {
    let data: Data?
    var body: some View {
        if let data, let img = UIImage(data: data) {
            Image(uiImage: img).resizable().scaledToFill()
        } else {
            ZStack { Color.gray.opacity(0.2); Image(systemName: "film").foregroundStyle(.secondary) }
        }
    }
}

struct GameIcon: View {
    @EnvironmentObject var m: AppModel
    let universe: Int64?
    var size: CGFloat = 22
    var body: some View {
        Group {
            if let u = universe, let d = m.state.thumbs?["icon:\(u)"], let img = UIImage(data: d) {
                Image(uiImage: img).resizable().scaledToFill()
            } else {
                ZStack { Theme.accent.opacity(0.16); Image(systemName: "gamecontroller.fill").font(.system(size: size * 0.5)).foregroundStyle(Theme.accent2) }
            }
        }
        .frame(width: size, height: size)
        .clipShape(RoundedRectangle(cornerRadius: size * 0.25, style: .continuous))
    }
}

struct SessionRow: View {
    @EnvironmentObject var m: AppModel
    let s: GameSession
    var body: some View {
        HStack(spacing: 12) {
            ZStack(alignment: .bottomTrailing) {
                SessionThumb(data: m.state.thumbs?[s.key])
                    .frame(width: 96, height: 54)
                    .clipShape(RoundedRectangle(cornerRadius: 8, style: .continuous))
                Text(timecode(s.duration ?? 0))
                    .font(.system(size: 10, weight: .semibold, design: .monospaced))
                    .padding(.horizontal, 4).padding(.vertical, 1)
                    .background(RoundedRectangle(cornerRadius: 4).fill(Color.black.opacity(0.7)))
                    .foregroundStyle(.white).padding(3)
            }
            VStack(alignment: .leading, spacing: 3) {
                HStack(spacing: 5) {
                    Text(s.title ?? s.modeName).font(.subheadline.weight(.semibold)).lineLimit(1)
                    if s.mode == "prerecord" { Image(systemName: "checkmark.shield.fill").font(.caption).foregroundStyle(Theme.good) }
                }
                Text(shortDate(s.started ?? s.created)).font(.caption).foregroundStyle(.secondary)
                if m.links.count > 1 { Label(s.pc ?? "PC", systemImage: "desktopcomputer").font(.caption2).foregroundStyle(.tertiary) }
            }
        }
        .padding(.vertical, 2)
    }
}

struct SessionDetail: View {
    @EnvironmentObject var m: AppModel
    let s: GameSession
    var subtitle: String {
        var parts: [String] = []
        if let p = s.game?.platform { parts.append(p) }
        if let v = s.game?.version { parts.append(v) }
        if let c = s.game?.creator { parts.append("by " + c) }
        return parts.joined(separator: " · ")
    }
    var body: some View {
        List {
            Section {
                SessionThumb(data: m.state.thumbs?[s.key])
                    .aspectRatio(16.0 / 9.0, contentMode: .fit)
                    .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
                    .listRowInsets(EdgeInsets())
                    .listRowBackground(Color.clear)
            }
            Section {
                HStack(spacing: 12) {
                    GameIcon(universe: s.game?.universeId, size: 44)
                    VStack(alignment: .leading, spacing: 2) {
                        Text(s.game?.name ?? "Desktop").font(.headline)
                        if !subtitle.isEmpty { Text(subtitle).font(.caption).foregroundStyle(.secondary) }
                    }
                    Spacer()
                    Text(s.modeName).font(.caption.weight(.semibold))
                        .padding(.horizontal, 8).padding(.vertical, 3)
                        .background(Capsule().fill((s.mode == "prerecord" ? Theme.good : Theme.accent).opacity(0.18)))
                        .foregroundStyle(s.mode == "prerecord" ? Theme.good : Theme.accent2)
                }
                if let pid = s.game?.placeId { LabeledContent("Place id", value: String(pid)) }
                LabeledContent("Recorded", value: shortDate(s.started ?? s.created))
                LabeledContent("Length", value: timecode(s.duration ?? 0))
                LabeledContent("Size", value: fmtBytes(s.size))
                LabeledContent("On", value: s.pc ?? "PC")
                if let u = s.username { LabeledContent("Player", value: u) }
                if let d = s.description, !d.isEmpty { Text(d).font(.callout) }
            }
            Section {
                SessionHash(label: "Video SHA-256", value: s.sha256)
                SessionHash(label: "Info file SHA-256", value: s.metaSha256)
                SessionHash(label: "Place id SHA-256", value: s.game?.placeIdSha256)
                SessionHash(label: "Player (hashed)", value: s.usernameSha256)
            } header: { Text("Hashes") } footer: {
                Text("The video stays on \(s.pc ?? "the PC"). Anyone with a copy can check it against the video hash.")
            }
            if let p = s.ping {
                Section {
                    if let a = p.avg { LabeledContent("Average", value: "\(Int(a)) ms") }
                    if let v = p.p95 { LabeledContent("Typical worst (95%)", value: "\(Int(v)) ms") }
                    if let lo = p.min, let hi = p.max { LabeledContent("Best / worst", value: "\(Int(lo)) / \(Int(hi)) ms") }
                    LabeledContent("Lost", value: String(format: "%.1f%%", p.loss ?? 0))
                    let spikes = p.spikes ?? []
                    if spikes.isEmpty { Text("No spikes.").foregroundStyle(Theme.good) }
                    ForEach(Array(spikes.enumerated()), id: \.offset) { _, k in
                        HStack {
                            Text(timecode(k.t ?? 0)).font(.caption.monospaced()).foregroundStyle(.secondary).frame(width: 56, alignment: .leading)
                            Text(k.lost == true ? "lost" : "\(Int(k.ms ?? 0)) ms").foregroundStyle(k.lost == true ? Theme.bad : Theme.warn)
                            Spacer()
                            if (k.len ?? 2) > 2 { Text("\(Int(k.len ?? 0)) s").font(.caption).foregroundStyle(.tertiary) }
                        }
                    }
                } header: { Text("Connection") } footer: {
                    Text(p.target == "Roblox game server" ? "Measured every 2 s to the Roblox game server." : "Measured every 2 s to the internet (1.1.1.1).")
                }
            }
            if let it = s.integrity {
                let apps = (it.snapshot ?? []).filter { $0.windows != true }
                Section {
                    ForEach(Array(apps.enumerated()), id: \.offset) { _, p in
                        HStack {
                            Text(p.name ?? "").font(.subheadline)
                            Spacer()
                            Text(p.signed == false ? "\(p.publisher ?? "unknown") · not signed" : (p.publisher ?? ""))
                                .font(.caption).foregroundStyle(p.signed == false ? Theme.warn : Color.secondary).lineLimit(1)
                        }
                    }
                } header: { Text("Running when recording started") } footer: {
                    Text("+ \((it.snapshot ?? []).count - apps.count) Windows processes · apps hash \(String((it.snapshotSha256 ?? "").prefix(16)))…")
                }
                Section("Started or stopped during the session") {
                    let ev = it.events ?? []
                    if ev.isEmpty { Text("Nothing.").foregroundStyle(.secondary) }
                    ForEach(Array(ev.enumerated()), id: \.offset) { _, e in
                        HStack {
                            Text(timecode(e.t ?? 0)).font(.caption.monospaced()).foregroundStyle(.secondary).frame(width: 48, alignment: .leading)
                            Text("\(e.event == "start" ? "+" : "−") \(e.name ?? "")").font(.subheadline)
                            Spacer()
                            Text(e.publisher ?? "").font(.caption).foregroundStyle(.tertiary).lineLimit(1)
                        }
                    }
                }
            }
        }
        .navigationTitle(s.title ?? s.modeName)
        .navigationBarTitleDisplayMode(.inline)
    }
}

struct SessionHash: View {
    let label: String
    let value: String?
    @State private var copied = false
    var body: some View {
        if let value, !value.isEmpty {
            Button {
                UIPasteboard.general.string = value
                copied = true
                DispatchQueue.main.asyncAfter(deadline: .now() + 1.2) { copied = false }
            } label: {
                VStack(alignment: .leading, spacing: 3) {
                    HStack { Text(label).font(.caption).foregroundStyle(.secondary); Spacer(); Image(systemName: copied ? "checkmark" : "doc.on.doc").font(.caption).foregroundStyle(copied ? Theme.good : Theme.accent2) }
                    Text(value).font(.system(.caption, design: .monospaced)).foregroundStyle(.primary).textSelection(.enabled)
                }
            }
            .buttonStyle(.plain)
        }
    }
}

/// "2026-12-11T16:06:03.06-05:00" -> "Dec 11, 2026 at 4:06 PM" (the PC's local time)
func shortDate(_ s: String?) -> String {
    guard let s, s.count >= 19 else { return s ?? "" }
    let f = DateFormatter()
    f.locale = Locale(identifier: "en_US_POSIX")
    f.dateFormat = "yyyy-MM-dd'T'HH:mm:ss"
    guard let d = f.date(from: String(s.prefix(19))) else { return s }
    return d.formatted(date: .abbreviated, time: .shortened)
}
