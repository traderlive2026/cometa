import AppKit

enum Look {
    static let gold = NSColor(srgbRed: 0.847, green: 0.706, blue: 0.514, alpha: 1)
    static let dark = NSColor(srgbRed: 0.043, green: 0.039, blue: 0.035, alpha: 1)
    static let text = NSColor(srgbRed: 0.957, green: 0.945, blue: 0.925, alpha: 1)
    static let soft = NSColor(srgbRed: 0.64, green: 0.61, blue: 0.57, alpha: 1)
    static let glow = NSGradient(colorsAndLocations: (NSColor(srgbRed: 0.42, green: 0.31, blue: 0.18, alpha: 1), 0),
        (NSColor(srgbRed: 0.2, green: 0.15, blue: 0.1, alpha: 1), 0.35), (dark, 1))!

    static func write(_ s: String, _ size: CGFloat, _ c: NSColor, _ weight: NSFont.Weight, in r: NSRect) {
        let p = NSMutableParagraphStyle(); p.alignment = .center; p.lineBreakMode = .byTruncatingMiddle
        (s as NSString).draw(in: r, withAttributes: [.font: NSFont.systemFont(ofSize: size, weight: weight), .foregroundColor: c, .paragraphStyle: p])
    }
    static func symbol(_ n: String, _ size: CGFloat, _ c: NSColor) -> NSImage? {
        NSImage(systemSymbolName: n, accessibilityDescription: nil)?
            .withSymbolConfiguration(.init(pointSize: size, weight: .regular).applying(.init(paletteColors: [c])))
    }
}

/// O celular no canto da tela: solte arquivos em cima dele e eles vão direto.
final class PhoneView: NSView {
    private let hub: Hub
    let browser: Browser
    /// Grande: mostra a Galeria e os Arquivos. Pequeno: o celular de sempre.
    var big = false { didSet {
        guard big != oldValue else { return }
        browser.isHidden = !big
        if big { browser.show(files: browser.files) } else { browser.clear() }
        needsLayout = true; needsDisplay = true
    } }
    /// Abre o radar; quem liga é o app.
    static var radar: () -> Void = {}
    @objc private func found() { Self.radar() }
    /// Os três pontinhos discretos que abrem as opções.
    private lazy var dots: Tap = Tap("•••", bare: true) { [weak self] in
        guard let self, let m = self.menu(for: NSEvent()) else { return }
        m.popUp(positioning: nil, at: NSPoint(x: self.dots.frame.minX, y: self.dots.frame.maxY), in: self)
    }
    private var hot = false { didSet { if hot != oldValue { needsDisplay = true } } }
    /// TV e computador: deitados.
    var tv: Bool { hub.phoneKind == "tv" || hub.computer }
    var computer: Bool { hub.computer }
    /// A TV deixa um espaço embaixo para os pés.
    private var body: NSRect { var r = bounds.insetBy(dx: 14, dy: 14); if tv { r.size.height -= 10 }; return r }

    init(_ h: Hub, _ r: NSRect) {
        hub = h; browser = Browser(h); super.init(frame: r)
        addSubview(browser); addSubview(dots); browser.isHidden = true
        registerForDraggedTypes([.fileURL])
        setAccessibilityElement(true); setAccessibilityRole(.group)
    }
    required init?(coder: NSCoder) { fatalError() }
    override var isFlipped: Bool { true }
    override func acceptsFirstMouse(for e: NSEvent?) -> Bool { true }

    override func layout() {
        super.layout()
        browser.frame = hub.computer ? bounds.insetBy(dx: 16, dy: 12) : bounds.insetBy(dx: 28, dy: 24)
        if tv && !hub.computer { browser.frame.size.height -= 10 }
        dots.frame = NSRect(x: bounds.width - (hub.computer ? 46 : 58), y: hub.computer ? 13 : 24, width: 30, height: 22)
    }

    override func draw(_ dirty: NSRect) {
        // Outro computador: só a tela, com cantos redondos e um aro dourado.
        if hub.computer {
            let s = NSBezierPath(roundedRect: bounds.insetBy(dx: 1, dy: 1), xRadius: 26, yRadius: 26)
            Look.dark.setFill(); s.fill()
            s.lineWidth = hot ? 3 : 1.4; Look.gold.withAlphaComponent(hot ? 1 : 0.7).setStroke(); s.stroke()
            setAccessibilityLabel("computador \(hub.phone?.name ?? "")"); return
        }
        let body = self.body, round: CGFloat = tv ? 6 : 28, shape = NSBezierPath(roundedRect: body, xRadius: round, yRadius: round)
        // TV: moldura fina por dentro e dois pés.
        func frame() {
            guard tv else { return }
            let inner = NSBezierPath(roundedRect: body.insetBy(dx: 7, dy: 7), xRadius: 3, yRadius: 3)
            inner.lineWidth = 1; Look.gold.withAlphaComponent(0.25).setStroke(); inner.stroke()
            Look.gold.setFill()
            // Monitor: um pé no meio. TV: dois.
            if hub.computer {
                NSRect(x: body.midX - 3, y: body.maxY, width: 6, height: 11).fill()
                NSRect(x: body.midX - 30, y: body.maxY + 11, width: 60, height: 4).fill()
            } else { for x in [body.minX + 40, body.maxX - 44] { NSRect(x: x, y: body.maxY, width: 4, height: 14).fill() } }
        }
        NSGraphicsContext.saveGraphicsState()
        let sh = NSShadow(); sh.shadowBlurRadius = 12; sh.shadowColor = hot ? Look.gold : NSColor.black.withAlphaComponent(0.5); sh.set()
        Look.dark.setFill(); shape.fill()
        NSGraphicsContext.restoreGraphicsState()

        NSGraphicsContext.saveGraphicsState(); shape.addClip()
        let c = NSPoint(x: body.midX, y: body.minY + (tv ? 74 : 118))
        Look.glow.draw(fromCenter: c, radius: 0, toCenter: c, radius: big ? 190 : 105, options: [])
        if big {
            NSGraphicsContext.restoreGraphicsState()
            shape.lineWidth = hot ? 3 : 1.2; Look.gold.withAlphaComponent(hot ? 1 : 0.6).setStroke(); shape.stroke()
            frame(); grip(body); setAccessibilityLabel("\(hub.device) \(hub.phone?.name ?? "")"); return
        }
        func ring(_ r: CGFloat, _ a: CGFloat, _ w: CGFloat = 1) {
            let p = NSBezierPath(ovalIn: NSRect(x: c.x - r, y: c.y - r, width: 2 * r, height: 2 * r))
            p.lineWidth = w; Look.gold.withAlphaComponent(a).setStroke(); p.stroke()
        }
        var a = hub.phone?.name ?? "", b = hub.lost ? "Desconectado" : "Conectado", icon = ["tab": "ipad", "tv": "tv", "pc": "desktopcomputer", "mac": "laptopcomputer"][hub.phoneKind] ?? "iphone.gen2", tint = Look.text
        if case .busy(let p) = hub.state, !hot {
            ring(54, 0.25); ring(70, 0.16)
            let f = p.total > 0 ? min(1, CGFloat(p.done) / CGFloat(p.total)) : 0
            let arc = NSBezierPath(); arc.lineWidth = 5; arc.lineCapStyle = .round
            arc.appendArc(withCenter: c, radius: 54, startAngle: -90, endAngle: -90 + 360 * max(f, 0.001))
            Look.gold.setStroke(); arc.stroke()
            Look.write(p.total > 0 ? "\(Int(f * 100))%" : "…", 30, Look.text, .light, in: NSRect(x: body.minX, y: c.y - 19, width: body.width, height: 40))
            a = p.name.split(separator: "/").last.map(String.init) ?? p.name
            b = (p.sending ? "Enviando" : "Recebendo") + (p.count > 1 ? " \(p.index) de \(p.count)" : "…")
        } else {
            for (r, o) in [(32.0, 0.6), (52.0, 0.36), (70.0, 0.18)] { ring(r, hot ? min(1, o * 1.8) : o) }
            if hot { a = "Solte aqui"; b = "Vai direto"; icon = "arrow.down"; tint = Look.gold }
            else if case .done(let t, let d, let good) = hub.state { a = t; b = d; icon = good ? "checkmark" : "exclamationmark"; tint = Look.gold }
            Look.dark.setFill(); NSBezierPath(ovalIn: NSRect(x: c.x - 21, y: c.y - 21, width: 42, height: 42)).fill(); ring(21, 0.55)
            if let i = Look.symbol(icon, 18, tint) ?? Look.symbol("iphone", 18, tint) {
                i.draw(in: NSRect(x: c.x - i.size.width / 2, y: c.y - i.size.height / 2, width: i.size.width, height: i.size.height), from: .zero, operation: .sourceOver, fraction: 1, respectFlipped: true, hints: nil)
            }
        }
        Look.write(a, 14, Look.text, .medium, in: NSRect(x: body.minX + 10, y: body.minY + (tv ? 140 : 214), width: body.width - 20, height: 20))
        Look.write(b, 12, Look.soft, .regular, in: NSRect(x: body.minX + 10, y: body.minY + (tv ? 161 : 235), width: body.width - 20, height: 18))
        NSGraphicsContext.restoreGraphicsState()
        shape.lineWidth = hot ? 2.5 : 1.2; Look.gold.withAlphaComponent(hot ? 1 : 0.6).setStroke(); shape.stroke()
        frame(); grip(body); setAccessibilityLabel("\(hub.device) \(a), \(b)")
    }

    // MARK: Puxar pelo canto

    private struct Corner { var left: Bool, top: Bool }
    private func corner(_ p: NSPoint) -> Corner? {
        let b = bounds.insetBy(dx: 6, dy: 6), z: CGFloat = 34
        guard b.contains(p), p.x < b.minX + z || p.x > b.maxX - z, p.y < b.minY + z || p.y > b.maxY - z else { return nil }
        return Corner(left: p.x < b.midX, top: p.y < b.midY)
    }
    /// Um arco dourado no canto virado para o centro da tela mostra por onde puxar.
    private func grip(_ b: NSRect) {
        guard let w = window, let s = w.screen?.visibleFrame else { return }
        let left = w.frame.midX > s.midX, low = w.frame.midY > s.midY, r: CGFloat = 23
        if !low && !left { return }   // ali ficam os três pontinhos
        let c = NSPoint(x: left ? b.minX + 28 : b.maxX - 28, y: low ? b.maxY - 28 : b.minY + 28)
        let a: CGFloat = left ? (low ? 90 : 180) : (low ? 0 : 270)
        let p = NSBezierPath(); p.appendArc(withCenter: c, radius: r, startAngle: a + 18, endAngle: a + 72)
        p.lineWidth = 3; p.lineCapStyle = .round; Look.gold.setStroke(); p.stroke()
    }
    override func hitTest(_ p: NSPoint) -> NSView? {
        let h = super.hitTest(p)
        return h != nil && h !== dots && corner(convert(p, from: superview)) != nil ? self : h
    }
    override func updateTrackingAreas() {
        super.updateTrackingAreas(); trackingAreas.forEach(removeTrackingArea)
        addTrackingArea(NSTrackingArea(rect: bounds, options: [.mouseMoved, .mouseEnteredAndExited, .activeAlways], owner: self))
    }
    override func mouseMoved(with e: NSEvent) { (corner(convert(e.locationInWindow, from: nil)) != nil ? NSCursor.crosshair : .arrow).set() }
    override func mouseExited(with e: NSEvent) { NSCursor.arrow.set() }
    private var pulling: (Corner, NSRect, NSPoint)?
    override func mouseDragged(with e: NSEvent) {
        guard let (c, f, m) = pulling, let w = window as? PhonePanel else { return }
        let n = NSEvent.mouseLocation, dx = (n.x - m.x) * (c.left ? -1 : 1), dy = (n.y - m.y) * (c.top ? 1 : -1)
        if hub.computer {
            let nw = max(360, f.width + dx), nh = max(300, f.height + dy)
            w.setFrame(NSRect(x: c.left ? f.maxX - nw : f.minX, y: c.top ? f.minY : f.maxY - nh, width: nw, height: nh), display: true); return
        }
        w.size(max(f.height + dy, (f.width + dx) / w.ratio), from: f, keepRight: c.left, keepTop: !c.top)
    }
    override func mouseUp(with e: NSEvent) { if pulling != nil { pulling = nil; (window as? PhonePanel)?.settle() } }

    // Soltar arquivos
    private func urls(_ i: NSDraggingInfo) -> [URL] {
        i.draggingPasteboard.readObjects(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) as? [URL] ?? []
    }
    override func draggingEntered(_ i: NSDraggingInfo) -> NSDragOperation { hot = hub.link != nil && !urls(i).isEmpty; return hot ? .copy : [] }
    override func draggingUpdated(_ i: NSDraggingInfo) -> NSDragOperation { hot ? .copy : [] }
    override func draggingExited(_ i: NSDraggingInfo?) { hot = false }
    override func draggingEnded(_ i: NSDraggingInfo) { hot = false }
    override func performDragOperation(_ i: NSDraggingInfo) -> Bool {
        let u = urls(i); hot = false
        guard !u.isEmpty else { return false }
        hub.send(u, into: big ? browser.dropFolder : nil); return true
    }

    // Mover de lugar, abrir recebidos e menu
    override func mouseDown(with e: NSEvent) {
        if let c = corner(convert(e.locationInWindow, from: nil)), let w = window { pulling = (c, w.frame, NSEvent.mouseLocation); return }
        if big { window?.performDrag(with: e) } else if e.clickCount == 2 { hub.showReceived() } else { window?.performDrag(with: e) }
    }
    override func menu(for e: NSEvent) -> NSMenu? {
        let m = NSMenu()
        func add(_ t: String, _ s: Selector) { let i = NSMenuItem(title: t, action: s, keyEquivalent: ""); i.target = self; m.addItem(i) }
        if case .busy = hub.state { add("Cancelar envio", #selector(cancel)) }
        if hub.canReconnect { add("Reconectar", #selector(again)) }
        if hub.computer { browser.viewItems().forEach { m.addItem($0) } }
        if !hub.computer { add(big ? "Deixar pequeno" : "Ver fotos e arquivos", #selector(grow)) }
        add("Mostrar dispositivos encontrados", #selector(found))
        add("Mostrar recebidos", #selector(show)); add("Informações do aparelho", #selector(about))
        m.addItem(.separator()); add("Fechar", #selector(leave))
        return m
    }
    @objc private func grow() { (window as? PhonePanel)?.toggle() }
    @objc private func cancel() { hub.cancel() }
    @objc private func show() { hub.showReceived() }
    @objc private func leave() { hub.disconnect() }
    @objc private func again() { hub.reconnect() }
    @objc private func about() {
        let a = NSAlert(); a.messageText = "Informações do aparelho"; a.informativeText = hub.connectedInfo().joined(separator: "\n")
        a.window.level = .floating
        NSApp.activate(ignoringOtherApps: true); a.runModal()
    }
    private var session = 0
    /// Conexão nova: computador já abre mostrando a pasta Downloads dele.
    func connected() {
        guard session != hub.session else { return }
        session = hub.session
        if hub.computer {
            browser.reset()
            browser.show(files: false)
        } else if big { browser.show(files: browser.files) }
    }
}

final class PhonePanel: NSPanel {
    let phone: PhoneView
    // Celular e tablet: em pé. TV: deitada.
    var small: NSSize { phone.tv ? NSSize(width: 310, height: 238) : NSSize(width: 178, height: 306) }
    var ratio: CGFloat { small.width / small.height }
    var line: CGFloat { phone.tv ? 340 : 430 }
    private var saved: String { phone.tv ? "alturaTV" : "altura" }
    private var wasTV = false, wasPC = false

    /// Trocou o tipo de aparelho: a janela muda de formato.
    func adapt() { if isVisible && (wasTV != phone.tv || wasPC != phone.computer) { place() } }
    init(_ hub: Hub) {
        let size = NSRect(x: 0, y: 0, width: 178, height: 306)
        phone = PhoneView(hub, size)
        super.init(contentRect: size, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: true)
        isOpaque = false; backgroundColor = .clear; hasShadow = false; level = .floating; hidesOnDeactivate = false
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        isReleasedWhenClosed = false; contentView = phone
        NotificationCenter.default.addObserver(self, selector: #selector(moved), name: NSWindow.didMoveNotification, object: self)
    }
    // Com o celular grande a seleção e a rolagem precisam da janela; o app em uso continua na frente.
    override var canBecomeKey: Bool { phone.big }

    /// Muda o tamanho mantendo a proporção de celular e o canto oposto parado.
    func size(_ height: CGFloat, from f: NSRect, keepRight: Bool, keepTop: Bool, animate: Bool = false) {
        let s = (screen ?? NSScreen.main)?.visibleFrame.height ?? 800
        let h = min(max(height, small.height), s), w = (h * ratio).rounded()
        placing = true; defer { placing = false }
        phone.big = h >= line
        setFrame(NSRect(x: keepRight ? f.maxX - w : f.minX, y: keepTop ? f.maxY - h : f.minY, width: w, height: h), display: true, animate: animate)
    }
    /// Soltou no meio do caminho: volta ao pequeno. Grande: lembra o tamanho.
    func settle() {
        if phone.computer { UserDefaults.standard.set(NSStringFromSize(frame.size), forKey: "janelaPC"); moved(); return }
        if frame.height < line { fit(small.height); moved() } else { UserDefaults.standard.set(Double(frame.height), forKey: saved) }
    }
    private func fit(_ h: CGFloat) {
        let s = (screen ?? NSScreen.main)?.visibleFrame ?? .zero
        size(h, from: frame, keepRight: frame.midX > s.midX, keepTop: frame.midY > s.midY, animate: isVisible)
    }
    func toggle(focus: Bool = true) {
        if phone.computer { if focus { makeKeyAndOrderFront(nil) }; return }
        if phone.big { fit(small.height); moved() }
        else { let h = UserDefaults.standard.double(forKey: saved); fit(h >= line ? h : phone.tv ? 480 : 640); if focus { makeKeyAndOrderFront(nil) } }
    }

    private var placing = false
    @objc private func moved() { phone.needsDisplay = true; if !placing && isVisible && phone.computer { UserDefaults.standard.set(NSStringFromPoint(frame.origin), forKey: "lugarPC") }
        else if !placing && isVisible && !phone.big { UserDefaults.standard.set(NSStringFromPoint(frame.origin), forKey: "lugar") } }
    /// Outro computador: uma janela só, do tamanho que a pessoa deixar, onde ela puser.
    private func placeComputer() {
        let s = (NSScreen.main ?? NSScreen.screens.first)?.visibleFrame ?? .zero, d = UserDefaults.standard
        var z = d.string(forKey: "janelaPC").map { NSSizeFromString($0) } ?? NSSize(width: 760, height: 520)
        z = NSSize(width: min(max(z.width, 360), s.width), height: min(max(z.height, 300), s.height))
        var r = NSRect(x: s.midX - z.width / 2, y: s.midY - z.height / 2, width: z.width, height: z.height)
        if let t = d.string(forKey: "lugarPC") {
            let q = NSRect(origin: NSPointFromString(t), size: z)
            if NSScreen.screens.contains(where: { $0.visibleFrame.intersection(q).width > 90 && $0.visibleFrame.intersection(q).height > 90 }) { r = q }
        }
        phone.big = true; setFrame(r, display: true); phone.needsLayout = true; phone.needsDisplay = true
    }
    func place() {
        placing = true; defer { placing = false }
        wasTV = phone.tv; wasPC = phone.computer
        if phone.computer { placeComputer(); return }
        phone.big = false; setContentSize(small)
        let s = (NSScreen.main ?? NSScreen.screens.first)?.visibleFrame ?? .zero
        var o = NSPoint(x: s.maxX - frame.width - 8, y: s.minY + 8)
        if let t = UserDefaults.standard.string(forKey: "lugar") {
            let p = NSPointFromString(t), r = NSRect(origin: p, size: frame.size)
            if NSScreen.screens.contains(where: { $0.visibleFrame.intersection(r).width > 90 && $0.visibleFrame.intersection(r).height > 90 }) { o = p }
        }
        setFrameOrigin(o)
    }
}
