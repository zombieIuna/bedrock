import SwiftUI
import CryptoKit
import UniformTypeIdentifiers

// Hashes a file right on the phone (CryptoKit SHA-256, streamed) and checks it against the index.
struct VerifyView: View {
    @EnvironmentObject var m: AppModel
    @State private var picking = false
    @State private var progress: Double?
    @State private var result: (name: String, hash: String)?
    @State private var pasted = ""

    var match: (Rock, Bool)? {
        let h = (result?.hash ?? pasted).lowercased().trimmingCharacters(in: .whitespacesAndNewlines)
        guard h.count >= 8 else { return nil }
        if let r = m.state.rocks.first(where: { $0.id.hasPrefix(h) }) { return (r, true) }
        if let r = m.state.rocks.first(where: { ($0.plainSha256 ?? "").hasPrefix(h) }) { return (r, false) }
        return nil
    }

    var body: some View {
        NavigationStack {
            ScrollView {
                VStack(spacing: 18) {
                    VStack(spacing: 10) {
                        Image(systemName: "checkmark.seal").font(.system(size: 44)).foregroundStyle(Theme.accent)
                        Text("Is this the real file?").font(.title2.bold())
                        Text("Pick a .rock or an original recording. Its SHA-256 is computed here, on the phone, and matched against your rocks.")
                            .font(.subheadline).foregroundStyle(.secondary).multilineTextAlignment(.center)
                        Button { picking = true } label: { Label("Choose a file", systemImage: "doc.badge.plus").frame(maxWidth: .infinity).padding(.vertical, 6) }
                            .buttonStyle(.borderedProminent).padding(.top, 4)
                        if let p = progress { ProgressView(value: p).tint(Theme.accent) }
                    }.card()

                    VStack(alignment: .leading, spacing: 8) {
                        Text("Or paste a hash").font(.headline)
                        TextField("Rock ID or original SHA-256", text: $pasted).font(.system(.footnote, design: .monospaced))
                            .textInputAutocapitalization(.never).autocorrectionDisabled()
                            .padding(10).background(RoundedRectangle(cornerRadius: 10).fill(Theme.bg3.opacity(0.6)))
                    }.card()

                    if let r = result {
                        VStack(alignment: .leading, spacing: 8) {
                            Text(r.name).font(.headline)
                            HashRow(label: "SHA-256", value: r.hash)
                        }.card()
                    }
                    if result != nil || pasted.count >= 8 {
                        if let mt = match {
                            let rock = mt.0, isRock = mt.1
                            NavigationLink { RockDetail(r: rock) } label: {
                                HStack(spacing: 12) {
                                    Image(systemName: "checkmark.shield.fill").font(.title).foregroundStyle(Theme.good)
                                    VStack(alignment: .leading) {
                                        Text(isRock ? "Matches this rock exactly" : "The untouched original of").font(.subheadline).foregroundStyle(.secondary)
                                        Text(rock.name ?? "").font(.headline)
                                    }
                                    Spacer(); Image(systemName: "chevron.right").foregroundStyle(.tertiary)
                                }.card()
                            }.buttonStyle(.plain)
                        } else {
                            Label("No rock or original in your index has this hash.", systemImage: "questionmark.diamond").foregroundStyle(Theme.warn).frame(maxWidth: .infinity, alignment: .leading).card()
                        }
                    }
                }.padding()
            }
            .navigationTitle("Verify")
            .fileImporter(isPresented: $picking, allowedContentTypes: [.item]) { r in
                if case .success(let url) = r { hash(url) }
            }
        }
    }

    func hash(_ url: URL) {
        result = nil; progress = 0
        Task.detached {
            let ok = url.startAccessingSecurityScopedResource()
            defer { if ok { url.stopAccessingSecurityScopedResource() } }
            guard let fh = try? FileHandle(forReadingFrom: url) else { await MainActor.run { progress = nil }; return }
            let total = Double((try? url.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? 1)
            var h = SHA256(); var done = 0.0
            while let chunk = try? fh.read(upToCount: 4 << 20), !chunk.isEmpty {
                h.update(data: chunk); done += Double(chunk.count)
                let p = done / max(total, 1)
                await MainActor.run { progress = p }
            }
            try? fh.close()
            let hex = h.finalize().map { String(format: "%02x", $0) }.joined()
            await MainActor.run { result = (url.lastPathComponent, hex); progress = nil }
        }
    }
}
