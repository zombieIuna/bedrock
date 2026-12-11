import SwiftUI
import LocalAuthentication

@main
struct BedrockApp: App {
    @StateObject private var model = AppModel()
    @Environment(\.scenePhase) private var phase

    var body: some Scene {
        WindowGroup {
            ZStack {
                RootView()
                if model.locked { LockView() }
                // app switcher / control centre never shows note text
                if phase != .active && !model.demo { PrivacyCover() }
            }
            .environmentObject(model)
            .preferredColorScheme(model.state.theme == "light" ? .light : model.state.theme == "system" ? nil : .dark)
            .tint(Theme.accent)
            .onOpenURL { url in
                if let p = AppModel.parse(url.absoluteString) { model.pairRequest = p; model.showPair = true }
            }
            .onChange(of: phase) { _, p in
                if p == .background && model.state.faceID { model.locked = true }
                if p == .active && !model.locked { Task { await model.sync() } }
            }
        }
    }
}

struct RootView: View {
    @EnvironmentObject var m: AppModel
    var body: some View {
        TabView(selection: $m.tab) {
            NotesView().tabItem { Label("Notes", systemImage: "note.text") }.tag(0)
            GamesView().tabItem { Label("Games", systemImage: "gamecontroller") }.tag(4)
            RocksView().tabItem { Label("Rocks", systemImage: "cube") }.tag(1)
            VerifyView().tabItem { Label("Verify", systemImage: "checkmark.seal") }.tag(2)
            SettingsView().tabItem { Label("Settings", systemImage: "gearshape") }.tag(3)
        }
        .sheet(isPresented: $m.showPair) { PairView(initial: m.pairRequest).environmentObject(m) }
        .onAppear {
            if ProcessInfo.processInfo.arguments.contains("-pair") { m.showPair = true }
            if m.links.isEmpty && m.notes.isEmpty && !m.demo { m.showPair = true }
        }
    }
}

struct PrivacyCover: View {
    var body: some View {
        ZStack { Theme.bg.ignoresSafeArea(); Image("Pickaxe").resizable().scaledToFit().frame(width: 72) }
    }
}

struct LockView: View {
    @EnvironmentObject var m: AppModel
    @State private var err: String?
    var body: some View {
        ZStack {
            RadialGradient(colors: [Theme.accent.opacity(0.25), Theme.bg], center: .top, startRadius: 10, endRadius: 600).ignoresSafeArea()
            Theme.bg.opacity(0.6).ignoresSafeArea()
            VStack(spacing: 18) {
                Image("Pickaxe").resizable().scaledToFit().frame(width: 76).shadow(color: Theme.accent.opacity(0.5), radius: 18)
                Text("Bedrock is locked").font(.title2.bold())
                Button { unlock() } label: { Label("Unlock", systemImage: "faceid").frame(maxWidth: 220).padding(.vertical, 6) }
                    .buttonStyle(.borderedProminent)
                if let err { Text(err).font(.footnote).foregroundStyle(Theme.bad) }
            }
        }
        .onAppear { unlock() }
    }
    func unlock() {
        let c = LAContext(); var e: NSError?
        guard c.canEvaluatePolicy(.deviceOwnerAuthentication, error: &e) else { m.locked = false; return }
        c.evaluatePolicy(.deviceOwnerAuthentication, localizedReason: "Unlock Bedrock") { ok, er in
            DispatchQueue.main.async { if ok { m.locked = false; Task { await m.sync() } } else { err = er?.localizedDescription } }
        }
    }
}

enum Theme {
    static let bg = Color(red: 0.118, green: 0.118, blue: 0.118)
    static let bg2 = Color(red: 0.149, green: 0.149, blue: 0.149)
    static let bg3 = Color(red: 0.184, green: 0.184, blue: 0.184)
    static let accent = Color(red: 0.541, green: 0.361, blue: 0.961)
    static let accent2 = Color(red: 0.651, green: 0.541, blue: 0.976)
    static let good = Color(red: 0.267, green: 0.812, blue: 0.431)
    static let warn = Color(red: 0.878, green: 0.675, blue: 0.0)
    static let bad = Color(red: 0.984, green: 0.275, blue: 0.298)
    static func verdict(_ v: String?) -> Color { v == "clean" ? good : v == "check" ? warn : v == nil ? .secondary : bad }
}

extension View {
    func card() -> some View { padding(14).background(RoundedRectangle(cornerRadius: 14, style: .continuous).fill(Color(uiColor: .secondarySystemBackground))) }
}

func fmtBytes(_ b: Int64?) -> String { guard let b else { return "" }; return ByteCountFormatter.string(fromByteCount: b, countStyle: .file) }
func ago(_ ms: Int64?) -> String {
    guard let ms else { return "" }
    return RelativeDateTimeFormatter().localizedString(for: Date(timeIntervalSince1970: Double(ms) / 1000), relativeTo: Date())
}
func timecode(_ t: Double) -> String { let s = Int(t); return s >= 3600 ? String(format: "%d:%02d:%02d", s / 3600, s / 60 % 60, s % 60) : String(format: "%d:%02d", s / 60, s % 60) }
