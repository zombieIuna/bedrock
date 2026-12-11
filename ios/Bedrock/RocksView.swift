import SwiftUI
import UIKit

struct RocksView: View {
    @EnvironmentObject var m: AppModel
    @State private var query = ""
    var rocks: [Rock] {
        let q = query.lowercased()
        return m.state.rocks.filter { $0.replacedBy == nil || !q.isEmpty }.filter { r in
            q.isEmpty || [r.name, r.id, r.plainSha256, r.game?.title, r.description].compactMap { $0?.lowercased() }.contains { $0.contains(q) }
        }
    }
    var body: some View {
        NavigationStack {
            List {
                ForEach(rocks) { r in NavigationLink { RockDetail(r: r) } label: { RockRow(r: r) } }
                if rocks.isEmpty {
                    ContentUnavailableView(m.state.link == nil ? "Not paired" : m.state.rocks.isEmpty ? "No rocks yet" : "Nothing matches", systemImage: "cube",
                        description: Text(m.state.link == nil ? "Pair with Bedrock on your PC to see everything you've locked, with its hashes and share links." : "Rocks you lock on the PC show up here."))
                        .listRowBackground(Color.clear)
                }
            }
            .listStyle(.insetGrouped)
            .searchable(text: $query, prompt: "Name, game or hash")
            .refreshable { await m.sync() }
            .navigationTitle("Rocks")
            .toolbar { ToolbarItem(placement: .topBarLeading) { SyncBadge() } }
        }
    }
}

struct RockRow: View {
    let r: Rock
    var body: some View {
        HStack(spacing: 12) {
            Image(systemName: r.game != nil ? "film" : r.kind == "folder" ? "folder" : "doc")
                .font(.system(size: 18)).frame(width: 36, height: 36)
                .background(RoundedRectangle(cornerRadius: 9).fill(Theme.accent.opacity(0.16))).foregroundStyle(Theme.accent2)
            VStack(alignment: .leading, spacing: 3) {
                Text(r.name ?? "rock").font(.body.weight(.semibold)).lineLimit(1)
                Text([r.game?.title, fmtBytes(r.size), String(r.id.prefix(12)) + "…"].compactMap { $0 }.joined(separator: " · "))
                    .font(.caption).foregroundStyle(.secondary).lineLimit(1)
            }
            Spacer()
            if r.verdict != nil { Circle().fill(Theme.verdict(r.verdict)).frame(width: 8, height: 8) }
        }
    }
}

struct HashRow: View {
    let label: String; let value: String
    @State private var copied = false
    var body: some View {
        Button {
            UIPasteboard.general.setItems([[UIPasteboard.typeAutomatic: value]], options: [.expirationDate: Date().addingTimeInterval(120)])
            copied = true; DispatchQueue.main.asyncAfter(deadline: .now() + 1.4) { copied = false }
        } label: {
            VStack(alignment: .leading, spacing: 4) {
                HStack { Text(label).font(.caption).foregroundStyle(.secondary); Spacer(); Image(systemName: copied ? "checkmark" : "doc.on.doc").font(.caption).foregroundStyle(copied ? Theme.good : .secondary) }
                Text(value).font(.system(.footnote, design: .monospaced)).foregroundStyle(.primary).multilineTextAlignment(.leading)
            }
        }.buttonStyle(.plain)
    }
}

struct RockDetail: View {
    let r: Rock
    var body: some View {
        List {
            Section {
                VStack(alignment: .leading, spacing: 6) {
                    Text(r.name ?? "rock").font(.title2.bold())
                    Text((r.collection ?? "files").replacingOccurrences(of: "/", with: " / ")).font(.footnote).foregroundStyle(.secondary)
                }.listRowBackground(Color.clear)
            }
            Section("Hashes") {
                HashRow(label: "Rock ID (SHA-256 of the .rock)", value: r.id)
                if let p = r.plainSha256 { HashRow(label: "Original SHA-256", value: p) }
            }
            Section("Details") {
                LabeledContent("Size", value: "\(fmtBytes(r.size)) → \(fmtBytes(r.rockSize)) locked")
                if let c = r.created { LabeledContent("Locked", value: c.replacingOccurrences(of: "T", with: " ")) }
                if let c = r.chain { LabeledContent("Chain", value: c) }
                if let l = r.layers, !l.isEmpty { LabeledContent("Ciphers", value: l.joined(separator: " + ")) }
                if let t = r.tsaTime { LabeledContent("Trusted time", value: t) }
            }
            if let g = r.game {
                Section("Game") {
                    LabeledContent("Game", value: g.title ?? "")
                    if let mo = g.mode { LabeledContent("Mode", value: mo) }
                    if let v = g.version { LabeledContent("Version", value: v) }
                    if let v = r.verdictText {
                        Label(v, systemImage: r.verdict == "clean" ? "checkmark.shield" : "exclamationmark.triangle").foregroundStyle(Theme.verdict(r.verdict))
                    }
                    ForEach(r.flags ?? [], id: \.self) { Text($0).font(.footnote).foregroundStyle(.secondary) }
                    ForEach(r.markers ?? [], id: \.self) { mk in HStack { Text(timecode(mk.t)).font(.system(.footnote, design: .monospaced)).foregroundStyle(Theme.accent2); Text(mk.text ?? "") .font(.footnote) } }
                }
            }
            if let d = r.description, !d.isEmpty { Section("Description") { Text(d) } }
            Section("Stored on") {
                ForEach(Array((r.places ?? []).enumerated()), id: \.offset) { _, p in
                    VStack(alignment: .leading, spacing: 6) {
                        Label(p.`where` ?? "?", systemImage: p.`where` == "PC" ? "desktopcomputer" : "cloud")
                        if let u = p.url {
                            HStack {
                                Text(u).font(.system(.caption, design: .monospaced)).lineLimit(1).truncationMode(.middle)
                                Spacer()
                                Button { UIPasteboard.general.string = u } label: { Image(systemName: "doc.on.doc") }.buttonStyle(.borderless)
                            }
                            SafetyChip(level: p.level)
                        } else { Text("No share link yet - make one on the PC.").font(.caption).foregroundStyle(.secondary) }
                    }.padding(.vertical, 2)
                }
            }
        }
        .navigationBarTitleDisplayMode(.inline)
    }
}

struct SafetyChip: View {
    let level: String?
    var body: some View {
        let (t, c, i) = level == "safe" ? ("Safe to share", Theme.good, "checkmark.shield") : level == "unsafe" ? ("Shows your identity", Theme.bad, "exclamationmark.shield") : ("Check before sharing", Theme.warn, "shield")
        Label(t, systemImage: i).font(.caption.weight(.semibold)).padding(.horizontal, 8).padding(.vertical, 4)
            .background(Capsule().fill(c.opacity(0.15))).foregroundStyle(c)
    }
}
