import Foundation
import CryptoKit
import Security

// MARK: - models

struct Note: Codable, Identifiable, Equatable, Hashable {
    var id: String
    var title: String?
    var body: String?
    var tags: [String]?
    var folder: String?
    var created: Int64?
    var updated: Int64?
    var pinned: Bool?
    var deleted: Bool?
    var dirty: Bool? // changed here, not yet on the PC
    var parent: String? // a note this one sits inside (set by dragging on the PC)

    var displayTitle: String { (title ?? "").isEmpty ? "Untitled" : title! }
    var allTags: [String] {
        var t = Set(tags ?? [])
        let text = body ?? ""
        let rx = try? NSRegularExpression(pattern: "(?:^|\\s)#([\\p{L}\\p{N}_\\-/]+)")
        rx?.matches(in: text, range: NSRange(text.startIndex..., in: text)).forEach {
            if let r = Range($0.range(at: 1), in: text) { t.insert(String(text[r])) }
        }
        return t.sorted()
    }
    static func new(folder: String = "") -> Note {
        let now = Int64(Date().timeIntervalSince1970 * 1000)
        return Note(id: "\(String(now, radix: 36))-\(UUID().uuidString.prefix(8).lowercased())", title: "", body: "", tags: [], folder: folder, created: now, updated: now, pinned: false, deleted: nil, dirty: true)
    }
}

struct Place: Codable, Hashable { var `where`: String?; var type: String?; var url: String?; var level: String? }
struct Marker: Codable, Hashable { var t: Double; var text: String? }
struct GameInfo: Codable, Hashable { var title: String?; var mode: String?; var version: String? }

struct Rock: Codable, Identifiable, Hashable {
    var id: String
    var name: String?
    var kind: String?
    var size: Int64?
    var rockSize: Int64?
    var created: String?
    var collection: String?
    var replacedBy: String?
    var chain: String?
    var layers: [String]?
    var plainSha256: String?
    var description: String?
    var tags: [String]?
    var game: GameInfo?
    var verdict: String?
    var verdictText: String?
    var duration: Double?
    var flags: [String]?
    var markers: [Marker]?
    var tsaTime: String?
    var places: [Place]?
    var pc: String? // which PC it's on (set here)
}

// game recordings made by Bedrock on a PC: info and hashes travel, the video stays on the PC
struct SessionGame: Codable, Hashable { var platform: String?; var name: String?; var fullName: String?; var placeId: Int64?; var universeId: Int64?; var creator: String?; var placeIdSha256: String?; var version: String? }
struct ProcInfo: Codable, Hashable { var name: String?; var publisher: String?; var signed: Bool?; var windows: Bool? }
struct ProcEvent: Codable, Hashable { var t: Double?; var event: String?; var name: String?; var publisher: String? }
struct PingSpike: Codable, Hashable { var t: Double?; var ms: Double?; var len: Double?; var lost: Bool? }
struct PingInfo: Codable, Hashable { var target: String?; var avg: Double?; var min: Double?; var max: Double?; var p95: Double?; var loss: Double?; var spikes: [PingSpike]? }
struct Integrity: Codable, Hashable { var snapshotSha256: String?; var snapshot: [ProcInfo]?; var events: [ProcEvent]? }
struct GameSession: Codable, Identifiable, Hashable {
    var id: String
    var mode: String?
    var title: String?
    var description: String?
    var game: SessionGame?
    var username: String?
    var usernameMode: String?
    var usernameSha256: String?
    var started: String?
    var ended: String?
    var created: String?
    var duration: Double?
    var size: Int64?
    var sha256: String?
    var metaSha256: String?
    var encoder: String?
    var fps: Int?
    var file: String?
    var integrity: Integrity?
    var ping: PingInfo?
    var account: String? // keyed hash of the account (tells accounts apart without the user id)
    var pc: String?    // set here: the PC it was recorded on
    var pcKey: String?
    var key: String { "\(pcKey ?? ""):\(id)" }
    var modeName: String { mode == "prerecord" ? "Verified" : mode == "clip" ? "Clip" : mode == "detailed" ? "Session" : "Recording" }
}

// an encrypted recording backup a PC asked this phone to keep (it had more room); stays a .rock, never decrypted here
struct PhoneBackup: Codable, Identifiable, Hashable { var id: String; var name: String?; var size: Int64?; var collection: String?; var pc: String?; var pcKey: String?; var stored: Date? }

struct LinkInfo: Codable, Equatable {
    var pc: String
    var hosts: [Host]
    var fingerprint: String
    var lastHost: String?
    var lastPull: Int64?
    var pending: [String]? // ids of notes this PC hasn't got yet
    var lastSync: Date?
    struct Host: Codable, Equatable, Hashable { var a: String; var p: Int }
    var key: String { String(fingerprint.prefix(16)) }
}

struct AppState: Codable {
    var notes: [Note] = []
    var rocks: [Rock] = []
    var link: LinkInfo? // older versions: one PC (moved into links on start)
    var links: [LinkInfo]?
    var sessions: [GameSession]?
    var thumbs: [String: Data]?
    var backups: [PhoneBackup]?
    var lastPull: Int64 = 0
    var lastSync: Date?
    var faceID = false
    var theme = "dark"
    var noteMode = "edit"
    var fontSize: Double = 17
}

// MARK: - encrypted local storage
// iOS isolates every app already; on top of that Bedrock keeps its data in one AES-GCM sealed file whose key
// lives in the Keychain (this device only, only while unlocked), and the file itself uses Complete protection
// (unreadable while the phone is locked).
enum Keychain {
    static func get(_ k: String) -> Data? {
        let q: [String: Any] = [kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: "bedrock", kSecAttrAccount as String: k, kSecReturnData as String: true]
        var out: CFTypeRef?
        return SecItemCopyMatching(q as CFDictionary, &out) == errSecSuccess ? out as? Data : nil
    }
    static func deleteAll() {
        SecItemDelete([kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: "bedrock"] as CFDictionary)
    }
    static func set(_ k: String, _ v: Data?) {
        let q: [String: Any] = [kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: "bedrock", kSecAttrAccount as String: k]
        SecItemDelete(q as CFDictionary)
        guard let v else { return }
        var a = q; a[kSecValueData as String] = v; a[kSecAttrAccessible as String] = kSecAttrAccessibleWhenUnlockedThisDeviceOnly
        SecItemAdd(a as CFDictionary, nil)
    }
}

enum Disk {
    static var url: URL {
        let d = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0].appendingPathComponent("bedrock", isDirectory: true)
        try? FileManager.default.createDirectory(at: d, withIntermediateDirectories: true, attributes: [.protectionKey: FileProtectionType.complete])
        var u = d; var rv = URLResourceValues(); rv.isExcludedFromBackup = true; try? u.setResourceValues(rv)
        return d.appendingPathComponent("state.bin")
    }
    static var backupsDir: URL {
        let d = url.deletingLastPathComponent().appendingPathComponent("Backups", isDirectory: true)
        try? FileManager.default.createDirectory(at: d, withIntermediateDirectories: true, attributes: [.protectionKey: FileProtectionType.complete])
        return d
    }
    static func backup(_ id: String) -> URL { backupsDir.appendingPathComponent(String(id.filter { $0.isHexDigit }.prefix(64)) + ".rock") }
    static var key: SymmetricKey {
        if let k = Keychain.get("vault") { return SymmetricKey(data: k) }
        let k = SymmetricKey(size: .bits256)
        Keychain.set("vault", k.withUnsafeBytes { Data($0) })
        return k
    }
    static func load() -> AppState {
        guard let blob = try? Data(contentsOf: url), let box = try? AES.GCM.SealedBox(combined: blob),
              let plain = try? AES.GCM.open(box, using: key, authenticating: Data("bedrock-state".utf8)),
              let s = try? JSONDecoder().decode(AppState.self, from: plain) else { return AppState() }
        return s
    }
    static func save(_ s: AppState) {
        guard let plain = try? JSONEncoder().encode(s),
              let box = try? AES.GCM.seal(plain, using: key, authenticating: Data("bedrock-state".utf8)), let blob = box.combined else { return }
        try? blob.write(to: url, options: [.atomic, .completeFileProtection])
    }
    static func wipe() {
        try? FileManager.default.removeItem(at: url)
        try? FileManager.default.removeItem(at: backupsDir)
        Keychain.deleteAll() // the vault key and every PC's token
    }
}
