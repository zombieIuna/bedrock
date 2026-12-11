import SwiftUI
import LocalAuthentication

struct SettingsView: View {
    @EnvironmentObject var m: AppModel
    @State private var confirmUnpair = false
    @State private var confirmWipe = false
    var body: some View {
        NavigationStack {
            Form {
                Section {
                    if let l = m.state.link {
                        HStack(spacing: 12) {
                            Image(systemName: "desktopcomputer").font(.title2).foregroundStyle(Theme.accent2)
                                .frame(width: 44, height: 44).background(RoundedRectangle(cornerRadius: 11).fill(Theme.accent.opacity(0.16)))
                            VStack(alignment: .leading, spacing: 2) {
                                Text(l.pc).font(.headline)
                                Text(m.syncError ?? (m.state.lastSync.map { Date().timeIntervalSince($0) < 30 ? "Synced just now" : "Synced " + RelativeDateTimeFormatter().localizedString(for: $0, relativeTo: Date()) } ?? "Not synced yet"))
                                    .font(.caption).foregroundStyle(m.syncError == nil ? Color.secondary : Theme.warn)
                            }
                        }
                        Button { Task { await m.sync() } } label: { Label(m.syncing ? "Syncing…" : "Sync now", systemImage: "arrow.triangle.2.circlepath") }.disabled(m.syncing)
                        LabeledContent("Addresses", value: l.hosts.map { "\($0.a):\($0.p)" }.joined(separator: "\n")).font(.footnote)
                        LabeledContent("PC certificate", value: String(l.fingerprint.prefix(16)) + "…").font(.system(.footnote, design: .monospaced))
                        Button("Pair again") { m.showPair = true }
                        Button("Unpair this phone", role: .destructive) { confirmUnpair = true }
                    } else {
                        Button { m.showPair = true } label: { Label("Pair with your PC", systemImage: "qrcode.viewfinder") }
                        Text("Open Bedrock on your PC → Phone → Pair your iPhone, then scan the code.").font(.footnote).foregroundStyle(.secondary)
                    }
                } header: { Text("PC") }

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
                } footer: { Text("Bedrock 1.0 · notes \(m.notes.count) · rocks \(m.state.rocks.count)") }
            }
            .navigationTitle("Settings")
            .confirmationDialog("Unpair from \(m.state.link?.pc ?? "PC")?", isPresented: $confirmUnpair, titleVisibility: .visible) { Button("Unpair", role: .destructive) { Task { await m.unpair() } } } message: { Text("Notes stay on this phone. The PC forgets this phone too, so nothing is left behind.") }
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
