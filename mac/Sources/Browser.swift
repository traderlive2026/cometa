import AppKit
import UniformTypeIdentifiers

/// Um arquivo, pasta ou foto do celular.
struct Entry: Decodable {
    var n: String, p: String?, d: Int?, s: Int64?, t: Double?, i: Int64?, v: Int64?
    var dir: Bool { d == 1 }
    var path: String { p ?? n }
}
private struct Page: Decodable { var e: [Entry]; var o: Int }

/// Botão desenhado no estilo do Cometa.
final class Tap: NSView {
    var title: String { didSet { needsDisplay = true; setAccessibilityLabel(title) } }
    var full = false { didSet { needsDisplay = true } }
    private let bare: Bool, act: () -> Void
    init(_ t: String, bare: Bool = false, _ a: @escaping () -> Void) {
        title = t; self.bare = bare; act = a; super.init(frame: .zero)
        setAccessibilityElement(true); setAccessibilityRole(.button); setAccessibilityLabel(t)
    }
    required init?(coder: NSCoder) { fatalError() }
    override var isFlipped: Bool { true }
    override func acceptsFirstMouse(for e: NSEvent?) -> Bool { true }
    override func accessibilityPerformPress() -> Bool { act(); return true }
    override func draw(_ r: NSRect) {
        let p = NSBezierPath(roundedRect: bounds.insetBy(dx: 0.5, dy: 0.5), xRadius: bounds.height / 2, yRadius: bounds.height / 2)
        if full { Look.gold.setFill(); p.fill() } else if !bare { Look.gold.withAlphaComponent(0.45).setStroke(); p.stroke() }
        Look.write(title, 12, full ? Look.dark : Look.text, .medium, in: NSRect(x: 6, y: bounds.midY - 8, width: bounds.width - 12, height: 17))
    }
    override func mouseDown(with e: NSEvent) {}
    override func mouseUp(with e: NSEvent) { if bounds.contains(convert(e.locationInWindow, from: nil)) { act() } }
}

private final class Grid: NSCollectionView {
    override func acceptsFirstMouse(for e: NSEvent?) -> Bool { true }
}

private final class Cell: NSCollectionViewItem {
    static let id = NSUserInterfaceItemIdentifier("celula")
    var entry: Entry? { didSet { box.setAccessibilityLabel(entry?.n) } }
    var picture: NSImage? { didSet { box.needsDisplay = true } }
    var open: () -> Void = {}
    var row = false
    var named = false
    var large = false
    private lazy var box = CellView(self)
    override func loadView() { view = box }
    override var isSelected: Bool { didSet { box.needsDisplay = true } }
}

private final class CellView: NSView {
    private unowned let cell: Cell
    init(_ c: Cell) { cell = c; super.init(frame: .zero); setAccessibilityElement(true); setAccessibilityRole(.cell) }
    required init?(coder: NSCoder) { fatalError() }
    override var isFlipped: Bool { true }
    override func acceptsFirstMouse(for e: NSEvent?) -> Bool { true }
    override func mouseDown(with e: NSEvent) { if e.clickCount == 2 { cell.open() } else { super.mouseDown(with: e) } }

    private static let day: DateFormatter = { let f = DateFormatter(); f.dateStyle = .short; f.timeStyle = .none; return f }()
    private func paint(_ i: NSImage, _ r: NSRect) { i.draw(in: r, from: .zero, operation: .sourceOver, fraction: 1, respectFlipped: true, hints: nil) }
    private func fill(_ i: NSImage, _ r: NSRect) {
        let k = max(r.width / max(i.size.width, 1), r.height / max(i.size.height, 1)), w = i.size.width * k, h = i.size.height * k
        NSGraphicsContext.saveGraphicsState()
        NSBezierPath(roundedRect: r, xRadius: 6, yRadius: 6).addClip()
        paint(i, NSRect(x: r.midX - w / 2, y: r.midY - h / 2, width: w, height: h))
        NSGraphicsContext.restoreGraphicsState()
    }
    override func draw(_ dirty: NSRect) {
        guard let e = cell.entry else { return }
        let on = cell.isSelected
        if cell.named {
            if on { Look.gold.withAlphaComponent(0.25).setFill(); NSBezierPath(roundedRect: bounds, xRadius: 10, yRadius: 10).fill() }
            let side: CGFloat = cell.large ? min(148, bounds.width - 12) : 76
            let tile = NSRect(x: bounds.midX - side / 2, y: 6, width: side, height: side)
            NSColor(srgbRed: 0.2, green: 0.15, blue: 0.1, alpha: 1).setFill(); NSBezierPath(roundedRect: tile, xRadius: 10, yRadius: 10).fill()
            if let p = cell.picture { fill(p, tile) }
            else if e.dir { if let s = Look.symbol("folder.fill", side * 0.42, Look.gold) { paint(s, NSRect(x: tile.midX - s.size.width / 2, y: tile.midY - s.size.height / 2, width: s.size.width, height: s.size.height)) } }
            else { paint(NSWorkspace.shared.icon(for: UTType(filenameExtension: (e.n as NSString).pathExtension) ?? .data), tile.insetBy(dx: side * 0.18, dy: side * 0.18)) }
            put(e.n, 11, Look.text, NSRect(x: 3, y: tile.maxY + 4, width: bounds.width - 6, height: 15), .center)
            if !e.dir { put(ByteCountFormatter.string(fromByteCount: e.s ?? 0, countStyle: .file), 10, Look.soft, NSRect(x: 3, y: tile.maxY + 20, width: bounds.width - 6, height: 14), .center) }
        } else if cell.row {
            if on { Look.gold.withAlphaComponent(0.22).setFill(); NSBezierPath(roundedRect: bounds, xRadius: 8, yRadius: 8).fill() }
            let ic = NSRect(x: 8, y: bounds.midY - 14, width: 28, height: 28)
            if let p = cell.picture { fill(p, ic) }
            else if e.dir { if let s = Look.symbol("folder.fill", 18, Look.gold) { paint(s, NSRect(x: ic.midX - s.size.width / 2, y: ic.midY - s.size.height / 2, width: s.size.width, height: s.size.height)) } }
            else { paint(NSWorkspace.shared.icon(for: UTType(filenameExtension: (e.n as NSString).pathExtension) ?? .data), ic) }
            let side = e.dir ? "" : ByteCountFormatter.string(fromByteCount: e.s ?? 0, countStyle: .file)
            let wide = bounds.width > 330 && !e.dir
            left(e.n, 13, Look.text, NSRect(x: 46, y: bounds.midY - 9, width: bounds.width - (e.dir ? 56 : wide ? 205 : 126), height: 18))
            right(side, NSRect(x: bounds.width - 78, y: bounds.midY - 8, width: 70, height: 16))
            if wide, let t = e.t { right(Self.day.string(from: Date(timeIntervalSince1970: t)), NSRect(x: bounds.width - 156, y: bounds.midY - 8, width: 74, height: 16)) }
        } else {
            let r = bounds.insetBy(dx: 1, dy: 1), p = NSBezierPath(roundedRect: r, xRadius: 6, yRadius: 6)
            if let i = cell.picture { fill(i, r) } else { NSColor.white.withAlphaComponent(0.06).setFill(); p.fill() }
            if let v = e.v {
                let s = Int(v / 1000), t = String(format: "%d:%02d", s / 60, s % 60), b = NSRect(x: r.maxX - 44, y: r.maxY - 20, width: 40, height: 16)
                NSColor.black.withAlphaComponent(0.6).setFill(); NSBezierPath(roundedRect: b, xRadius: 8, yRadius: 8).fill()
                Look.write(t, 10, Look.text, .medium, in: NSRect(x: b.minX, y: b.minY + 1.5, width: b.width, height: 13))
            }
            if on { p.lineWidth = 3; Look.gold.setStroke(); p.stroke() }
        }
    }
    private func left(_ s: String, _ z: CGFloat, _ c: NSColor, _ r: NSRect) { put(s, z, c, r, .left) }
    private func right(_ s: String, _ r: NSRect) { put(s, 11, Look.soft, r, .right) }
    private func put(_ s: String, _ z: CGFloat, _ c: NSColor, _ r: NSRect, _ a: NSTextAlignment) {
        let p = NSMutableParagraphStyle(); p.alignment = a; p.lineBreakMode = .byTruncatingMiddle
        (s as NSString).draw(in: r, withAttributes: [.font: NSFont.systemFont(ofSize: z), .foregroundColor: c, .paragraphStyle: p])
    }
}

/// A Galeria e os Arquivos do celular. Arraste daqui para qualquer pasta do Mac, ou solte aqui.
final class Browser: NSView, NSCollectionViewDataSource, NSCollectionViewDelegateFlowLayout, NSFilePromiseProviderDelegate, NSSearchFieldDelegate {
    private let hub: Hub
    private(set) var files = false
    private(set) var path = ""
    private var items: [Entry] = [], more = -1, busy = false, turn = 0
    private var note = "" { didSet { needsDisplay = true } }
    private let grid = Grid(), scroll = NSScrollView(), flow = NSCollectionViewFlowLayout()
    private lazy var photosTab: Tap = Tap("Galeria", bare: true) { [weak self] in self?.show(files: false) }
    private lazy var filesTab: Tap = Tap("Arquivos", bare: true) { [weak self] in guard let self else { return }; if self.files { self.path = ""; self.find.stringValue = "" }; self.show(files: true) }
    private lazy var back: Tap = Tap("‹ Voltar") { [weak self] in guard let self else { return }; self.enter((self.path as NSString).deletingLastPathComponent) }
    private lazy var stop: Tap = Tap("Cancelar") { [weak self] in self?.hub.cancel() }
    private let writes: OperationQueue = { let q = OperationQueue(); q.qualityOfService = .userInitiated; return q }()
    /// Pasta onde cai o que for solto aqui; nulo = Downloads do celular.
    var dropFolder: String? { files && !path.isEmpty && query.isEmpty ? path : nil }
    private var pc: Bool { hub.computer }
    private let find = NSSearchField()
    /// Como mostrar os arquivos de um computador: 0 ícones, 1 lista, 2 miniaturas grandes.
    var mode: Int { min(max(UserDefaults.standard.integer(forKey: "modo"), 0), 2) }
    private var rows: Bool { pc ? mode == 1 : files }
    private lazy var views: Tap = Tap("▦", bare: true) { [weak self] in
        guard let self else { return }
        let m = NSMenu(); self.viewItems().forEach { m.addItem($0) }
        m.popUp(positioning: nil, at: NSPoint(x: 0, y: self.views.frame.maxY), in: self)
    }
    func viewItems() -> [NSMenuItem] {
        ["Ícones", "Lista", "Miniaturas grandes"].enumerated().map { i, t in
            let one = NSMenuItem(title: t, action: #selector(pick(_:)), keyEquivalent: ""); one.target = self; one.tag = i; one.state = mode == i ? .on : .off
            return one
        }
    }
    @objc private func pick(_ i: NSMenuItem) {
        UserDefaults.standard.set(i.tag, forKey: "modo"); cache.removeAllObjects(); show(files: files)
    }
    private var wait: Timer?
    private var query: String { pc && files ? find.stringValue.trimmingCharacters(in: .whitespaces) : "" }
    /// Só procura quando a pessoa para de digitar.
    func controlTextDidChange(_ n: Notification) {
        wait?.invalidate()
        wait = Timer.scheduledTimer(withTimeInterval: 0.35, repeats: false) { [weak self] _ in self?.show(files: true) }
    }

    init(_ h: Hub) {
        hub = h; super.init(frame: .zero)
        flow.minimumLineSpacing = 2; flow.minimumInteritemSpacing = 2
        grid.collectionViewLayout = flow; grid.isSelectable = true; grid.allowsMultipleSelection = true
        grid.backgroundColors = [.clear]; grid.dataSource = self; grid.delegate = self
        grid.register(Cell.self, forItemWithIdentifier: Cell.id)
        grid.setDraggingSourceOperationMask(.copy, forLocal: false); grid.setDraggingSourceOperationMask([], forLocal: true)
        scroll.documentView = grid; scroll.drawsBackground = false; scroll.hasVerticalScroller = true; scroll.scrollerStyle = .overlay
        scroll.appearance = NSAppearance(named: .darkAqua)
        find.placeholderString = "Buscar em todas as pastas"; find.delegate = self; find.appearance = NSAppearance(named: .darkAqua); find.isHidden = true
        for v in [photosTab, filesTab, back, stop, scroll, find, views] as [NSView] { addSubview(v) }
        stop.isHidden = true; back.isHidden = true
        cache.countLimit = 800
    }
    required init?(coder: NSCoder) { fatalError() }
    override var isFlipped: Bool { true }

    override func layout() {
        super.layout()
        let w = bounds.width, half = (min(w, 300) - 8) / 2, x = (w - min(w, 300)) / 2
        // Os botões ficam sempre embaixo, como no app do celular.
        let tabs = bounds.height - 36
        photosTab.frame = NSRect(x: x + 4, y: tabs + 4, width: half, height: 28); filesTab.frame = NSRect(x: x + 4 + half, y: tabs + 4, width: half, height: 28)
        find.frame = NSRect(x: 0, y: 36, width: w, height: 26)
        views.frame = NSRect(x: 2, y: 3, width: 30, height: 22); views.isHidden = !pc
        let extra: CGFloat = pc && files ? 32 : 0
        back.frame = NSRect(x: 0, y: 34 + extra, width: 78, height: 24)
        let top: CGFloat = (files && !path.isEmpty ? 66 : 36) + extra
        scroll.frame = NSRect(x: 0, y: top, width: w, height: max(0, bounds.height - top - 72))
        stop.frame = NSRect(x: w - 84, y: bounds.height - 66, width: 84, height: 24)
        flow.invalidateLayout()
    }
    override func draw(_ r: NSRect) {
        let w = bounds.width
        Look.write(hub.phone?.name ?? "", 14, Look.text, .medium, in: NSRect(x: 34, y: 5, width: w - 68, height: 20))
        let p = NSBezierPath(roundedRect: NSRect(x: (w - min(w, 300)) / 2 + 0.5, y: bounds.height - 35.5, width: min(w, 300) - 1, height: 35), xRadius: 17.5, yRadius: 17.5)
        Look.gold.withAlphaComponent(0.45).setStroke(); p.stroke()
        if files && !path.isEmpty { Look.write((path as NSString).lastPathComponent, 13, Look.gold, .medium, in: NSRect(x: 84, y: back.frame.minY + 3, width: w - 168, height: 18)) }
        if items.isEmpty { Look.write(note, 13, Look.soft, .regular, in: NSRect(x: 14, y: bounds.midY - 30, width: w - 28, height: 90)) }
        let y = bounds.height - 62
        switch hub.state {
        case .busy(let g):
            let f = g.total > 0 ? min(1, CGFloat(g.done) / CGFloat(g.total)) : 0
            Look.write("\(g.sending ? "Enviando" : "Copiando") \(g.count > 1 ? "\(g.index) de \(g.count)" : (g.name as NSString).lastPathComponent)  \(Int(f * 100))%", 11, Look.text, .regular, in: NSRect(x: 0, y: y - 2, width: w - 94, height: 15))
            Look.gold.withAlphaComponent(0.2).setFill(); NSRect(x: 0, y: y + 15, width: w - 94, height: 2).fill()
            Look.gold.setFill(); NSRect(x: 0, y: y + 15, width: (w - 94) * f, height: 2).fill()
        case .done(let a, let b, _): Look.write(b.isEmpty ? a : "\(a) · \(b)", 12, Look.gold, .medium, in: NSRect(x: 0, y: y, width: w, height: 17))
        case .idle: if note != Self.gone { Look.write("Arraste para o Mac ou solte aqui", 11, Look.soft, .regular, in: NSRect(x: 0, y: y, width: w, height: 16)) }
        }
    }
    func update() { if case .busy = hub.state { stop.isHidden = false } else { stop.isHidden = true }; needsDisplay = true }

    // MARK: Conteúdo

    func show(files f: Bool) {
        find.isHidden = !(pc && f)
        files = f; photosTab.full = !f; filesTab.full = f; back.isHidden = !f || path.isEmpty
        flow.minimumLineSpacing = rows ? 0 : 2; flow.minimumInteritemSpacing = rows ? 0 : 2
        items = []; more = -1; turn += 1; busy = false; waiting = []
        grid.reloadData(); needsLayout = true; scroll.contentView.scroll(to: .zero)
        load(0)
    }
    /// Outro aparelho: volta para a primeira pasta.
    func reset() { path = ""; find.stringValue = "" }
    private static let gone = "Desconectado.\nOs três pontinhos têm as opções."
    /// Sem conexão a lista fica vazia, com o aviso, até reconectar ou fechar.
    func off() { if !items.isEmpty || note != Self.gone { clear(); back.isHidden = true; note = Self.gone } }
    func enter(_ p: String) { find.stringValue = ""; path = p; show(files: true) }
    func clear() { wait?.invalidate(); find.stringValue = ""; find.isHidden = true; turn += 1; items = []; more = -1; path = ""; waiting = []; cache.removeAllObjects(); grid.reloadData() }

    private func load(_ from: Int) {
        guard !busy else { return }
        busy = true; let mine = turn
        if from == 0 { note = "Abrindo…" }
        var op: UInt8 = files ? 1 : 2, q: [String: Any] = files ? ["p": path, "o": from] : ["o": from]
        // No computador, a galeria e a busca olham todas as pastas.
        let searching = pc && (!files || !query.isEmpty)
        if searching { op = 7; q = ["q": query]; if !files { q["m"] = 1 }; if !query.isEmpty { note = "Procurando…" } }
        hub.ask(op, q) { [weak self] s, d in
            guard let self, self.turn == mine else { return }
            self.busy = false
            guard s == 0, let g = try? JSONDecoder().decode(Page.self, from: d) else {
                self.note = s == 1 ? "Libere \(self.hub.toDevice):\nabra o Cometa e escolha Liberar." : s == 3 ? "Sem resposta.\nVeja se o Cometa \(self.hub.phoneKind == "tv" ? "da TV" : "do \(self.hub.device)") está atualizado." : "Não consegui abrir esta pasta."
                return
            }
            var e = g.e
            if self.files && !searching { for i in e.indices { e[i].p = self.path.isEmpty ? e[i].n : self.path + "/" + e[i].n } }
            self.note = e.isEmpty && from == 0 ? (searching && self.files ? "Nada encontrado." : "Nada por aqui.") : ""
            self.more = g.o; let at = self.items.count; self.items += e
            if at == 0 { self.grid.reloadData() }
            else { self.grid.insertItems(at: Set((at..<self.items.count).map { IndexPath(item: $0, section: 0) })) }
        }
    }

    func collectionView(_ v: NSCollectionView, numberOfItemsInSection s: Int) -> Int { items.count }
    func collectionView(_ v: NSCollectionView, itemForRepresentedObjectAt i: IndexPath) -> NSCollectionViewItem {
        let c = v.makeItem(withIdentifier: Cell.id, for: i) as! Cell, e = items[i.item]
        c.row = rows; c.named = pc && !rows; c.large = pc && mode == 2; c.entry = e; c.picture = nil
        c.open = { [weak self] in if e.dir { self?.enter(e.path) } else { self?.hub.fetch([e.path]) } }
        thumb(e) { [weak c] m in if c?.entry?.path == e.path { c?.picture = m } }
        return c
    }
    func collectionView(_ v: NSCollectionView, willDisplay c: NSCollectionViewItem, forRepresentedObjectAt i: IndexPath) {
        if more >= 0 && i.item > items.count - 80 { load(more) }
    }
    func collectionView(_ v: NSCollectionView, layout l: NSCollectionViewLayout, sizeForItemAt i: IndexPath) -> NSSize {
        let w = max(60, scroll.contentSize.width)
        if pc && !rows { let n = max(2, (w / (mode == 2 ? 196 : 122)).rounded(.down)); return NSSize(width: ((w - (n - 1) * 2) / n).rounded(.down), height: mode == 2 ? 190 : 118) }
        if rows { return NSSize(width: w, height: 40) }
        let n = max(3, (w / 125).rounded(.down)), s = ((w - (n - 1) * 2) / n).rounded(.down)
        return NSSize(width: s, height: s)
    }

    // MARK: Miniaturas

    // As mais recentes primeiro; o que já rolou para fora da tela é esquecido.
    private let cache = NSCache<NSString, NSImage>()
    private var waiting: [(Entry, (NSImage) -> Void)] = [], flying = 0
    private static let pictures: Set<String> = ["jpg", "jpeg", "png", "webp", "heic", "heif", "gif", "mp4", "mov", "mkv", "webm", "3gp"]
    private func thumb(_ e: Entry, _ done: @escaping (NSImage) -> Void) {
        if let m = cache.object(forKey: e.path as NSString) { done(m); return }
        guard (!files && !pc) || (!e.dir && Self.pictures.contains((e.n as NSString).pathExtension.lowercased())) else { return }
        waiting.append((e, done)); if waiting.count > 120 { waiting.removeFirst() }
        pump()
    }
    private func pump() {
        while flying < 6, let (e, done) = waiting.popLast() {
            flying += 1
            hub.ask(3, ["p": e.path, "i": e.i ?? 0, "m": e.v == nil ? 0 : 1, "z": rows ? 96 : 256]) { [weak self] s, d in
                guard let self else { return }
                self.flying -= 1
                if s == 0, let m = NSImage(data: d) { self.cache.setObject(m, forKey: e.path as NSString); done(m) }
                self.pump()
            }
        }
    }

    // MARK: Arrastar para o Mac

    func collectionView(_ v: NSCollectionView, canDragItemsAt i: Set<IndexPath>, with e: NSEvent) -> Bool { true }
    func collectionView(_ v: NSCollectionView, pasteboardWriterForItemAt i: IndexPath) -> NSPasteboardWriting? {
        let e = items[i.item], t = e.dir ? UTType.folder : UTType(filenameExtension: (e.n as NSString).pathExtension) ?? .data
        let p = NSFilePromiseProvider(fileType: t.identifier, delegate: self); p.userInfo = e
        return p
    }
    func filePromiseProvider(_ p: NSFilePromiseProvider, fileNameForType t: String) -> String {
        guard let e = p.userInfo as? Entry else { return "arquivo" }
        return cleanName(e.n)
    }
    func operationQueue(for p: NSFilePromiseProvider) -> OperationQueue { writes }
    func filePromiseProvider(_ p: NSFilePromiseProvider, writePromiseTo u: URL, completionHandler done: @escaping (Error?) -> Void) {
        guard let e = p.userInfo as? Entry else { done(WireError.invalid); return }
        DispatchQueue.main.async { self.hub.pull(e.path, dir: e.dir, to: u, done) }
    }
}
