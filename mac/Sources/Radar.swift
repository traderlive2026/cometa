import Network
import AppKit

/// Um aparelho com o Cometa que apareceu na rede.
struct Nearby {
    var id: Data; var name: String; var kind: String; var hosts: [String]; var port: UInt16
    /// Sistema e versão do Cometa, quando o aparelho conta; [browses]: computador que deixa ver a pasta Downloads.
    var system = "", version = "", browses = false
    var computer: Bool { kind == "mac" || kind == "pc" }
    func dial() throws -> Sock {
        for h in hosts { if let s = try? Client.dial(h, port) { return s } }
        throw WireError.closed
    }
}

/// Procura aparelhos só entre [start] e [stop]: com a janela fechada não há busca nenhuma.
final class Search: NSObject, NetServiceBrowserDelegate, NetServiceDelegate {
    private var browser: NetServiceBrowser?
    private var seen: [NetService] = []
    private var found: [String: Nearby] = [:]
    private let me: Data
    var changed: ([Nearby]) -> Void = { _ in }
    init(me: Data) { self.me = me }

    func start() {
        guard browser == nil else { return }
        let b = NetServiceBrowser(); b.delegate = self; browser = b
        b.searchForServices(ofType: "_cometa._tcp.", inDomain: "local.")
        let t = Timer(timeInterval: 1, repeats: true) { [weak self] _ in self?.beat() }
        RunLoop.main.add(t, forMode: .common); beating = t
        beat()
    }
    /// Já vistos que respondem agora no endereço de antes aparecem sem esperar o aviso da rede.
    private var live: [Data: (n: Nearby, ok: Date)] = [:]
    private var added = Set<Data>()
    private var beating: Timer?
    /// Sem resposta por este tempo, o aparelho sai da tela.
    private static let grace: TimeInterval = 3.5
    private func beat() {
        var all = live.values.map { $0.n }, ids = Set(all.map { $0.id })
        for n in Self.known() where !ids.contains(n.id) { ids.insert(n.id); all.append(n) }
        all.forEach(probe)
        publish()
    }
    private static func known() -> [Nearby] {
        (UserDefaults.standard.stringArray(forKey: "vistos") ?? []).compactMap { line in
            let f = line.components(separatedBy: "\t")
            guard f.count == 8, let id = Data(base64Encoded: f[0]), id.count == 16, let port = UInt16(f[3]), port > 0 else { return nil }
            var n = Nearby(id: id, name: f[1], kind: f[2], hosts: [f[4]], port: port)
            n.system = f[5]; n.version = f[6]; n.browses = f[7] == "1"
            return n
        }
    }
    private static func remember(_ seen: [Nearby]) {
        guard !seen.isEmpty else { return }
        var ids = Set<Data>()
        let all = (seen + known()).filter { ids.insert($0.id).inserted }.prefix(12)
        func clean(_ s: String) -> String { s.replacingOccurrences(of: "\t", with: " ") }
        UserDefaults.standard.set(all.map { [$0.id.base64EncodedString(), clean($0.name), clean($0.kind), "\($0.port)", $0.hosts.first ?? "", clean($0.system), clean($0.version), $0.browses ? "1" : "0"].joined(separator: "\t") }, forKey: "vistos")
    }
    /// Uma batida na porta: quem atende está ligado, com o Cometa aberto.
    private func probe(_ n: Nearby) {
        guard n.id != me, let host = n.hosts.first, let port = NWEndpoint.Port(rawValue: n.port) else { return }
        let c = NWConnection(host: NWEndpoint.Host(host), port: port, using: .tcp)
        let run = browser
        c.stateUpdateHandler = { [weak self] st in
            guard case .ready = st else { return }
            c.cancel()
            if let self, self.browser != nil, self.browser === run { self.live[n.id] = (self.live[n.id]?.n ?? n, Date()); self.publish() }
        }
        c.start(queue: .main)
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.5) { c.stateUpdateHandler = nil; c.cancel() }
    }
    func stop() {
        browser?.stop(); browser = nil
        seen.forEach { $0.delegate = nil; $0.stop() }; seen = []; found = [:]; live = [:]; added = []; beating?.invalidate(); beating = nil
    }
    /// A rede contou algo: aparece na hora; depois quem mantém na tela é a batida na porta.
    private func tell() {
        var one: [Data: Nearby] = [:]
        for n in found.values { one[n.id] = n }
        Self.remember(Array(one.values))
        for (id, n) in one {
            if added.insert(id).inserted { live[id] = (n, Date()) } else if let v = live[id] { live[id] = (n, v.ok) }
        }
        publish()
    }
    private func publish() {
        live = live.filter { Date().timeIntervalSince($0.value.ok) <= Self.grace }
        changed(live.values.map { $0.n }.sorted { ($0.name, $0.id.base64EncodedString()) < ($1.name, $1.id.base64EncodedString()) })
    }
    func netServiceBrowser(_ b: NetServiceBrowser, didFind s: NetService, moreComing: Bool) {
        seen.append(s); s.delegate = self; s.resolve(withTimeout: 8)
    }
    func netServiceBrowser(_ b: NetServiceBrowser, didRemove s: NetService, moreComing: Bool) {
        seen.removeAll { $0.name == s.name }
        if found.removeValue(forKey: s.name) != nil { tell() }
    }
    func netServiceDidResolveAddress(_ s: NetService) {
        guard browser != nil, let txt = s.txtRecordData() else { return }
        let t = NetService.dictionary(fromTXTRecord: txt)
        func text(_ k: String) -> String? { t[k].map { String(decoding: $0, as: UTF8.self) } }
        guard let hex = text("id"), hex.count == 32, let port = UInt16(exactly: s.port) else { return }
        let id = Data(stride(from: 0, to: 32, by: 2).compactMap { i -> UInt8? in
            UInt8(hex.dropFirst(i).prefix(2), radix: 16)
        })
        guard id.count == 16, id != me else { return }
        // IPv4 primeiro.
        let hosts = (s.addresses ?? []).sorted { $0.count < $1.count }.compactMap { a -> String? in
            var h = [CChar](repeating: 0, count: Int(NI_MAXHOST))
            let r = a.withUnsafeBytes { p in
                getnameinfo(p.baseAddress!.assumingMemoryBound(to: sockaddr.self), socklen_t(a.count), &h, socklen_t(h.count), nil, 0, NI_NUMERICHOST)
            }
            return r == 0 ? String(cString: h) : nil
        }
        guard !hosts.isEmpty else { return }
        var n = Nearby(id: id, name: text("nome") ?? s.name, kind: text("tipo") ?? "mac", hosts: hosts, port: port)
        n.system = text("so") ?? ""; n.version = text("v") ?? ""; n.browses = text("navega") == "1"
        found[s.name] = n
        tell()
    }
}

/// A tela dos aparelhos por perto. Desenhada em 1000 x 625 e ampliada ou reduzida inteira.
final class RadarView: NSView {
    static let base = NSSize(width: 1000, height: 625)
    var devices: [Nearby] = [] { didSet { needsDisplay = true } }
    var note = "" { didSet { needsDisplay = true } }
    var paused = false { didSet { needsDisplay = true } }
    var tap: (Nearby) -> Void = { _ in }
    var details: (Nearby?) -> [String] = { _ in [] }
    /// Cartão com as informações de um aparelho (botão direito); nulo = fechado.
    var card: [String]? { didSet { needsDisplay = true } }
    var drop: (Nearby, [URL]) -> Void = { _, _ in }
    var wake: () -> Void = {}
    var escape: () -> Void = {}
    private var hot: Data? { didSet { if hot != oldValue { needsDisplay = true } } }
    private static let spots: [NSPoint] = [
        NSPoint(x: 230, y: 215), NSPoint(x: 770, y: 215), NSPoint(x: 185, y: 405), NSPoint(x: 815, y: 405),
        NSPoint(x: 500, y: 485), NSPoint(x: 85, y: 290), NSPoint(x: 915, y: 290), NSPoint(x: 335, y: 510), NSPoint(x: 665, y: 510)]

    override var isFlipped: Bool { true }
    override var acceptsFirstResponder: Bool { true }
    override func acceptsFirstMouse(for e: NSEvent?) -> Bool { true }
    override init(frame: NSRect) { super.init(frame: frame); registerForDraggedTypes([.fileURL]) }
    required init?(coder: NSCoder) { fatalError() }

    private var k: CGFloat { bounds.width / Self.base.width }
    private func logical(_ p: NSPoint) -> NSPoint { NSPoint(x: p.x / k, y: p.y / k) }
    private func device(_ p: NSPoint) -> Nearby? {
        let q = logical(p)
        return zip(devices, Self.spots).first { hypot(q.x - $1.x, q.y - $1.y) < 62 }?.0
    }

    override func draw(_ dirty: NSRect) {
        NSGraphicsContext.saveGraphicsState(); defer { NSGraphicsContext.restoreGraphicsState() }
        let z = NSAffineTransform(); z.scale(by: k); z.concat()
        let b = NSRect(origin: .zero, size: Self.base).insetBy(dx: 2, dy: 2)
        let shape = NSBezierPath(roundedRect: b, xRadius: 26, yRadius: 26)
        NSColor.black.setFill(); shape.fill()
        shape.addClip()
        let c = NSPoint(x: 500, y: 330)
        for (r, a) in [(85.0, 0.55), (150.0, 0.34), (218.0, 0.2)] {
            let p = NSBezierPath(ovalIn: NSRect(x: c.x - r, y: c.y - r, width: 2 * r, height: 2 * r))
            NSGraphicsContext.saveGraphicsState()
            let glow = NSShadow(); glow.shadowBlurRadius = 16 * k; glow.shadowColor = Look.gold.withAlphaComponent(a); glow.set()
            p.lineWidth = 1.5; Look.gold.withAlphaComponent(a).setStroke(); p.stroke()
            NSGraphicsContext.restoreGraphicsState()
        }
        Look.write("Cometa", 26, Look.text, .bold, in: NSRect(x: 0, y: 34, width: 1000, height: 34))
        let sub = NSMutableParagraphStyle(); sub.alignment = .center
        ("DISPOSITIVOS POR PERTO" as NSString).draw(in: NSRect(x: 0, y: 74, width: 1000, height: 18), withAttributes:
            [.font: NSFont.systemFont(ofSize: 12, weight: .semibold), .foregroundColor: Look.gold, .kern: 4.5, .paragraphStyle: sub])

        disc(c, 44, "laptopcomputer", "Este Mac", strong: true, lit: false)
        for (d, p) in zip(devices, Self.spots) {
            let icon = ["cel": "iphone.gen2", "tab": "ipad", "tv": "tv", "pc": "desktopcomputer"][d.kind] ?? "laptopcomputer"
            // Cada sistema com a sua cor e o nome embaixo.
            let tint = d.kind == "pc" ? NSColor(srgbRed: 0.49, green: 0.72, blue: 0.91, alpha: 1) : d.kind == "mac" ? NSColor(srgbRed: 0.85, green: 0.85, blue: 0.87, alpha: 1) : Look.gold
            // Brilho em volta do aro, na cor do sistema.
            tint.withAlphaComponent(0.05).setStroke()
            for glow in stride(from: 9, through: 1, by: -1) {
                let ring = NSBezierPath(ovalIn: NSRect(x: p.x - 38, y: p.y - 38, width: 76, height: 76)); ring.lineWidth = CGFloat(glow * 4); ring.stroke()
            }
            disc(p, 38, icon, d.name, strong: false, lit: hot == d.id, tint: tint, width: 3)
            let system = d.kind == "pc" ? "Windows" : d.kind == "mac" ? "Mac" : d.kind == "tv" ? "TV" : "Android"
            let st = NSMutableParagraphStyle(); st.alignment = .center
            (system as NSString).draw(in: NSRect(x: p.x - 85, y: p.y + 38 + 28, width: 170, height: 18), withAttributes:
                [.font: NSFont.systemFont(ofSize: 12, weight: .semibold), .foregroundColor: tint, .paragraphStyle: st])
        }
        var line = note
        if line.isEmpty && paused { line = "Busca pausada. Clique para buscar de novo." }
        else if line.isEmpty && devices.isEmpty { line = "Abra o Cometa no outro aparelho, no mesmo Wi-Fi." }
        Look.write(line, 14, paused || !note.isEmpty ? Look.gold : Look.soft, .regular, in: NSRect(x: 40, y: 578, width: 920, height: 20))

        let edge = NSBezierPath(roundedRect: b, xRadius: 26, yRadius: 26)
        edge.lineWidth = 3; Look.gold.withAlphaComponent(0.55).setStroke(); edge.stroke()
        // Três pontinhos: fechar e outras opções.
        Look.gold.setFill()
        for i in -1...1 { NSBezierPath(ovalIn: NSRect(x: 950 + CGFloat(i * 10) - 3, y: 37, width: 6, height: 6)).fill() }
        // Por aqui se puxa para aumentar ou diminuir.
        let grip = NSBezierPath(); grip.appendArc(withCenter: NSPoint(x: b.maxX - 30, y: b.maxY - 30), radius: 19, startAngle: 18, endAngle: 72)
        grip.lineWidth = 3; grip.lineCapStyle = .round; Look.gold.setStroke(); grip.stroke()

        if let card {
            NSColor.black.withAlphaComponent(0.65).setFill(); NSRect(origin: .zero, size: Self.base).fill(using: .sourceOver)
            let box = NSRect(x: 270, y: 160, width: 460, height: CGFloat(46 + card.count * 30))
            let path = NSBezierPath(roundedRect: box, xRadius: 18, yRadius: 18)
            Look.dark.setFill(); path.fill(); path.lineWidth = 2; Look.gold.withAlphaComponent(0.7).setStroke(); path.stroke()
            for (i, t) in card.enumerated() {
                (t as NSString).draw(in: NSRect(x: box.minX + 24, y: box.minY + 24 + CGFloat(i * 30), width: box.width - 48, height: 24), withAttributes:
                    [.font: NSFont.systemFont(ofSize: 17, weight: i == 0 ? .semibold : .regular), .foregroundColor: i == 0 ? Look.gold : Look.text])
            }
        }
    }
    /// Botão direito: informações do aparelho (ou deste Mac).
    func inspect(_ p: NSPoint) {
        let q = logical(p)
        if let d = device(p) { card = details(d) } else if hypot(q.x - 500, q.y - 330) < 62 { card = details(nil) }
    }
    override func rightMouseDown(with e: NSEvent) { if card != nil { card = nil } else { inspect(convert(e.locationInWindow, from: nil)) } }

    private func disc(_ c: NSPoint, _ r: CGFloat, _ icon: String, _ name: String, strong: Bool, lit: Bool, tint: NSColor = Look.gold, width: CGFloat = 1.5) {
        let p = NSBezierPath(ovalIn: NSRect(x: c.x - r, y: c.y - r, width: 2 * r, height: 2 * r))
        (lit ? NSColor(srgbRed: 0.2, green: 0.15, blue: 0.1, alpha: 1) : Look.dark).setFill(); p.fill()
        p.lineWidth = lit ? width + 1.5 : strong ? 2.5 : width; tint.setStroke(); p.stroke()
        if let i = Look.symbol(icon, r * 0.72, tint) ?? Look.symbol("iphone", r * 0.72, tint) {
            i.draw(in: NSRect(x: c.x - i.size.width / 2, y: c.y - i.size.height / 2, width: i.size.width, height: i.size.height),
                   from: .zero, operation: .sourceOver, fraction: 1, respectFlipped: true, hints: nil)
        }
        Look.write(name, 14, Look.text, .semibold, in: NSRect(x: c.x - 85, y: c.y + r + 8, width: 170, height: 19))
    }

    // MARK: Mouse

    private var pulling: (NSRect, NSPoint)?
    private func options() -> NSMenu {
        let m = NSMenu()
        for (title, action) in [("Buscar de novo", #selector(again)), ("Informações deste Mac", #selector(mine)), ("Fechar", #selector(shut))] {
            m.addItem(withTitle: title, action: action, keyEquivalent: "").target = self
        }
        return m
    }
    @objc private func again() { wake() }
    @objc private func mine() { card = details(nil) }
    @objc private func shut() { escape() }
    override func mouseDown(with e: NSEvent) {
        let p = convert(e.locationInWindow, from: nil), q = logical(p)
        if card != nil { card = nil; return }
        if e.modifierFlags.contains(.control) { inspect(p); return }
        if q.x > 945 && q.y > 570, let w = window { pulling = (w.frame, NSEvent.mouseLocation) }
        else if abs(q.x - 950) < 28 && abs(q.y - 40) < 22 { NSMenu.popUpContextMenu(options(), with: e, for: self) }
        else if let d = device(p) { tap(d) }
        else if paused { wake() }
        else { window?.performDrag(with: e) }
    }
    override func mouseDragged(with e: NSEvent) {
        guard let (f, m) = pulling, let w = window as? Radar.Panel else { return }
        let n = NSEvent.mouseLocation
        w.size(max(f.width + n.x - m.x, (f.height + m.y - n.y) * Self.base.width / Self.base.height), from: f)
    }
    override func mouseUp(with e: NSEvent) {
        if pulling != nil { pulling = nil; UserDefaults.standard.set(Double(bounds.width), forKey: "larguraRadar") }
    }
    override func keyDown(with e: NSEvent) { if e.keyCode == 53 { if card != nil { card = nil } else { escape() } } }

    private func urls(_ i: NSDraggingInfo) -> [URL] {
        i.draggingPasteboard.readObjects(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) as? [URL] ?? []
    }
    private func over(_ i: NSDraggingInfo) -> NSDragOperation {
        hot = urls(i).isEmpty ? nil : device(convert(i.draggingLocation, from: nil))?.id
        return hot == nil ? [] : .copy
    }
    override func draggingEntered(_ i: NSDraggingInfo) -> NSDragOperation { over(i) }
    override func draggingUpdated(_ i: NSDraggingInfo) -> NSDragOperation { over(i) }
    override func draggingExited(_ i: NSDraggingInfo?) { hot = nil }
    override func draggingEnded(_ i: NSDraggingInfo) { hot = nil }
    override func performDragOperation(_ i: NSDraggingInfo) -> Bool {
        let u = urls(i); hot = nil
        guard !u.isEmpty, let d = device(convert(i.draggingLocation, from: nil)) else { return false }
        drop(d, u); return true
    }
}

/// A janela: abre pelo menu, fica até a pessoa fechar, e só procura enquanto está aberta.
final class Radar {
    final class Panel: NSPanel {
        override var canBecomeKey: Bool { true }
        func size(_ width: CGFloat, from f: NSRect) {
            let s = (screen ?? NSScreen.main)?.visibleFrame.size ?? NSSize(width: 1400, height: 900)
            let w = min(max(width, 520), s.width, s.height * 1.6).rounded(), h = (w / 1.6).rounded()
            setFrame(NSRect(x: f.minX, y: f.maxY - h, width: w, height: h), display: true)
        }
    }

    private let hub: Hub
    let view = RadarView(frame: NSRect(x: 0, y: 0, width: 760, height: 475))
    private lazy var search = Search(me: hub.store.me)
    private lazy var panel: Panel = {
        let p = Panel(contentRect: view.frame, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: true)
        p.isOpaque = false; p.backgroundColor = .clear; p.hasShadow = true; p.level = .floating; p.hidesOnDeactivate = false
        p.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]; p.isReleasedWhenClosed = false
        view.autoresizingMask = [.width, .height]; p.contentView = view
        return p
    }()
    private var shown = false
    private var rest: Timer?, clear: Timer?

    init(_ h: Hub) {
        hub = h
        view.tap = { [weak self] d in self?.tapped(d) }
        view.details = { [weak h] d in
            guard let h else { return [] }
            if let d { return h.info(d) }
            let ips = (Host.current().addresses).filter { $0.contains(".") && !$0.hasPrefix("127.") }
            return ["Nome: \(h.name)", "Este Mac", "IP: \(ips.prefix(3).joined(separator: ", "))"]
        }
        view.drop = { [weak self] d, u in self?.go(d, u) }
        view.wake = { [weak self] in self?.look() }
        view.escape = { [weak self] in self?.close() }
    }

    var isOpen: Bool { shown }

    func open() {
        let s = (NSScreen.main ?? NSScreen.screens.first)?.visibleFrame ?? .zero
        let saved = UserDefaults.standard.double(forKey: "larguraRadar")
        panel.size(saved > 0 ? saved : 760, from: panel.frame)
        panel.setFrameOrigin(NSPoint(x: s.midX - panel.frame.width / 2, y: s.midY - panel.frame.height / 2))
        panel.makeKeyAndOrderFront(nil); panel.makeFirstResponder(view)
        view.note = ""; view.card = nil; look()
        shown = true
    }
    func close() {
        shown = false; rest?.invalidate(); clear?.invalidate(); search.stop(); view.devices = []; panel.orderOut(nil)
    }

    /// Sem achar ninguém em 5 minutos, para de procurar.
    private func look() {
        view.paused = false
        search.changed = { [weak self] l in
            guard let self else { return }
            self.view.devices = l
            if l.isEmpty { self.tire() } else { self.rest?.invalidate() }
        }
        search.start(); tire()
    }
    private func tire() {
        rest?.invalidate()
        rest = Timer.scheduledTimer(withTimeInterval: 300, repeats: false) { [weak self] _ in self?.search.stop(); self?.view.paused = true }
    }

    private func tapped(_ d: Nearby) {
        if !d.computer || d.browses { go(d, []); return }
        // Em um computador com Cometa antigo, o clique serve para escolher o que enviar.
        let o = NSOpenPanel(); o.allowsMultipleSelection = true; o.canChooseDirectories = true; o.message = "Enviar para \(d.name)"
        o.prompt = "Enviar"
        NSApp.activate(ignoringOtherApps: true)
        if o.runModal() == .OK { go(d, o.urls) }
    }
    private func go(_ d: Nearby, _ files: [URL]) {
        // A tela continua aberta: só a pessoa fecha.
        hub.reach(d, files: files, say: { [weak self] t in self?.say(t) }) { _ in }
    }
    private func say(_ t: String) {
        view.note = t; clear?.invalidate()
        clear = Timer.scheduledTimer(withTimeInterval: 8, repeats: false) { [weak self] _ in self?.view.note = "" }
    }
}
