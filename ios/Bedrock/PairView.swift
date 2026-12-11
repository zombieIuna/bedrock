import SwiftUI
import AVFoundation

// Pairing: scan the QR on the PC (or open its link) -> pinned TLS -> one-time code -> this phone's own token.
struct PairView: View {
    @EnvironmentObject var m: AppModel
    @Environment(\.dismiss) private var dismiss
    var initial: PairPayload?
    enum Stage { case scan, connecting(String), done(String), failed(String) }
    @State private var stage: Stage = .scan
    @State private var pasteText = ""

    var body: some View {
        NavigationStack {
            VStack(spacing: 22) {
                LinkAnimation(state: animState, pc: pcName, phone: UIDevice.current.name)
                    .frame(height: 150).padding(.top, 12)
                switch stage {
                case .scan:
                    Text("Scan the code on your PC").font(.title3.bold())
                    Text("Bedrock on the PC → Phone → Pair your iPhone").font(.subheadline).foregroundStyle(.secondary)
                    if m.demo { RoundedRectangle(cornerRadius: 22).fill(Theme.bg3).frame(height: 260) }
                    else {
                        QRScanner { code in handle(code) }
                            .frame(height: 260).clipShape(RoundedRectangle(cornerRadius: 22, style: .continuous))
                            .overlay(ScanFrame())
                    }
                    HStack {
                        TextField("…or paste the pairing link", text: $pasteText).textInputAutocapitalization(.never).autocorrectionDisabled().font(.footnote)
                        Button("Pair") { handle(pasteText) }.disabled(pasteText.isEmpty)
                    }.padding(12).background(RoundedRectangle(cornerRadius: 12).fill(Color(uiColor: .secondarySystemBackground)))
                case .connecting(let pc):
                    Text("Connecting to \(pc)…").font(.title3.bold())
                    Text("Checking it's really your PC (certificate pin), then pairing.").font(.subheadline).foregroundStyle(.secondary).multilineTextAlignment(.center)
                case .done(let pc):
                    Image(systemName: "checkmark.circle.fill").font(.system(size: 54)).foregroundStyle(Theme.good).transition(.scale.combined(with: .opacity))
                    Text("Paired with \(pc)").font(.title3.bold())
                    Text("Notes and rocks sync whenever Bedrock is open on the PC.").font(.subheadline).foregroundStyle(.secondary)
                    Button { dismiss() } label: { Text("Done").frame(maxWidth: .infinity).padding(.vertical, 6) }.buttonStyle(.borderedProminent)
                case .failed(let e):
                    Image(systemName: "exclamationmark.triangle.fill").font(.system(size: 44)).foregroundStyle(Theme.warn)
                    Text(e).font(.subheadline).multilineTextAlignment(.center)
                    Button("Try again") { withAnimation { stage = .scan } }.buttonStyle(.borderedProminent)
                }
                Spacer()
            }
            .padding(.horizontal, 22)
            .navigationTitle("Pair with your PC").navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .topBarLeading) { Button("Close") { dismiss() } } }
            .onAppear { if let p = initial { start(p) } else if m.demo { stage = .connecting("My PC") } }
        }
    }

    var pcName: String { switch stage { case .connecting(let p), .done(let p): return p; default: return "Your PC" } }
    var animState: LinkAnimation.State { switch stage { case .scan: return .idle; case .connecting: return .flowing; case .done: return .linked; case .failed: return .broken } }

    func handle(_ s: String) {
        guard let p = AppModel.parse(s) else { stage = .failed("That isn't a Bedrock pairing code."); return }
        start(p)
    }
    func start(_ p: PairPayload) {
        withAnimation { stage = .connecting(p.n) }
        Task {
            do { try await m.pair(p); withAnimation(.spring(response: 0.45, dampingFraction: 0.6)) { stage = .done(p.n) }; m.pairRequest = nil }
            catch { withAnimation { stage = .failed(error.localizedDescription) } }
        }
    }
}

// The same link animation as on the PC: dots flow while connecting, the wire turns green with a lock when paired.
struct LinkAnimation: View {
    enum State { case idle, flowing, linked, broken }
    let state: State; let pc: String; let phone: String
    @SwiftUI.State private var t: CGFloat = 0
    var body: some View {
        HStack(spacing: 10) {
            device("desktopcomputer", pc)
            GeometryReader { g in
                ZStack(alignment: .leading) {
                    Capsule().fill(state == .linked ? AnyShapeStyle(LinearGradient(colors: [Theme.accent, Theme.good], startPoint: .leading, endPoint: .trailing)) : AnyShapeStyle(Color.gray.opacity(0.25))).frame(height: 4)
                    if state == .flowing {
                        ForEach(0..<5) { i in
                            let p = (t + CGFloat(i) / 5).truncatingRemainder(dividingBy: 1)
                            Circle().fill(Theme.accent).frame(width: 9, height: 9).offset(x: p * (g.size.width - 9)).opacity(Foundation.sin(Double(p) * Double.pi))
                        }
                    }
                    if state == .linked {
                        Image(systemName: "lock.fill").font(.caption2).foregroundStyle(Theme.good).padding(7).background(Circle().fill(Color(uiColor: .systemBackground)))
                            .position(x: g.size.width / 2, y: g.size.height / 2).transition(.scale)
                    }
                    if state == .broken { Image(systemName: "xmark").foregroundStyle(Theme.bad).position(x: g.size.width / 2, y: g.size.height / 2) }
                }.frame(height: g.size.height)
            }.frame(height: 30)
            device("iphone", phone)
        }
        .onAppear { withAnimation(.linear(duration: 2.2).repeatForever(autoreverses: false)) { t = 1 } }
    }
    func device(_ icon: String, _ name: String) -> some View {
        VStack(spacing: 8) {
            Image(systemName: icon).font(.system(size: 28)).frame(width: 62, height: 62)
                .background(RoundedRectangle(cornerRadius: 18, style: .continuous).fill(state == .linked ? Theme.accent.opacity(0.2) : Color.gray.opacity(0.15)))
                .foregroundStyle(state == .linked ? Theme.accent2 : .primary)
                .overlay(RoundedRectangle(cornerRadius: 18, style: .continuous).stroke(Theme.accent.opacity(state == .flowing ? 0.5 : 0), lineWidth: 2).scaleEffect(state == .flowing ? 1.25 : 1).opacity(state == .flowing ? 0 : 1).animation(.easeOut(duration: 1.4).repeatForever(autoreverses: false), value: state == .flowing))
            Text(name).font(.caption).foregroundStyle(.secondary).lineLimit(1).frame(width: 90)
        }
    }
}

struct ScanFrame: View {
    var body: some View {
        GeometryReader { g in
            let s = min(g.size.width, g.size.height) * 0.62, l: CGFloat = 26
            Path { p in
                let r = CGRect(x: (g.size.width - s) / 2, y: (g.size.height - s) / 2, width: s, height: s)
                for (c, dx, dy) in [(CGPoint(x: r.minX, y: r.minY), 1.0, 1.0), (CGPoint(x: r.maxX, y: r.minY), -1.0, 1.0), (CGPoint(x: r.minX, y: r.maxY), 1.0, -1.0), (CGPoint(x: r.maxX, y: r.maxY), -1.0, -1.0)] {
                    p.move(to: CGPoint(x: c.x + dx * l, y: c.y)); p.addLine(to: c); p.addLine(to: CGPoint(x: c.x, y: c.y + dy * l))
                }
            }.stroke(Theme.accent, style: StrokeStyle(lineWidth: 4, lineCap: .round, lineJoin: .round))
        }
    }
}

struct QRScanner: UIViewControllerRepresentable {
    let onCode: (String) -> Void
    func makeUIViewController(context: Context) -> ScannerVC { let v = ScannerVC(); v.onCode = onCode; return v }
    func updateUIViewController(_ vc: ScannerVC, context: Context) {}
}

final class ScannerVC: UIViewController, AVCaptureMetadataOutputObjectsDelegate {
    var onCode: ((String) -> Void)?
    private let session = AVCaptureSession()
    private var preview: AVCaptureVideoPreviewLayer?
    private var fired = false
    override func viewDidLoad() {
        super.viewDidLoad(); view.backgroundColor = .black
        AVCaptureDevice.requestAccess(for: .video) { ok in DispatchQueue.main.async { ok ? self.setup() : self.denied() } }
    }
    private func setup() {
        guard let dev = AVCaptureDevice.default(for: .video), let input = try? AVCaptureDeviceInput(device: dev), session.canAddInput(input) else { return denied() }
        session.addInput(input)
        let out = AVCaptureMetadataOutput()
        guard session.canAddOutput(out) else { return }
        session.addOutput(out); out.setMetadataObjectsDelegate(self, queue: .main); out.metadataObjectTypes = [.qr]
        let p = AVCaptureVideoPreviewLayer(session: session); p.videoGravity = .resizeAspectFill; p.frame = view.bounds
        view.layer.addSublayer(p); preview = p
        DispatchQueue.global(qos: .userInitiated).async { self.session.startRunning() }
    }
    private func denied() {
        let l = UILabel(); l.text = "Camera is off for Bedrock.\nSettings → Bedrock → Camera, or paste the link below."
        l.numberOfLines = 0; l.textAlignment = .center; l.textColor = .secondaryLabel; l.font = .preferredFont(forTextStyle: .footnote)
        l.frame = view.bounds.insetBy(dx: 20, dy: 20); l.autoresizingMask = [.flexibleWidth, .flexibleHeight]; view.addSubview(l)
    }
    override func viewDidLayoutSubviews() { super.viewDidLayoutSubviews(); preview?.frame = view.bounds }
    override func viewWillDisappear(_ animated: Bool) { super.viewWillDisappear(animated); if session.isRunning { session.stopRunning() } }
    func metadataOutput(_ output: AVCaptureMetadataOutput, didOutput objects: [AVMetadataObject], from connection: AVCaptureConnection) {
        guard !fired, let s = (objects.first as? AVMetadataMachineReadableCodeObject)?.stringValue, s.hasPrefix("bedrock://") else { return }
        fired = true
        UINotificationFeedbackGenerator().notificationOccurred(.success)
        session.stopRunning()
        onCode?(s)
    }
}
