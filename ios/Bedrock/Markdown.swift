import SwiftUI

// Small block-level Markdown renderer (headings, lists, tasks, quotes, code, rules); inline styling comes from
// Foundation's Markdown parser. Tasks can be ticked right in the reading view.
struct MarkdownView: View {
    let text: String
    var fontSize: Double = 17
    var onToggleTask: ((Int) -> Void)? = nil
    var onWikiLink: ((String) -> Void)? = nil

    enum Block: Hashable {
        case heading(Int, String), bullet(Int, String), numbered(String, String), task(Int, Bool, String, Int)
        case quote(String), code(String), rule, para(String)
    }

    var blocks: [Block] {
        var out: [Block] = []; var para: [String] = []; var code: [String]? = nil; var taskIndex = 0
        func flush() { if !para.isEmpty { out.append(.para(para.joined(separator: " "))); para = [] } }
        for raw in text.components(separatedBy: "\n") {
            if raw.hasPrefix("```") { if let c = code { out.append(.code(c.joined(separator: "\n"))); code = nil } else { flush(); code = [] }; continue }
            if code != nil { code!.append(raw); continue }
            let line = raw.trimmingCharacters(in: .whitespaces)
            let indent = (raw.prefix { $0 == " " }.count) / 2
            if line.isEmpty { flush(); continue }
            if let m = line.firstMatch(of: #/^(#{1,6})\s+(.*)$/#) { flush(); out.append(.heading(m.1.count, String(m.2))); continue }
            if line == "---" || line == "***" { flush(); out.append(.rule); continue }
            if let m = line.firstMatch(of: #/^[-*+]\s+\[( |x|X)\]\s+(.*)$/#) { flush(); out.append(.task(indent, m.1 != " ", String(m.2), taskIndex)); taskIndex += 1; continue }
            if let m = line.firstMatch(of: #/^[-*+]\s+(.*)$/#) { flush(); out.append(.bullet(indent, String(m.1))); continue }
            if let m = line.firstMatch(of: #/^(\d+)\.\s+(.*)$/#) { flush(); out.append(.numbered(String(m.1), String(m.2))); continue }
            if let m = line.firstMatch(of: #/^>\s?(.*)$/#) { flush(); out.append(.quote(String(m.1))); continue }
            para.append(line)
        }
        if let c = code { out.append(.code(c.joined(separator: "\n"))) }
        flush()
        return out
    }

    func inline(_ s: String) -> AttributedString {
        // [[note]] -> link, #tag -> tinted
        var src = ""
        var rest = Substring(s)
        while let m = rest.firstMatch(of: #/\[\[([^\]|]+)(?:\|([^\]]+))?\]\]/#) {
            src += rest[..<m.range.lowerBound]
            let target = String(m.1), label = m.2.map(String.init) ?? target
            let enc = target.addingPercentEncoding(withAllowedCharacters: .alphanumerics) ?? target
            src += "[\(label)](bedrock-note://n/\(enc))"
            rest = rest[m.range.upperBound...]
        }
        src += rest
        src = src.replacingOccurrences(of: #"(^|\s)#([\p{L}\p{N}_\-/]+)"#, with: "$1**#$2**", options: .regularExpression)
        var a = (try? AttributedString(markdown: src, options: .init(interpretedSyntax: .inlineOnlyPreservingWhitespace))) ?? AttributedString(s)
        for run in a.runs where run.link != nil { a[run.range].foregroundColor = Theme.accent2 }
        return a
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            ForEach(Array(blocks.enumerated()), id: \.offset) { _, b in
                switch b {
                case .heading(let l, let t):
                    Text(inline(t)).font(.system(size: fontSize * [1.6, 1.38, 1.2, 1.08, 1, 1][min(l, 6) - 1], weight: .bold)).padding(.top, l <= 2 ? 8 : 4)
                case .bullet(let i, let t):
                    HStack(alignment: .firstTextBaseline, spacing: 8) { Text("•").foregroundStyle(.secondary); Text(inline(t)) }.padding(.leading, CGFloat(i) * 18)
                case .numbered(let n, let t):
                    HStack(alignment: .firstTextBaseline, spacing: 8) { Text(n + ".").foregroundStyle(.secondary).monospacedDigit(); Text(inline(t)) }
                case .task(let i, let done, let t, let idx):
                    Button { onToggleTask?(idx) } label: {
                        HStack(alignment: .firstTextBaseline, spacing: 10) {
                            Image(systemName: done ? "checkmark.square.fill" : "square").foregroundStyle(done ? Theme.accent : .secondary)
                            Text(inline(t)).strikethrough(done).foregroundStyle(done ? .secondary : .primary)
                        }
                    }.buttonStyle(.plain).padding(.leading, CGFloat(i) * 18)
                case .quote(let t):
                    Text(inline(t)).foregroundStyle(.secondary).padding(.leading, 12).overlay(alignment: .leading) { Rectangle().fill(Theme.accent).frame(width: 3) }
                case .code(let t):
                    ScrollView(.horizontal, showsIndicators: false) { Text(t).font(.system(size: fontSize * 0.85, design: .monospaced)).padding(12) }
                        .background(RoundedRectangle(cornerRadius: 10).fill(Color(uiColor: .secondarySystemBackground)))
                case .rule:
                    Divider().padding(.vertical, 6)
                case .para(let t):
                    Text(inline(t))
                }
            }
        }
        .font(.system(size: fontSize))
        .lineSpacing(fontSize * 0.25)
        .textSelection(.enabled)
        .environment(\.openURL, OpenURLAction { url in
            if url.scheme == "bedrock-note" { onWikiLink?((url.absoluteString.components(separatedBy: "bedrock-note://n/").last ?? "").removingPercentEncoding ?? ""); return .handled }
            return .systemAction
        })
    }
}
