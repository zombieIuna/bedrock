import Foundation
import SwiftUI
import CryptoKit
import UIKit
import Network

// MARK: - pinned TLS: only the PC whose certificate fingerprint came in the QR code is accepted
final class Pinner: NSObject, URLSessionDelegate {
    let fingerprint: String
    init(_ fp: String) { fingerprint = fp.lowercased() }
    func urlSession(_ session: URLSession, didReceive challenge: URLAuthenticationChallenge, completionHandler: @escaping (URLSession.AuthChallengeDisposition, URLCredential?) -> Void) {
        guard challenge.protectionSpace.authenticationMethod == NSURLAuthenticationMethodServerTrust,
              let trust = challenge.protectionSpace.serverTrust,
              let chain = SecTrustCopyCertificateChain(trust) as? [SecCertificate], let leaf = chain.first else {
            return completionHandler(.cancelAuthenticationChallenge, nil)
        }
        let der = SecCertificateCopyData(leaf) as Data
        let hex = SHA256.hash(data: der).map { String(format: "%02x", $0) }.joined()
        if hex == fingerprint { completionHandler(.useCredential, URLCredential(trust: trust)) }
        else { completionHandler(.cancelAuthenticationChallenge, nil) }
    }
}

struct PairPayload: Codable { var v: Int; var n: String; var h: [LinkInfo.Host]; var fp: String; var c: String }

enum LinkError: LocalizedError {
    case msg(String)
    var errorDescription: String? { if case .msg(let m) = self { return m }; return nil }
}

// MARK: - app model
@MainActor
final class AppModel: ObservableObject {
    @Published var state: AppState
    @Published var syncing = false
    @Published var syncError: String?
    @Published var locked = false
    @Published var pairRequest: PairPayload?
    @Published var showPair = false
    @Published var tab = 0
    let demo: Bool

    init() {
        demo = ProcessInfo.processInfo.arguments.contains("-demo")
        state = demo ? Demo.state : Disk.load()
        locked = !demo && state.faceID
        if !demo { watchNetwork() }
        if let s = ProcessInfo.processInfo.arguments.firstIndex(of: "-tab"), s + 1 < ProcessInfo.processInfo.arguments.count { tab = Int(ProcessInfo.processInfo.arguments[s + 1]) ?? 0 }
    }

    func save() { if !demo { Disk.save(state) } }
    var notes: [Note] { state.notes.filter { $0.deleted != true } }

    // MARK: notes
    func upsert(_ n: Note) {
        var n = n; n.updated = Int64(Date().timeIntervalSince1970 * 1000); n.dirty = true
        if let i = state.notes.firstIndex(where: { $0.id == n.id }) { state.notes[i] = n } else { state.notes.insert(n, at: 0) }
        save(); scheduleSync()
    }
    func delete(_ n: Note) {
        guard let i = state.notes.firstIndex(where: { $0.id == n.id }) else { return }
        state.notes[i] = Note(id: n.id, updated: Int64(Date().timeIntervalSince1970 * 1000), deleted: true, dirty: true)
        save(); scheduleSync()
    }
    private var syncTask: Task<Void, Never>?
    func scheduleSync() {
        syncTask?.cancel()
        syncTask = Task { try? await Task.sleep(nanoseconds: 2_000_000_000); if !Task.isCancelled { await sync() } }
    }

    // MARK: networking
    private var sessions: [String: URLSession] = [:]
    private func session(_ fp: String) -> URLSession {
        if let s = sessions[fp] { return s }
        let c = URLSessionConfiguration.ephemeral
        c.timeoutIntervalForRequest = 8; c.waitsForConnectivity = false; c.urlCache = nil
        let s = URLSession(configuration: c, delegate: Pinner(fp), delegateQueue: nil)
        sessions[fp] = s
        return s
    }
    private func request(_ link: LinkInfo, host: LinkInfo.Host, _ path: String, method: String = "GET", body: Data? = nil, token: String?) async throws -> (Data, Int) {
        var r = URLRequest(url: URL(string: "https://\(host.a):\(host.p)\(path)")!)
        r.httpMethod = method; r.httpBody = body
        r.setValue("application/json", forHTTPHeaderField: "Content-Type")
        if let token { r.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization") }
        let (d, resp) = try await session(link.fingerprint).data(for: r)
        return (d, (resp as? HTTPURLResponse)?.statusCode ?? 0)
    }
    /// Tries every path at once (home Wi-Fi, mesh VPN, internet route) and returns the first one that answers
    /// through the pinned TLS connection. Any HTTP answer counts as "reachable"; the caller looks at the code.
    private func race(_ link: LinkInfo, _ path: String, token: String?) async -> (Data, Int, LinkInfo.Host)? {
        var hosts = link.hosts
        if let last = link.lastHost, let i = hosts.firstIndex(where: { "\($0.a):\($0.p)" == last }) { hosts.insert(hosts.remove(at: i), at: 0) }
        return await withTaskGroup(of: (Data, Int, LinkInfo.Host)?.self) { g in
            for (i, h) in hosts.enumerated() {
                g.addTask { [weak self] in
                    if i > 0 { try? await Task.sleep(nanoseconds: 120_000_000) } // small head start for the path that worked last time
                    guard let self, let r = try? await self.request(link, host: h, path, token: token) else { return nil }
                    return (r.0, r.1, h)
                }
            }
            for await r in g { if let r { g.cancelAll(); return r } }
            return nil
        }
    }

    static var phoneOnVPN: Bool {
        guard let d = CFNetworkCopySystemProxySettings()?.takeRetainedValue() as? [String: Any], let scoped = d["__SCOPED__"] as? [String: Any] else { return false }
        return scoped.keys.contains { k in ["tap", "tun", "ppp", "ipsec", "utun"].contains { k.hasPrefix($0) } }
    }
    private func unreachable(_ pc: String) -> LinkError {
        AppModel.phoneOnVPN
            ? .msg("Can't reach \(pc). This iPhone is on a VPN, which usually blocks your home network: set up the internet route on the PC (Phone → Set up the internet route) and pair again, or pause the VPN.")
            : .msg("Can't reach \(pc). Is Bedrock open on the PC with the phone link on? Away from home you need the PC's internet route.")
    }
    private var token: String? { Keychain.get("token").flatMap { String(data: $0, encoding: .utf8) } }

    /// finds the working path (and learns the PC's current routes) - run at the start of every sync
    private func connect() async throws {
        guard var link = state.link, let tok = token else { throw LinkError.msg("Not paired with a PC.") }
        guard let got = await race(link, "/api/status", token: tok) else { throw unreachable(link.pc) }
        let (d, code, h) = got
        try check(code, d)
        link.lastHost = "\(h.a):\(h.p)"
        if let st = try? JSONDecoder().decode(Status.self, from: d), let routes = st.routes, !routes.isEmpty {
            // keep the path that just worked even if the PC no longer lists it (e.g. a tunnel address)
            var hs = routes; if !hs.contains(h) { hs.append(h) }
            link.hosts = hs
        }
        state.link = link
    }
    struct Status: Codable { var routes: [LinkInfo.Host]? }
    private func check(_ code: Int, _ d: Data) throws {
        if code == 423 { throw LinkError.msg("Bedrock on your PC is locked. Unlock it there.") }
        if code == 401 { throw LinkError.msg("Your PC removed this phone. Pair again.") }
        if code >= 400 { throw LinkError.msg((try? JSONDecoder().decode([String: String].self, from: d))?["error"] ?? "The PC answered with error \(code).") }
    }
    /// one request on the path connect() picked
    private func call(_ path: String, method: String = "GET", body: Data? = nil) async throws -> Data {
        guard let link = state.link, let tok = token else { throw LinkError.msg("Not paired with a PC.") }
        let h = link.hosts.first { "\($0.a):\($0.p)" == link.lastHost } ?? link.hosts[0]
        do { let (d, code) = try await request(link, host: h, path, method: method, body: body, token: tok); try check(code, d); return d }
        catch let e as LinkError { throw e } catch { throw unreachable(link.pc) }
    }

    func pair(_ p: PairPayload) async throws {
        let link = LinkInfo(pc: p.n, hosts: p.h, fingerprint: p.fp)
        // 1. find a path that really is this PC (pinned TLS), 2. use the one-time code on that path only
        guard let got = await race(link, "/api/pair", token: nil) else { throw unreachable(p.n) }
        let h = got.2
        let body = try JSONSerialization.data(withJSONObject: ["code": p.c, "device": UIDevice.current.name])
        let d: Data, code: Int
        do { (d, code) = try await request(link, host: h, "/api/pair", method: "POST", body: body, token: nil) } catch { throw unreachable(p.n) }
        guard code == 200, let o = try JSONSerialization.jsonObject(with: d) as? [String: Any], let tok = o["token"] as? String else {
            throw LinkError.msg(code == 404 ? "This QR code was already used or expired. Show a new one on the PC." : "Pairing failed (\(code)).")
        }
        Keychain.set("token", Data(tok.utf8))
        var l = link; l.lastHost = "\(h.a):\(h.p)"
        state.link = l; state.lastPull = 0
        for i in state.notes.indices { state.notes[i].dirty = true } // notes written before pairing go to the PC
        save()
        await sync()
    }

    /// tells the PC to forget this phone (no leftover access), then forgets the PC here
    func unpair() async {
        if state.link != nil, token != nil { _ = try? await call("/api/unpair", method: "POST", body: Data("{}".utf8)) }
        state.link = nil; Keychain.set("token", nil); state.rocks = []; save()
    }

    // re-sync when the network changes (Wi-Fi <-> cellular, VPN on/off)
    private let monitor = NWPathMonitor()
    private var lastPath = ""
    func watchNetwork() {
        monitor.pathUpdateHandler = { [weak self] p in
            let sig = "\(p.status)|\(p.availableInterfaces.map { $0.name }.joined(separator: ","))"
            Task { @MainActor in
                guard let self, sig != self.lastPath else { return }
                let first = self.lastPath.isEmpty; self.lastPath = sig
                if !first && p.status == .satisfied { try? await Task.sleep(nanoseconds: 1_500_000_000); await self.sync() }
            }
        }
        monitor.start(queue: DispatchQueue(label: "bedrock.net"))
    }

    func sync() async {
        guard state.link != nil, !syncing, !demo else { return }
        syncing = true; syncError = nil
        defer { syncing = false }
        do {
            try await connect()
            // 1. push what changed here
            let dirty = state.notes.filter { $0.dirty == true }
            var needFull = false
            if !dirty.isEmpty {
                let out = dirty.map { n -> Note in var c = n; c.dirty = nil; return c }
                let d = try await call("/api/notes", method: "POST", body: try JSONEncoder().encode(out))
                let r = try JSONDecoder().decode(PushResult.self, from: d)
                let done = Set(r.saved + r.kept)
                for i in state.notes.indices where done.contains(state.notes[i].id) { state.notes[i].dirty = nil }
                if !r.kept.isEmpty { needFull = true }
                state.notes.removeAll { $0.deleted == true && $0.dirty != true }
            }
            // 2. pull what changed there (newest edit wins)
            let d = try await call("/api/notes?since=\(needFull ? 0 : state.lastPull)")
            let r = try JSONDecoder().decode(PullResult.self, from: d)
            for n in r.notes {
                if let i = state.notes.firstIndex(where: { $0.id == n.id }) {
                    if state.notes[i].dirty == true && (state.notes[i].updated ?? 0) > (n.updated ?? 0) { continue }
                    if n.deleted == true { state.notes.remove(at: i) } else { state.notes[i] = n }
                } else if n.deleted != true { state.notes.append(n) }
            }
            state.lastPull = r.now
            // 3. the rocks index
            let rd = try await call("/api/index")
            state.rocks = (try? JSONDecoder().decode([Rock].self, from: rd)) ?? state.rocks
            state.lastSync = Date()
            save()
        } catch { syncError = error.localizedDescription }
    }
    struct PushResult: Codable { var saved: [String]; var kept: [String] }
    struct PullResult: Codable { var now: Int64; var notes: [Note] }

    // MARK: pairing links (QR / camera / paste)
    static func parse(_ s: String) -> PairPayload? {
        guard let u = URLComponents(string: s.trimmingCharacters(in: .whitespacesAndNewlines)), u.scheme == "bedrock",
              var d = u.queryItems?.first(where: { $0.name == "d" })?.value else { return nil }
        d = d.replacingOccurrences(of: "-", with: "+").replacingOccurrences(of: "_", with: "/")
        while d.count % 4 != 0 { d += "=" }
        guard let data = Data(base64Encoded: d) else { return nil }
        return try? JSONDecoder().decode(PairPayload.self, from: data)
    }
}

// MARK: - demo data (for screenshots in CI)
enum Demo {
    static var state: AppState {
        var s = AppState()
        let now = Int64(Date().timeIntervalSince1970 * 1000)
        s.notes = [
            Note(id: "a", title: "Run notes", body: "## Seed 1.16.1\n- [x] enter nether < 4:00\n- [ ] blind travel\n\nSee [[Routes]] · #mcsr #practice", tags: ["mcsr"], folder: "Games", created: now - 86_400_000, updated: now - 60_000, pinned: true),
            Note(id: "b", title: "Routes", body: "**Bastion** routes:\n1. Housing\n2. Stables\n\n> Always trade first.", tags: [], folder: "Games", created: now - 3 * 86_400_000, updated: now - 3_600_000),
            Note(id: "c", title: "Groceries", body: "- milk\n- eggs #urgent", tags: ["home"], folder: "", created: now - 7 * 86_400_000, updated: now - 7_200_000),
        ]
        s.rocks = [
            Rock(id: "95ad7a09a9ec878e4eba3ed0a0e9f37f547b0e85a8c97c33255c43f6bc83cbc4", name: "BedWars solos.mp4", kind: "file", size: 388_000_000, rockSize: 394_000_000, created: "2026-12-11T00:37:23", collection: "games/BedWars", chain: "Bedrock Russian (default)", layers: ["kuznyechik"], plainSha256: "13f10cddeb4d4d306830196f601f1c8b5f265f893fc212e864dcf55ad9170a5b", description: "Clean run, no cuts", game: GameInfo(title: "BedWars", mode: "Solos", version: "0.750.0.7502041"), verdict: "clean", verdictText: "No cuts or edits found", duration: 167, flags: ["Written by Roblox's built-in recorder.", "File times match a live recording."], markers: [Marker(t: 12, text: "first kill")], tsaTime: "2026-12-11 00:37:20Z", places: [Place(where: "mega", type: "mega", url: "https://mega.nz/file/abc#key", level: "safe"), Place(where: "drive", type: "drive", url: nil, level: nil)]),
            Rock(id: "2114644edd987ec1c803fce0b6bdf382c9b80aab546bd4744031da42ff64ed27", name: "taxes-2026.pdf", kind: "file", size: 5_242_880, rockSize: 5_243_595, created: "2026-12-10T22:10:00", collection: "files", chain: "Bedrock Russian (default)", layers: ["kuznyechik", "serpent"]),
        ]
        s.link = LinkInfo(pc: "My PC", hosts: [.init(a: "192.168.1.20", p: 47615)], fingerprint: "5c1e0a9b7d3f2468")
        s.lastSync = Date()
        return s
    }
}
