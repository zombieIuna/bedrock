import SwiftUI
import LocalAuthentication

struct SettingsView: View {
    @EnvironmentObject var m: AppModel
    @State private var confirmWipe = false
    var body: some View {
        NavigationStack {
            Form {
                Section {
                    ForEach(m.links, id: \.fingerprint) { l in
                        NavigationLink { PCDetail(l: l) } label: {
                            HStack(spacing: 12) {
                                Image(systemName: "desktopcomputer").font(.title3).foregroundStyle(Theme.accent2)
                                    .frame(width: 40, height: 40).background(RoundedRectangle(cornerRadius: 10).fill(Theme.accent.opacity(0.16)))
                                VStack(alignment: .leading, spacing: 2) {
                                    Text(l.pc).font(.headline)
                                    Text(m.linkErrors[l.key] ?? (l.lastSync.map { Date().timeIntervalSince($0) < 30 ? "Synced just now" : "Synced " + RelativeDateTimeFormatter().localizedString(for: $0, relativeTo: Date()) } ?? "Not synced yet"))
                                        .font(.caption).foregroundStyle(m.linkErrors[l.key] == nil ? Color.secondary : Theme.warn).lineLimit(2)
                                }
                            }
                        }
                    }
                    if !m.links.isEmpty {
                        Button { Task { await m.sync() } } label: { Label(m.syncing ? "Syncing…" : "Sync now", systemImage: "arrow.triangle.2.circlepath") }.disabled(m.syncing)
                    }
                    Button { m.showPair = true } label: { Label(m.links.isEmpty ? "Pair with your PC" : "Add another PC", systemImage: "qrcode.viewfinder") }
                } header: { Text(m.links.count > 1 ? "PCs" : "PC") } footer: {
                    Text(m.links.isEmpty ? "Open Bedrock on your PC → Devices → Pair your iPhone, then scan the code." : "Notes stay in step on every PC. A note written on one reaches the others through this phone too.")
                }

                if let bs = m.state.backups, !bs.isEmpty {
                    let list = bs.sorted { ($0.stored ?? .distantPast) > ($1.stored ?? .distantPast) }
                    Section {
                        ForEach(list) { b in
                            ShareLink(item: Disk.backup(b.id)) {
                                HStack(spacing: 12) {
                                    Image(systemName: "lock.doc").foregroundStyle(Theme.accent2)
                                    VStack(alignment: .leading, spacing: 2) {
                                        Text(b.name ?? String(b.id.prefix(16))).lineLimit(1)
                                        Text("\(b.pc ?? "PC") · \(ByteCountFormatter.string(fromByteCount: b.size ?? 0, countStyle: .file))").font(.caption).foregroundStyle(.secondary)
                                    }
                                }
                            }
                        }
                        .onDelete { ix in for i in ix { m.deleteBackup(list[i]) } }
                    } header: { Text("Recording backups on this iPhone") } footer: {
                        Text("\(list.count) encrypted .rock file\(list.count == 1 ? "" : "s"), \(ByteCountFormatter.string(fromByteCount: list.reduce(0) { $0 + ($1.size ?? 0) }, countStyle: .file)). Your PC sends recordings here when this phone has more room (it keeps 3 GB free). Each copy is checked against its hash. Tap one to save it to Files; only Bedrock with the backup password can open it.")
                    }
                }

                Section {
                    Toggle(isOn: Binding(get: { m.state.faceID }, set: { on in setFaceID(on) })) { Label("Lock with Face ID", systemImage: "faceid") }
                    Button { m.locked = true } label: { Label("Lock now", systemImage: "lock") }.disabled(!m.state.faceID)
                } header: { Text("Security") } footer: {
                    Text("Notes and the index are sealed with AES-256-GCM. The key lives in this iPhone's Keychain (this device only, never in backups) and the file can't be read while the phone is locked. The connection to your PC is TLS pinned to your PC's certificate.")
                }

                Section("Look") {
                    Picker("Theme", selection: Binding(get: { m.state.theme }, set: { m.state.theme = $0; m.save() })) { Text("Dark").tag("dark"); Text("Light").tag("light"); Text("System").tag("system") }
                    Picker("Open notes in", selection: Binding(get: { m.state.noteMode }, set: { m.state.noteMode = $0; m.save() })) { Text("Edit").tag("edit"); Text("Reading").tag("read") }
                    Stepper("Text size \(Int(m.state.fontSize))", value: Binding(get: { m.state.fontSize }, set: { m.state.fontSize = $0; m.save() }), in: 13...24)
                }

                Section {
                    Button("Erase everything on this phone", role: .destructive) { confirmWipe = true }
                } footer: { Text("Bedrock 1.1 · notes \(m.notes.count) · rocks \(m.state.rocks.count) · recordings \(m.state.sessions?.count ?? 0)") }
            }
            .navigationTitle("Settings")
            .confirmationDialog("Erase all Bedrock data on this phone?", isPresented: $confirmWipe, titleVisibility: .visible) { Button("Erase", role: .destructive) { Disk.wipe(); m.state = AppState() } } message: { Text("Notes that never synced to the PC are lost.") }
        }
    }
    func setFaceID(_ on: Bool) {
        let c = LAContext(); var e: NSError?
        guard c.canEvaluatePolicy(.deviceOwnerAuthentication, error: &e) else { return }
        c.evaluatePolicy(.deviceOwnerAuthentication, localizedReason: on ? "Turn on the Face ID lock" : "Turn off the Face ID lock") { ok, _ in
            DispatchQueue.main.async { if ok { m.state.faceID = on; m.save() } }
        }
    }
}

struct PCDetail: View {
    @EnvironmentObject var m: AppModel
    @Environment(\.dismiss) private var dismiss
    let l: LinkInfo
    @State private var confirm = false
    var body: some View {
        Form {
            if let e = m.linkErrors[l.key] { Text(e).font(.footnote).foregroundStyle(Theme.warn) }
            LabeledContent("Addresses", value: l.hosts.map { "\($0.a):\($0.p)" }.joined(separator: "\n")).font(.footnote)
            LabeledContent("PC certificate", value: String(l.fingerprint.prefix(16)) + "…").font(.system(.footnote, design: .monospaced))
            LabeledContent("Waiting to send", value: "\(l.pending?.count ?? 0) notes").font(.footnote)
            Button("Unpair \(l.pc)", role: .destructive) { confirm = true }
        }
        .navigationTitle(l.pc)
        .confirmationDialog("Unpair from \(l.pc)?", isPresented: $confirm, titleVisibility: .visible) {
            Button("Unpair", role: .destructive) { Task { await m.unpair(l.key); dismiss() } }
        } message: { Text("Notes stay on this phone. The PC forgets this phone too, so nothing is left behind.") }
    }
}
