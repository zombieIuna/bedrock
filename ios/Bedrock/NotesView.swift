import SwiftUI

struct NotesView: View {
    @EnvironmentObject var m: AppModel
    @State private var query = ""
    @State private var tag: String?
    @State private var path: [String] = []

    var filtered: [Note] {
        let q = query.lowercased()
        return m.notes.filter { n in
            (tag == nil || n.allTags.contains(tag!)) &&
            (q.isEmpty || n.displayTitle.lowercased().contains(q) || (n.body ?? "").lowercased().contains(q) || n.allTags.contains { $0.lowercased().contains(q.trimmingCharacters(in: CharacterSet(charactersIn: "#"))) })
        }.sorted { ($0.pinned == true ? 1 : 0, $0.updated ?? 0) > ($1.pinned == true ? 1 : 0, $1.updated ?? 0) }
    }
    var allTags: [String] { Array(Set(m.notes.flatMap { $0.allTags })).sorted() }

    var body: some View {
        NavigationStack(path: $path) {
            List {
                if !allTags.isEmpty {
                    ScrollView(.horizontal, showsIndicators: false) {
                        HStack(spacing: 6) {
                            ForEach(allTags, id: \.self) { t in
                                Button { tag = tag == t ? nil : t } label: {
                                    Text("#" + t).font(.footnote.weight(.medium)).padding(.horizontal, 10).padding(.vertical, 5)
                                        .background(Capsule().fill(tag == t ? Theme.accent : Theme.accent.opacity(0.16)))
                                        .foregroundStyle(tag == t ? .white : Theme.accent2)
                                }.buttonStyle(.plain)
                            }
                        }.padding(.vertical, 2)
                    }.listRowBackground(Color.clear).listRowInsets(EdgeInsets(top: 4, leading: 16, bottom: 4, trailing: 16))
                }
                ForEach(filtered) { n in
                    NavigationLink(value: n.id) { NoteRow(n: n, query: query) }
                        .swipeActions { Button(role: .destructive) { m.delete(n) } label: { Label("Delete", systemImage: "trash") } }
                        .swipeActions(edge: .leading) { Button { var c = n; c.pinned = !(n.pinned ?? false); m.upsert(c) } label: { Label(n.pinned == true ? "Unpin" : "Pin", systemImage: "pin") }.tint(Theme.accent) }
                }
                if filtered.isEmpty {
                    ContentUnavailableView(m.notes.isEmpty ? "No notes yet" : "Nothing matches", systemImage: "note.text", description: Text(m.notes.isEmpty ? "Tap + to write one. Notes are encrypted on this phone and sync with Bedrock on your PC." : "Try another word or tag."))
                        .listRowBackground(Color.clear)
                }
            }
            .listStyle(.insetGrouped)
            .searchable(text: $query, prompt: "Search notes, #tags")
            .refreshable { await m.sync() }
            .navigationTitle("Notes")
            .toolbar {
                ToolbarItem(placement: .topBarLeading) { SyncBadge() }
                ToolbarItem(placement: .topBarTrailing) {
                    Button { let n = Note.new(); m.upsert(n); path.append(n.id) } label: { Image(systemName: "square.and.pencil") }
                }
            }
            .navigationDestination(for: String.self) { id in NoteEditor(id: id, path: $path) }
            .onAppear { if ProcessInfo.processInfo.arguments.contains("-note"), path.isEmpty, let f = filtered.first { path.append(f.id) } }
        }
    }
}

struct NoteRow: View {
    let n: Note; let query: String
    /// list preview without Markdown punctuation
    static func preview(_ body: String) -> String {
        var t = body
        let rules: [(String, String)] = [
            (#"(?m)^\s*#{1,6}\s+"#, ""), (#"(?m)^\s*[-*+]\s+\[[ xX]\]\s+"#, ""), (#"(?m)^\s*[-*+]\s+"#, ""),
            (#"(?m)^\s*>\s?"#, ""), (#"\*\*|__|`"#, ""), (#"\[\[([^\]|]+)(\|[^\]]+)?\]\]"#, "$1"), (#"\[([^\]]+)\]\([^)]*\)"#, "$1"),
        ]
        for (p, r) in rules { t = t.replacingOccurrences(of: p, with: r, options: .regularExpression) }
        return t.split(whereSeparator: \.isNewline).map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }.joined(separator: " · ")
    }
    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack(spacing: 6) {
                if n.pinned == true { Image(systemName: "pin.fill").font(.caption2).foregroundStyle(Theme.accent) }
                Text(n.displayTitle).font(.body.weight(.semibold)).lineLimit(1)
                Spacer()
                Text(ago(n.updated)).font(.caption).foregroundStyle(.secondary)
            }
            Text(NoteRow.preview(n.body ?? ""))
                .font(.subheadline).foregroundStyle(.secondary).lineLimit(2)
            if let f = n.folder, !f.isEmpty { Label(f, systemImage: "folder").font(.caption2).foregroundStyle(.tertiary) }
        }.padding(.vertical, 2)
    }
}

struct SyncBadge: View {
    @EnvironmentObject var m: AppModel
    var body: some View {
        if m.state.link == nil {
            Button { m.showPair = true } label: { Label("Pair", systemImage: "link") .font(.footnote) }
        } else if m.syncing {
            ProgressView().controlSize(.small)
        } else if m.syncError != nil {
            Button { Task { await m.sync() } } label: { Image(systemName: "exclamationmark.icloud").foregroundStyle(Theme.warn) }
        } else {
            Image(systemName: "checkmark.icloud").foregroundStyle(Theme.good).font(.footnote)
        }
    }
}

struct NoteEditor: View {
    @EnvironmentObject var m: AppModel
    let id: String
    @Binding var path: [String]
    @State private var note = Note.new()
    @State private var reading = false
    @State private var newTag = ""
    @FocusState private var bodyFocus: Bool
    @State private var loaded = false

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 12) {
                TextField("Untitled", text: Binding(get: { note.title ?? "" }, set: { note.title = $0; commit() }), axis: .vertical)
                    .font(.system(size: 28, weight: .bold)).submitLabel(.next)
                ScrollView(.horizontal, showsIndicators: false) {
                    HStack(spacing: 6) {
                        Image(systemName: "tag").font(.caption).foregroundStyle(.secondary)
                        ForEach(note.tags ?? [], id: \.self) { t in
                            Button { note.tags?.removeAll { $0 == t }; commit() } label: {
                                HStack(spacing: 3) { Text("#" + t); Image(systemName: "xmark").font(.system(size: 8, weight: .bold)) }
                                    .font(.caption.weight(.medium)).padding(.horizontal, 8).padding(.vertical, 4)
                                    .background(Capsule().fill(Theme.accent.opacity(0.16))).foregroundStyle(Theme.accent2)
                            }.buttonStyle(.plain)
                        }
                        TextField("add tag", text: $newTag).font(.caption).frame(width: 90).textInputAutocapitalization(.never).autocorrectionDisabled()
                            .onSubmit { let t = newTag.trimmingCharacters(in: CharacterSet(charactersIn: "# ")); if !t.isEmpty { note.tags = Array(Set((note.tags ?? []) + [t])).sorted(); commit() }; newTag = "" }
                    }
                }
                if let f = note.folder, !f.isEmpty { Label(f, systemImage: "folder").font(.caption).foregroundStyle(.secondary) }
                Divider()
                if reading {
                    MarkdownView(text: note.body ?? "", fontSize: m.state.fontSize, onToggleTask: toggleTask, onWikiLink: openLink)
                        .frame(maxWidth: .infinity, alignment: .leading)
                } else {
                    TextField("Start writing… Markdown works.", text: Binding(get: { note.body ?? "" }, set: { note.body = $0; commit() }), axis: .vertical)
                        .font(.system(size: m.state.fontSize)).lineSpacing(m.state.fontSize * 0.25)
                        .focused($bodyFocus)
                        .frame(maxWidth: .infinity, minHeight: 300, alignment: .topLeading)
                }
            }
            .padding(.horizontal, 20).padding(.top, 8).padding(.bottom, 80)
        }
        .scrollDismissesKeyboard(.interactively)
        .navigationBarTitleDisplayMode(.inline)
        .toolbar {
            ToolbarItem(placement: .principal) {
                Picker("Mode", selection: $reading) { Text("Edit").tag(false); Text("Read").tag(true) }.pickerStyle(.segmented).frame(width: 150)
            }
            ToolbarItem(placement: .topBarTrailing) {
                Menu {
                    Button { note.pinned = !(note.pinned ?? false); commit() } label: { Label(note.pinned == true ? "Unpin" : "Pin", systemImage: "pin") }
                    ShareLink(item: "# \(note.displayTitle)\n\n\(note.body ?? "")") { Label("Share as text", systemImage: "square.and.arrow.up") }
                    Button(role: .destructive) { m.delete(note); path.removeAll() } label: { Label("Delete", systemImage: "trash") }
                } label: { Image(systemName: "ellipsis.circle") }
            }
            ToolbarItemGroup(placement: .keyboard) {
                Button { insert("**", "**") } label: { Image(systemName: "bold") }
                Button { insert("*", "*") } label: { Image(systemName: "italic") }
                Button { insertLine("- ") } label: { Image(systemName: "list.bullet") }
                Button { insertLine("- [ ] ") } label: { Image(systemName: "checklist") }
                Button { insertLine("## ") } label: { Image(systemName: "number") }
                Button { insert("[[", "]]") } label: { Image(systemName: "link") }
                Spacer()
                Button("Done") { bodyFocus = false }
            }
        }
        .onAppear {
            guard !loaded else { return }
            loaded = true
            if let n = m.state.notes.first(where: { $0.id == id }) { note = n }
            reading = m.state.noteMode == "read" && !(note.body ?? "").isEmpty
            if ProcessInfo.processInfo.arguments.contains("-read") { reading = true }
        }
    }

    @State private var pending: Task<Void, Never>?
    func commit() {
        pending?.cancel()
        let snapshot = note
        pending = Task { @MainActor in try? await Task.sleep(nanoseconds: 300_000_000); if !Task.isCancelled { m.upsert(snapshot) } }
    }
    func insert(_ a: String, _ b: String) { note.body = (note.body ?? "") + a + b; commit() }
    func insertLine(_ p: String) { var s = note.body ?? ""; if !s.isEmpty && !s.hasSuffix("\n") { s += "\n" }; note.body = s + p; commit() }
    func toggleTask(_ idx: Int) {
        var k = -1
        let lines = (note.body ?? "").components(separatedBy: "\n").map { line -> String in
            guard let r = line.range(of: #"^\s*[-*+] \[( |x|X)\]"#, options: .regularExpression) else { return line }
            k += 1; guard k == idx else { return line }
            var l = line; let box = l[r]
            l.replaceSubrange(r, with: box.contains("[ ]") ? box.replacingOccurrences(of: "[ ]", with: "[x]") : box.replacingOccurrences(of: "[x]", with: "[ ]").replacingOccurrences(of: "[X]", with: "[ ]"))
            return l
        }
        note.body = lines.joined(separator: "\n"); commit()
    }
    func openLink(_ title: String) {
        if let n = m.notes.first(where: { $0.displayTitle.lowercased() == title.lowercased() }) { path.append(n.id) }
        else { var n = Note.new(folder: note.folder ?? ""); n.title = title; m.upsert(n); path.append(n.id) }
    }
}
