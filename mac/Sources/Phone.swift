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
    private var hot = false { didSet { if hot != oldValue { needsDisplay = true } } }

    init(_ h: Hub, _ r: NSRect) {
        hub = h; super.init(frame: r)
        registerForDraggedTypes([.fileURL])
        setAccessibilityElement(true); setAccessibilityRole(.group)
    }
    required init?(coder: NSCoder) { fatalError() }
    override var isFlipped: Bool { true }
    override func acceptsFirstMouse(for e: NSEvent?) -> Bool { true }

    override func draw(_ dirty: NSRect) {
        let body = bounds.insetBy(dx: 14, dy: 14), shape = NSBezierPath(roundedRect: body, xRadius: 28, yRadius: 28)
        NSGraphicsContext.saveGraphicsState()
        let sh = NSShadow(); sh.shadowBlurRadius = 12; sh.shadowColor = hot ? Look.gold : NSColor.black.withAlphaComponent(0.5); sh.set()
        Look.dark.setFill(); shape.fill()
        NSGraphicsContext.restoreGraphicsState()

        NSGraphicsContext.saveGraphicsState(); shape.addClip()
        let c = NSPoint(x: body.midX, y: body.minY + 118)
        Look.glow.draw(fromCenter: c, radius: 0, toCenter: c, radius: 105, options: [])
        func ring(_ r: CGFloat, _ a: CGFloat, _ w: CGFloat = 1) {
            let p = NSBezierPath(ovalIn: NSRect(x: c.x - r, y: c.y - r, width: 2 * r, height: 2 * r))
            p.lineWidth = w; Look.gold.withAlphaComponent(a).setStroke(); p.stroke()
        }
        var a = hub.phone?.name ?? "", b = "Conectado", icon = "iphone.gen2", tint = Look.text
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
        Look.write(a, 14, Look.text, .medium, in: NSRect(x: body.minX + 10, y: body.minY + 214, width: body.width - 20, height: 20))
        Look.write(b, 12, Look.soft, .regular, in: NSRect(x: body.minX + 10, y: body.minY + 235, width: body.width - 20, height: 18))
        NSGraphicsContext.restoreGraphicsState()
        shape.lineWidth = hot ? 2.5 : 1.2; Look.gold.withAlphaComponent(hot ? 1 : 0.6).setStroke(); shape.stroke()
        setAccessibilityLabel("Celular \(a), \(b)")
    }

    // Soltar arquivos
    private func urls(_ i: NSDraggingInfo) -> [URL] {
        i.draggingPasteboard.readObjects(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) as? [URL] ?? []
    }
    override func draggingEntered(_ i: NSDraggingInfo) -> NSDragOperation { hot = hub.link != nil; return hot ? .copy : [] }
    override func draggingUpdated(_ i: NSDraggingInfo) -> NSDragOperation { hot ? .copy : [] }
    override func draggingExited(_ i: NSDraggingInfo?) { hot = false }
    override func draggingEnded(_ i: NSDraggingInfo) { hot = false }
    override func performDragOperation(_ i: NSDraggingInfo) -> Bool {
        let u = urls(i); hot = false
        guard !u.isEmpty else { return false }
        hub.send(u); return true
    }

    // Mover de lugar, abrir recebidos e menu
    override func mouseDown(with e: NSEvent) {
        if e.clickCount == 2 { hub.showReceived() } else { window?.performDrag(with: e) }
    }
    override func menu(for e: NSEvent) -> NSMenu? {
        let m = NSMenu()
        func add(_ t: String, _ s: Selector) { let i = NSMenuItem(title: t, action: s, keyEquivalent: ""); i.target = self; m.addItem(i) }
        if case .busy = hub.state { add("Cancelar envio", #selector(cancel)) }
        add("Mostrar recebidos", #selector(show)); add("Desconectar", #selector(leave))
        return m
    }
    @objc private func cancel() { hub.cancel() }
    @objc private func show() { hub.showReceived() }
    @objc private func leave() { hub.disconnect() }
}

final class PhonePanel: NSPanel {
    let phone: PhoneView
    init(_ hub: Hub) {
        let size = NSRect(x: 0, y: 0, width: 178, height: 306)
        phone = PhoneView(hub, size)
        super.init(contentRect: size, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: true)
        isOpaque = false; backgroundColor = .clear; hasShadow = false; level = .floating; hidesOnDeactivate = false
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        isReleasedWhenClosed = false; contentView = phone
        NotificationCenter.default.addObserver(self, selector: #selector(moved), name: NSWindow.didMoveNotification, object: self)
    }
    private var placing = false
    @objc private func moved() { if !placing && isVisible { UserDefaults.standard.set(NSStringFromPoint(frame.origin), forKey: "lugar") } }
    func place() {
        placing = true; defer { placing = false }
        let s = (NSScreen.main ?? NSScreen.screens.first)?.visibleFrame ?? .zero
        var o = NSPoint(x: s.maxX - frame.width - 8, y: s.minY + 8)
        if let t = UserDefaults.standard.string(forKey: "lugar") {
            let p = NSPointFromString(t), r = NSRect(origin: p, size: frame.size)
            if NSScreen.screens.contains(where: { $0.visibleFrame.intersection(r).width > 90 && $0.visibleFrame.intersection(r).height > 90 }) { o = p }
        }
        setFrameOrigin(o)
    }
}
