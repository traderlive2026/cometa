import AppKit

/// Aparelhos autorizados, em um arquivo que só o usuário do Mac pode ler.
final class Store {
    private struct Box: Codable { var me: Data; var peers: [Peer] }
    private let url: URL
    private let lock = NSLock()
    private var box: Box

    init() {
        let dir = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0].appendingPathComponent("Cometa")
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        url = dir.appendingPathComponent("aparelhos.json")
        if let d = try? Data(contentsOf: url), let b = try? JSONDecoder().decode(Box.self, from: d) { box = b }
        else { box = Box(me: Data.random(16), peers: []); write() }
    }
    private func write() {
        guard let d = try? JSONEncoder().encode(box) else { return }
        try? d.write(to: url, options: .atomic)
        try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: url.path)
    }
    private func with<T>(_ f: () -> T) -> T { lock.lock(); defer { lock.unlock() }; return f() }
    var me: Data { with { box.me } }
    var peers: [Peer] { with { box.peers } }
    func peer(_ id: Data) -> Peer? { with { box.peers.first { $0.id == id } } }
    func save(_ p: Peer) { with { box.peers.removeAll { $0.id == p.id }; box.peers.append(p); write() } }
    func forget(_ id: Data) { with { box.peers.removeAll { $0.id == id }; write() } }
}

enum PhoneState { case idle, busy(Progress), done(String, String, Bool) }

/// Liga a rede à tela. Tudo aqui roda na thread principal.
final class Hub {
    let store = Store()
    let name = Host.current().localizedName ?? "Mac"
    private var listener: Listener?
    private var service: NetService?
    private(set) var link: Link?
    private(set) var phone: Peer?
    var state: PhoneState = .idle { didSet { changed() } }
    var changed: () -> Void = {}
    var askPair: (Pairing) -> Void = { _ in }
    private var received: [URL] = []
    private var lastTick = 0.0

    func start() {
        guard let l = Listener(preferred: 47800) else { return }
        listener = l
        let me = store.me, name = self.name, store = self.store
        l.run { [weak self] s in
            guard let self, let inc = try? Server.accept(s, id: me, name: name, peer: { store.peer($0) }) else { s.close(); return }
            switch inc {
            case .pairing(let p):
                DispatchQueue.main.async { self.askPair(p) }
                let ok = p.wait()
                if let ok { store.save(ok) }
                DispatchQueue.main.async { self.pairDone(p, ok != nil) }
            case .link(let k, let p): DispatchQueue.main.async { self.attach(k, p) }
            }
        }
        publish(l.port)
        NSWorkspace.shared.notificationCenter.addObserver(forName: NSWorkspace.didWakeNotification, object: nil, queue: .main) { [weak self] _ in
            guard let self, let l = self.listener else { return }
            self.publish(l.port)
        }
        NSWorkspace.shared.notificationCenter.addObserver(forName: NSWorkspace.willSleepNotification, object: nil, queue: .main) { [weak self] _ in
            self?.link?.close()
        }
    }
    var pairDone: (Pairing, Bool) -> Void = { _, _ in }

    private func publish(_ port: UInt16) {
        service?.stop()
        let s = NetService(domain: "", type: "_cometa._tcp.", name: name, port: Int32(port))
        let id = store.me.map { String(format: "%02x", $0) }.joined()
        s.setTXTRecord(NetService.data(fromTXTRecord: ["id": Data(id.utf8), "nome": Data(name.utf8.prefix(200))]))
        s.publish(); service = s
    }

    private func attach(_ k: Link, _ p: Peer) {
        if let old = link { old.closed = {}; DispatchQueue.global().async { old.close() } }
        link = k; phone = p; received = []
        let folder = FileManager.default.urls(for: .downloadsDirectory, in: .userDomainMask)[0]
        var targets: [FileTarget] = []           // só a thread de leitura mexe
        k.create = { n, _ in let t = try FileTarget(folder: folder, name: n); targets.append(t); return t }
        k.progress = { [weak self, weak k] p in
            let now = ProcessInfo.processInfo.systemUptime
            guard let self, now - self.lastTick > 0.05 || p.done == p.total else { return }
            self.lastTick = now
            DispatchQueue.main.async { if self.link === k { self.state = .busy(p) } }
        }
        k.finished = { [weak self, weak k] o in
            var saved: [URL] = []
            if !o.sending { saved = targets.map(\.final).filter { FileManager.default.fileExists(atPath: $0.path) }; targets = [] }
            DispatchQueue.main.async { if let self, self.link === k { self.finish(o, saved) } }
        }
        k.closed = { [weak self, weak k] in
            DispatchQueue.main.async { if let self, self.link === k { self.link = nil; self.phone = nil; self.state = .idle } }
        }
        k.start(); state = .idle
    }

    private func finish(_ o: Outcome, _ saved: [URL]) {
        let good = o.ok == o.count && !o.cancelled
        let n = o.ok == 1 ? "1 arquivo" : "\(o.ok) arquivos"
        if !saved.isEmpty { received = saved; NSSound(named: "Glass")?.play() }
        if o.cancelled { state = .done("Cancelado", "", false) }
        else if good { state = .done(n, o.sending ? "No celular" : "Em Downloads", true) }
        else { state = .done("\(o.ok) de \(o.count)", "Tente de novo", false) }
        DispatchQueue.main.asyncAfter(deadline: .now() + 2.5) { [weak self] in
            if let self, case .done = self.state { self.state = .idle }
        }
    }

    /// Envia o que foi solto no celular ou escolhido com o clique direito.
    func send(_ urls: [URL]) {
        guard let k = link, !urls.isEmpty else { NSSound.beep(); return }
        DispatchQueue.global(qos: .userInitiated).async {
            let items = expand(urls)
            if items.isEmpty { DispatchQueue.main.async { NSSound.beep() } } else { k.send(items) }
        }
    }
    func cancel() {
        guard let k = link, case .busy(let p) = state else { return }
        DispatchQueue.global().async { if p.sending { k.cancelSend() } else { k.cancelReceive() } }
    }
    func disconnect() { if let k = link { DispatchQueue.global().async { k.close() } } }
    func showReceived() {
        let r = received.filter { FileManager.default.fileExists(atPath: $0.path) }
        if r.isEmpty { NSWorkspace.shared.open(FileManager.default.urls(for: .downloadsDirectory, in: .userDomainMask)[0]) }
        else { NSWorkspace.shared.activateFileViewerSelecting(r) }
    }
}
