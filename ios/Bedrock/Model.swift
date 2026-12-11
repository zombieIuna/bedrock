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
        if !demo { migrate(); watchNetwork() }
        if let s = ProcessInfo.processInfo.arguments.firstIndex(of: "-tab"), s + 1 < ProcessInfo.processInfo.arguments.count { tab = Int(ProcessInfo.processInfo.arguments[s + 1]) ?? 0 }
    }

    func save() { if !demo { Disk.save(state) } }
    var notes: [Note] { state.notes.filter { $0.deleted != true } }

    // MARK: notes
    func upsert(_ n: Note) {
        var n = n; n.updated = Int64(Date().timeIntervalSince1970 * 1000); n.dirty = true
        if let i = state.notes.firstIndex(where: { $0.id == n.id }) { state.notes[i] = n } else { state.notes.insert(n, at: 0) }
        markChanged(n.id); save(); scheduleSync()
    }
    func delete(_ n: Note) {
        guard let i = state.notes.firstIndex(where: { $0.id == n.id }) else { return }
        state.notes[i] = Note(id: n.id, updated: Int64(Date().timeIntervalSince1970 * 1000), deleted: true, dirty: true)
        markChanged(n.id); save(); scheduleSync()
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
    // MARK: more than one PC
    // Every PC has its own pinned certificate, its own token (in the Keychain) and its own list of notes it
    // hasn't got yet - so a note written on one PC reaches the others through this phone too.
    var links: [LinkInfo] { state.links ?? [] }
    @Published var linkErrors: [String: String] = [:]
    private func idx(_ key: String) -> Int? { links.firstIndex { $0.key == key } }
    private func tokenKey(_ l: LinkInfo) -> String { "token-" + l.key }
    private func token(_ l: LinkInfo) -> String? { Keychain.get(tokenKey(l)).flatMap { String(data: $0, encoding: .utf8) } }

    /// older versions kept one PC in `link`: move it into the list (its token too)
    private func migrate() {
        guard let old = state.link else { return }
        var l = old
        l.lastPull = state.lastPull
        l.pending = state.notes.filter { $0.dirty == true }.map { $0.id }
        if let t = Keychain.get("token") { Keychain.set(tokenKey(l), t); Keychain.set("token", nil) }
        var ls = links
        ls.removeAll { $0.fingerprint == l.fingerprint }
        ls.append(l)
        state.links = ls
        state.link = nil
        for i in state.rocks.indices where state.rocks[i].pc == nil { state.rocks[i].pc = l.pc }
        save()
    }
    private func markChanged(_ id: String, except: String? = nil) {
        guard var ls = state.links else { return }
        for i in ls.indices where ls[i].key != except {
            var p = ls[i].pending ?? []
            if !p.contains(id) { p.append(id) }
            ls[i].pending = p
        }
        state.links = ls
    }
    /// a note is "not synced" while any PC still waits for it; deleted notes go once every PC has the deletion
    private func refreshDirty() {
        guard !links.isEmpty else { return }
        let pend = Set(links.flatMap { $0.pending ?? [] })
        for i in state.notes.indices { state.notes[i].dirty = pend.contains(state.notes[i].id) ? true : nil }
        state.notes.removeAll { $0.deleted == true && !pend.contains($0.id) }
    }

    /// finds the working path to one PC (and learns its current routes)
    private func connect(_ key: String) async throws {
        guard let i = idx(key) else { return }
        var link = links[i]
        guard let tok = token(link) else { throw LinkError.msg("\(link.pc): pair again.") }
        guard let got = await race(link, "/api/status", token: tok) else { throw unreachable(link.pc) }
        let (d, code, h) = got
        try check(code, d)
        link.lastHost = "\(h.a):\(h.p)"
        if let st = try? JSONDecoder().decode(Status.self, from: d), let routes = st.routes, !routes.isEmpty {
            // keep the path that just worked even if the PC no longer lists it (e.g. a tunnel address)
            var hs = routes; if !hs.contains(h) { hs.append(h) }
            link.hosts = hs
        }
        if let j = idx(key) { state.links?[j] = link }
    }
    struct Status: Codable { var routes: [LinkInfo.Host]? }
    private func check(_ code: Int, _ d: Data) throws {
        if code == 423 { throw LinkError.msg("Bedrock on your PC is locked. Unlock it there.") }
        if code == 401 { throw LinkError.msg("Your PC removed this phone. Pair again.") }
        if code >= 400 { throw LinkError.msg((try? JSONDecoder().decode([String: String].self, from: d))?["error"] ?? "The PC answered with error \(code).") }
    }
    /// one request to one PC, on the path connect() picked
    private func call(_ key: String, _ path: String, method: String = "GET", body: Data? = nil) async throws -> Data {
        guard let i = idx(key) else { throw LinkError.msg("Not paired with that PC.") }
        let link = links[i]
        guard let tok = token(link), !link.hosts.isEmpty else { throw LinkError.msg("Not paired with \(link.pc).") }
        let h = link.hosts.first { "\($0.a):\($0.p)" == link.lastHost } ?? link.hosts[0]
        do { let (d, code) = try await request(link, host: h, path, method: method, body: body, token: tok); try check(code, d); return d }
        catch let e as LinkError { throw e } catch { throw unreachable(link.pc) }
    }

    func pair(_ p: PairPayload) async throws {
        var link = LinkInfo(pc: p.n, hosts: p.h, fingerprint: p.fp)
        // 1. find a path that really is this PC (pinned TLS), 2. use the one-time code on that path only
        guard let got = await race(link, "/api/pair", token: nil) else { throw unreachable(p.n) }
        let h = got.2
        let body = try JSONSerialization.data(withJSONObject: ["code": p.c, "device": UIDevice.current.name, "kind": "phone"])
        let d: Data, code: Int
        do { (d, code) = try await request(link, host: h, "/api/pair", method: "POST", body: body, token: nil) } catch { throw unreachable(p.n) }
        guard code == 200, let o = try JSONSerialization.jsonObject(with: d) as? [String: Any], let tok = o["token"] as? String else {
            throw LinkError.msg(code == 404 ? "This QR code was already used or expired. Show a new one on the PC." : "Pairing failed (\(code)).")
        }
        Keychain.set(tokenKey(link), Data(tok.utf8))
        link.lastHost = "\(h.a):\(h.p)"
        link.lastPull = 0
        link.pending = state.notes.map { $0.id } // everything on this phone goes to the new PC
        var ls = links
        ls.removeAll { $0.fingerprint == link.fingerprint }
        ls.append(link)
        state.links = ls
        save()
        await sync()
    }

    /// tells that PC to forget this phone (no leftover access), then forgets the PC here
    func unpair(_ key: String) async {
        if idx(key) != nil { _ = try? await call(key, "/api/unpair", method: "POST", body: Data("{}".utf8)) }
        guard let i = idx(key) else { return }
        let l = links[i]
        Keychain.set(tokenKey(l), nil)
        state.links?.remove(at: i)
        state.rocks.removeAll { $0.pc == l.pc }
        state.sessions?.removeAll { $0.pcKey == key }
        linkErrors[key] = nil
        save()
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
        guard !links.isEmpty, !syncing, !demo else { return }
        syncing = true; syncError = nil
        defer { syncing = false }
        var errs: [String: String] = [:]
        for key in links.map({ $0.key }) {
            do { try await syncOne(key) } catch { errs[key] = error.localizedDescription }
        }
        linkErrors = errs
        if !errs.isEmpty { syncError = links.count == 1 ? errs.values.first : links.filter { errs[$0.key] != nil }.map { "\($0.pc): \(errs[$0.key] ?? "")" }.joined(separator: "\n") }
        if errs.count < links.count { state.lastSync = Date() }
        refreshDirty()
        save()
    }

    private func syncOne(_ key: String) async throws {
        try await connect(key)
        guard let i = idx(key) else { return }
        let pcName = links[i].pc
        // 1. send this PC the notes it hasn't got yet
        let pend = Set(links[i].pending ?? [])
        var needFull = false
        let out = state.notes.filter { pend.contains($0.id) }.map { n -> Note in var c = n; c.dirty = nil; return c }
        if !out.isEmpty {
            let d = try await call(key, "/api/notes", method: "POST", body: try JSONEncoder().encode(out))
            let r = try JSONDecoder().decode(PushResult.self, from: d)
            let done = Set(r.saved + r.kept)
            if let j = idx(key) { state.links?[j].pending = (links[j].pending ?? []).filter { id in !done.contains(id) && state.notes.contains { $0.id == id } } }
            if !r.kept.isEmpty { needFull = true }
        }
        // 2. take what changed there (newest edit wins) and pass it on to the other PCs
        let since = needFull ? 0 : (links.first(where: { $0.key == key })?.lastPull ?? 0)
        let d = try await call(key, "/api/notes?since=\(since)")
        let r = try JSONDecoder().decode(PullResult.self, from: d)
        for n in r.notes {
            if let k = state.notes.firstIndex(where: { $0.id == n.id }) {
                if (state.notes[k].updated ?? 0) >= (n.updated ?? 0) { continue }
                state.notes[k] = n.deleted == true ? Note(id: n.id, updated: n.updated, deleted: true) : n
            } else {
                state.notes.append(n.deleted == true ? Note(id: n.id, updated: n.updated, deleted: true) : n)
            }
            markChanged(n.id, except: key)
        }
        if let j = idx(key) { state.links?[j].lastPull = r.now }
        // 3. that PC's rocks
        let rd = try await call(key, "/api/index")
        if var rs = try? JSONDecoder().decode([Rock].self, from: rd) {
            for x in rs.indices { rs[x].pc = pcName }
            state.rocks.removeAll { $0.pc == pcName || $0.pc == nil }
            state.rocks.append(contentsOf: rs)
        }
        // 4. its game recordings (older Bedrock versions don't have them)
        if let sd = try? await call(key, "/api/sessions"), var ss = try? JSONDecoder().decode([GameSession].self, from: sd) {
            for x in ss.indices { ss[x].pc = pcName; ss[x].pcKey = key }
            var all = state.sessions ?? []
            all.removeAll { $0.pcKey == key || $0.pcKey == nil } // the PC's list replaces what it sent before (deleted ones go)
            all.append(contentsOf: ss)
            state.sessions = all
            await fetchPictures(key, ss)
        }
        // 5. encrypted recording backups that PC wants kept here (older Bedrock versions don't ask)
        try? await syncBackups(key)
        if let j = idx(key) { state.links?[j].lastSync = Date() }
    }

    // MARK: recording backups kept on this phone
    nonisolated static func freeSpace() -> Int64 {
        let u = URL(fileURLWithPath: NSHomeDirectory())
        return (try? u.resourceValues(forKeys: [.volumeAvailableCapacityForImportantUsageKey]).volumeAvailableCapacityForImportantUsage) ?? 0
    }
    nonisolated static func sha256File(_ u: URL) -> String? {
        guard let h = try? FileHandle(forReadingFrom: u) else { return nil }
        defer { try? h.close() }
        var sha = SHA256()
        while let d = try? h.read(upToCount: 1 << 20), !d.isEmpty { sha.update(data: d) }
        return sha.finalize().map { String(format: "%02x", $0) }.joined()
    }
    struct BackupPlan: Codable { var want: [Want]; var drop: [String]; struct Want: Codable { var id: String; var name: String?; var size: Int64?; var collection: String? } }
    /// tells the PC how much room this phone has and which backups it holds; the PC answers what to fetch
    private func checkIn(_ key: String) async throws -> BackupPlan {
        let have = (state.backups ?? []).filter { $0.pcKey == key && FileManager.default.fileExists(atPath: Disk.backup($0.id).path) }.map { $0.id }
        let body = try JSONSerialization.data(withJSONObject: ["free": AppModel.freeSpace(), "have": have] as [String: Any])
        return try JSONDecoder().decode(BackupPlan.self, from: try await call(key, "/api/backups", method: "POST", body: body))
    }
    private func syncBackups(_ key: String) async throws {
        let plan = try await checkIn(key)
        if !plan.drop.isEmpty { // forgotten on the PC
            for id in plan.drop { try? FileManager.default.removeItem(at: Disk.backup(id)) }
            state.backups?.removeAll { $0.pcKey == key && plan.drop.contains($0.id) }
        }
        var got = false
        for w in plan.want {
            if let size = w.size, AppModel.freeSpace() - size < 3 << 30 { break } // the phone keeps 3 GB for itself
            guard let tmp = try? await download(key, "/api/rockfile?id=\(w.id)") else { continue }
            let sum = await Task.detached { AppModel.sha256File(tmp) }.value
            guard sum == w.id.lowercased() else { try? FileManager.default.removeItem(at: tmp); continue } // only an exact copy is kept
            let dest = Disk.backup(w.id)
            try? FileManager.default.removeItem(at: dest)
            do { try FileManager.default.moveItem(at: tmp, to: dest) } catch { try? FileManager.default.removeItem(at: tmp); continue }
            try? FileManager.default.setAttributes([.protectionKey: FileProtectionType.complete], ofItemAtPath: dest.path)
            var all = state.backups ?? []; all.removeAll { $0.id == w.id }
            all.append(PhoneBackup(id: w.id, name: w.name, size: w.size, collection: w.collection, pc: links.first { $0.key == key }?.pc, pcKey: key, stored: Date()))
            state.backups = all; got = true; save()
        }
        if got { _ = try? await checkIn(key) } // the PC can drop its waiting copy now
    }
    private func download(_ key: String, _ path: String) async throws -> URL {
        guard let i = idx(key) else { throw LinkError.msg("Not paired with that PC.") }
        let link = links[i]
        guard let tok = token(link), !link.hosts.isEmpty else { throw LinkError.msg("Not paired with \(link.pc).") }
        let h = link.hosts.first { "\($0.a):\($0.p)" == link.lastHost } ?? link.hosts[0]
        var r = URLRequest(url: URL(string: "https://\(h.a):\(h.p)\(path)")!)
        r.setValue("Bearer \(tok)", forHTTPHeaderField: "Authorization")
        r.timeoutInterval = 60
        let (u, resp) = try await session(link.fingerprint).download(for: r)
        guard (resp as? HTTPURLResponse)?.statusCode == 200 else { try? FileManager.default.removeItem(at: u); throw LinkError.msg("The PC didn't send it.") }
        let keep = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.moveItem(at: u, to: keep)
        return keep
    }
    func deleteBackup(_ b: PhoneBackup) {
        try? FileManager.default.removeItem(at: Disk.backup(b.id))
        state.backups?.removeAll { $0.id == b.id }
        save()
    }
    struct PushResult: Codable { var saved: [String]; var kept: [String] }
    struct PullResult: Codable { var now: Int64; var notes: [Note] }

    /// small pictures for the Games tab - fetched through the same pinned link, so the phone never asks Roblox
    private func fetchPictures(_ key: String, _ ss: [GameSession]) async {
        var thumbs = state.thumbs ?? [:]
        var n = 0
        for s in ss where thumbs[s.key] == nil && n < 16 {
            n += 1
            guard let d = try? await call(key, "/api/thumb?id=\(s.id)"),
                  let o = try? JSONDecoder().decode([String: String].self, from: d), let b = o["jpg"], let img = Data(base64Encoded: b) else { continue }
            thumbs[s.key] = img
        }
        for u in Set(ss.compactMap { $0.game?.universeId }) where thumbs["icon:\(u)"] == nil {
            guard let d = try? await call(key, "/api/gameicon?id=\(u)"),
                  let o = try? JSONDecoder().decode([String: String].self, from: d), let b = o["png"], let img = Data(base64Encoded: b) else { continue }
            thumbs["icon:\(u)"] = img
        }
        let keep = Set((state.sessions ?? []).map { $0.key })
        state.thumbs = thumbs.filter { $0.key.hasPrefix("icon:") || keep.contains($0.key) }
    }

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
        s.links = [LinkInfo(pc: "Gaming PC", hosts: [.init(a: "192.168.1.20", p: 47615)], fingerprint: "5c1e0a9b7d3f2468"),
                   LinkInfo(pc: "Laptop", hosts: [.init(a: "192.168.1.31", p: 47615)], fingerprint: "a07c33e1b2d94f10")]
        let apps = ["Discord.exe", "obs64.exe", "RobloxPlayerBeta.exe", "Spotify.exe", "steam.exe"].map { ProcInfo(name: $0, publisher: $0 == "Discord.exe" ? "Discord Inc." : $0 == "obs64.exe" ? "OBS Project" : $0 == "Spotify.exe" ? "Spotify AB" : $0 == "steam.exe" ? "Valve" : "Roblox Corporation", signed: true, windows: false) }
        let game = SessionGame(platform: "Roblox", name: "Sky Tower Obby", fullName: "[NEW] Sky Tower Obby", placeId: 1234567890, universeId: 987654321, creator: "ExampleStudio", placeIdSha256: "3abf676ea7059dd99a5ec782b0a1f69173142d806a602455c43ffba5d436f966")
        s.sessions = [
            GameSession(id: "e3b83fe1fe70", mode: "prerecord", title: "Ranked run", game: game, usernameMode: "hash", usernameSha256: "b5f9cfdb5988af9166cf07b66021ec8112eabcf553611d88372ee98bd641b9b3", started: "2026-12-11T20:15:00", duration: 1812, size: 1_380_000_000, sha256: "90a3960b484b79b542622ddd7dcac36f8c4976fa4159566a479bd1e44dd9f9c3", metaSha256: "0bb39cc54034024ffa78e4055f2e04ecc51765a13db0f966056e1d25ec2e7ce2", encoder: "h264_nvenc", fps: 60, integrity: Integrity(snapshotSha256: "b62f7e9d3cc2a24da840bf534667774af54ca9f502f8244948e013cfef85be3b", snapshot: apps, events: [ProcEvent(t: 41, event: "start", name: "RobloxPlayerBeta.exe", publisher: "Roblox Corporation")]), pc: "Gaming PC", pcKey: "5c1e0a9b7d3f2468"),
            GameSession(id: "a1b2c3d4e5f6", mode: "clip", game: game, username: "player", usernameMode: "show", started: "2026-12-11T19:40:12", duration: 64, size: 15_192_954, sha256: "804fbaee468f6c8f2bd80d473480317dfaa2e8a4eba480a4fe8a86f464a215f8", metaSha256: "aa590d42c78386a22bb3fa7dcab09555dda711329ba804594732402480745379", encoder: "h264_nvenc", fps: 60, pc: "Gaming PC", pcKey: "5c1e0a9b7d3f2468"),
            GameSession(id: "0f9e8d7c6b5a", mode: "fast", game: SessionGame(platform: "Minecraft", name: "Minecraft", version: "1.16.1"), started: "2026-12-10T21:12:00", duration: 905, size: 410_000_000, sha256: "13f10cddeb4d4d306830196f601f1c8b5f265f893fc212e864dcf55ad9170a5b", metaSha256: "2114644edd987ec1c803fce0b6bdf382c9b80aab546bd4744031da42ff64ed27", encoder: "h264_nvenc", fps: 60, pc: "Laptop", pcKey: "a07c33e1b2d94f10"),
        ]
        s.lastSync = Date()
        return s
    }
}
