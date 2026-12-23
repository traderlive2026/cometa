import AppKit

/// Aparelhos autorizados, em um arquivo que só o usuário do Mac pode ler.
final class Store {
    private struct Box: Codable { var me: Data; var peers: [Peer] }
    private let url: URL
    private let lock = NSLock()
    private var box: Box

    init(folder: URL? = nil) {
        let dir = folder ?? FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0].appendingPathComponent("Cometa")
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
    let store: Store
    init(store: Store = Store()) { self.store = store }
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
    private var pulls = Pulls()
    var peek: () -> Void = {}
    /// Onde caem os arquivos e o que outro computador pode ver.
    var downloads = FileManager.default.urls(for: .downloadsDirectory, in: .userDomainMask)[0]
    /// O que outro computador autorizado pode ver daqui.
    var personal = FileManager.default.homeDirectoryForCurrentUser
    /// A conexão caiu, mas a janelinha continua na tela até a pessoa fechar.
    private(set) var lost = false
    /// Muda a cada conexão nova, para a tela saber quando abrir.
    private(set) var session = 0
    private var outgoing = false, last: Nearby?
    private var seen: [Data: Nearby] = [:]
    var computer: Bool { phoneKind == "pc" || phoneKind == "mac" }

    /// Como chamar o aparelho conectado nas mensagens.
    var device: String { computer ? "computador" : ["tv": "TV", "tab": "tablet"][phoneKind] ?? "celular" }
    var toDevice: String { phoneKind == "tv" ? "na TV" : "no " + device }
    /// O tipo de cada aparelho ("cel", "tab" ou "tv"), aprendido na busca, para desenhar o ícone certo.
    var phoneKind: String { guard let p = phone else { return "cel" }
        // Quando é o aparelho que chama, o tipo ainda não é conhecido: o nome da TV diz o que ela é.
        return UserDefaults.standard.string(forKey: "tipo." + p.id.base64EncodedString())
            ?? (p.name.uppercased().split(whereSeparator: { !$0.isLetter }).contains("TV") ? "tv" : "cel") }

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
            case .link(let k, let p): DispatchQueue.main.async {
                if let c = k.computer { UserDefaults.standard.set(c, forKey: "tipo." + p.id.base64EncodedString()) }
                self.attach(k, p, mine: false)
            }
            case .delivery(let k, _): DispatchQueue.main.async { self.receive(k) }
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
        s.setTXTRecord(NetService.data(fromTXTRecord: ["id": Data(id.utf8), "nome": Data(name.utf8.prefix(200)), "tipo": Data("mac".utf8),
            "so": Data("macOS \(ProcessInfo.processInfo.operatingSystemVersion.majorVersion)".utf8),
            "v": Data((Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "").utf8), "navega": Data("1".utf8)]))
        s.publish(); service = s
    }

    private func attach(_ k: Link, _ p: Peer, mine: Bool) {
        let kind = UserDefaults.standard.string(forKey: "tipo." + p.id.base64EncodedString())
        let isComputer = kind == "pc" || kind == "mac"
        if let old = link {
            var refuse = false
            // Os dois clicaram ao mesmo tempo: os dois lados ficam com a ligação de quem tem o menor código.
            if isComputer && phone?.id == p.id && mine != outgoing {
                let iAmLower = store.me.lexicographicallyPrecedes(p.id)
                refuse = mine != iAmLower
            } else if isComputer && phone?.id != p.id, case .busy = state { refuse = true }   // no meio de um envio ninguém toma o lugar
            if refuse { DispatchQueue.global().async { k.close() }; return }
            old.closed = {}; DispatchQueue.global().async { old.close() }
        }
        if !mine { last = nil }
        link = k; phone = p; outgoing = mine; lost = false; session += 1; received = []
        let folder = downloads, home = personal
        var targets: [FileTarget] = []           // só a thread de leitura mexe
        let pulls = Pulls(); self.pulls = pulls
        k.poked = { [weak self, weak k] in DispatchQueue.main.async { if let self, self.link === k { self.peek() } } }
        // Só outro computador vê as pastas pessoais; um celular nunca.
        if isComputer { k.answer = { [weak k] op, body in Share.answer(home, op, body) { k?.send($0) } } }
        k.create = { n, _, tag in
            // "=" na frente: é a volta de um arquivo editado lá, e toma o lugar do antigo.
            if let tag, isComputer, tag.hasPrefix("/") || tag.hasPrefix("=/") {
                let t = try FileTarget(folder: Share.resolve(home, String(tag.drop { $0 == "=" })), name: n, replace: tag.hasPrefix("=")); targets.append(t); return t
            }
            if let tag { return try pulls.target(tag, n) }
            let t = try FileTarget(folder: folder, name: n); targets.append(t); return t
        }
        k.progress = { [weak self, weak k] p in
            let now = ProcessInfo.processInfo.systemUptime
            guard let self, now - self.lastTick > 0.05 || p.done == p.total else { return }
            self.lastTick = now
            DispatchQueue.main.async { if self.link === k { self.state = .busy(p) } }
        }
        k.finished = { [weak self, weak k] o in
            var saved: [URL] = []
            if !o.sending { pulls.batchEnded(!o.cancelled); saved = targets.map(\.final).filter { FileManager.default.fileExists(atPath: $0.path) }; targets = [] }
            DispatchQueue.main.async { if let self, self.link === k { self.finish(o, saved) } }
        }
        k.closed = { [weak self, weak k] in
            pulls.failAll()
            DispatchQueue.main.async {
                guard let self, self.link === k else { return }
                self.link = nil; self.lost = true; self.state = .idle
                // O outro fechou o Cometa ou a rede caiu: depois de 3 segundos sem voltar, a janela sai.
                let turn = self.session
                DispatchQueue.main.asyncAfter(deadline: .now() + 3) { if self.session == turn && self.lost && self.link == nil { self.disconnect() } }
            }
        }
        k.start(); state = .idle
    }

    /// Outro computador veio entregar arquivos: não mexe no celular conectado.
    private func receive(_ k: Link) {
        let folder = downloads
        var targets: [FileTarget] = []           // só a thread de leitura mexe
        k.create = { n, _, tag in
            guard tag == nil else { throw WireError.invalid }
            let t = try FileTarget(folder: folder, name: n); targets.append(t); return t
        }
        k.finished = { [weak self] o in
            guard !o.sending else { return }
            let saved = targets.map(\.final).filter { FileManager.default.fileExists(atPath: $0.path) }; targets = []
            DispatchQueue.main.async { if let self, !saved.isEmpty { self.received = saved; NSSound(named: "Glass")?.play() } }
        }
        k.start()
    }

    // MARK: Ir até um aparelho por perto

    /// Conecta (autorizando na primeira vez) e envia [files]. [say]: o que está acontecendo, para a janela.
    func reach(_ d: Nearby, files: [URL], say: @escaping (String) -> Void, done: @escaping (Bool) -> Void) {
        // Computador que deixa ver a pasta fica ligado, como um celular. Arquivos soltos nele são só entregues.
        let computer = d.computer && (!files.isEmpty || !d.browses), browse = d.computer && !computer
        UserDefaults.standard.set(d.kind, forKey: "tipo." + d.id.base64EncodedString()); seen[d.id] = d
        if !computer, link != nil, phone?.id == d.id { if !files.isEmpty { send(files) }; session += 1; changed(); done(true); return }
        guard !reaching.contains(d.id) else { return }
        reaching.insert(d.id); say("Conectando a \(d.name)…")
        let me = store.me, name = self.name, store = self.store
        DispatchQueue.global(qos: .userInitiated).async { [self] in
            func open(_ peer: Peer) throws -> Link {
                let s = try d.dial()
                do { return try Client.connect(s, id: me, peer: peer, computer: computer, browse: browse) } catch { s.close(); throw error }
            }
            var peer = store.peer(d.id), link: Link?, why = "\(d.name) não respondeu"
            do {
                if let p = peer {
                    do { link = try open(p) } catch WireError.notAuthorized { store.forget(p.id); peer = nil }
                }
                if peer == nil {
                    let s = try d.dial()
                    let pairing = try Client.pair(s, id: me, name: name)
                    DispatchQueue.main.async { say("Confira o número nos dois aparelhos"); self.askPair(pairing) }
                    let ok = pairing.wait()
                    DispatchQueue.main.async { self.pairDone(pairing, ok != nil) }
                    if let ok, ok.id == d.id {
                        store.save(ok); peer = ok
                        // O outro lado pode levar um instante para guardar a autorização.
                        for _ in 0..<5 where link == nil { Thread.sleep(forTimeInterval: 0.3); link = try? open(ok) }
                    } else { why = "Não foi autorizado" }
                }
            } catch {}
            DispatchQueue.main.async {
                self.reaching.remove(d.id)
                guard let k = link, let p = peer else { say(why); done(false); return }
                if computer { self.deliver(k, to: d.name, files, say: say, done: done) }
                else {
                    if self.link != nil && self.phone?.id == p.id && self.outgoing { DispatchQueue.global().async { k.close() } } else { self.attach(k, p, mine: true) }
                    self.last = d
                    if !files.isEmpty { self.send(files) }
                    say(""); done(true)
                }
            }
        }
    }
    private var reaching = Set<Data>()

    private func deliver(_ k: Link, to name: String, _ files: [URL], say: @escaping (String) -> Void, done: @escaping (Bool) -> Void) {
        var last = 0.0
        k.progress = { p in
            let now = ProcessInfo.processInfo.systemUptime
            guard now - last > 0.2, p.total > 0 else { return }
            last = now
            DispatchQueue.main.async { say("Enviando para \(name)… \(p.done * 100 / p.total)%") }
        }
        var over = false
        func end(_ t: String, _ ok: Bool) { DispatchQueue.main.async { if !over { over = true; say(t); done(ok) } } }
        k.finished = { [weak k] o in
            let good = o.ok == o.count && !o.cancelled
            end(good ? "Enviado para \(name)" : "Chegaram \(o.ok) de \(o.count)", good)
            k?.close()
        }
        k.closed = { end("A conexão com \(name) caiu", false) }
        k.start()
        DispatchQueue.global(qos: .userInitiated).async {
            let items = expand(files)
            if items.isEmpty { end("Nada para enviar", false); k.close() } else { k.send(items) }
        }
    }

    private func finish(_ o: Outcome, _ saved: [URL]) {
        let good = o.ok == o.count && !o.cancelled
        let n = o.ok == 1 ? "1 arquivo" : "\(o.ok) arquivos"
        if !saved.isEmpty { received = saved; NSSound(named: "Glass")?.play() }
        if o.cancelled { state = .done("Cancelado", "", false) }
        else if good { state = .done(n, o.sending ? toDevice.prefix(1).uppercased() + toDevice.dropFirst() : saved.isEmpty ? "No Mac" : "Em Downloads", true) }
        else { state = .done("\(o.ok) de \(o.count)", "Tente de novo", false) }
        DispatchQueue.main.asyncAfter(deadline: .now() + 2.5) { [weak self] in
            if let self, case .done = self.state { self.state = .idle }
        }
    }

    /// Envia o que foi solto no celular ou escolhido com o clique direito. [into]: pasta aberta do celular.
    func send(_ urls: [URL], into: String? = nil) {
        guard let k = link, !urls.isEmpty else { NSSound.beep(); return }
        let computer = self.computer
        DispatchQueue.global(qos: .userInitiated).async {
            var items = expand(urls)
            if let into { for i in items.indices { items[i].name = tagged(computer ? "/" + into : into, items[i].name) } }
            if items.isEmpty { DispatchQueue.main.async { NSSound.beep() } } else { k.send(items) }
        }
    }
    // MARK: Ver e puxar do celular

    func ask(_ op: UInt8, _ q: [String: Any], _ done: @escaping (Int, Data) -> Void) {
        guard let k = link, let b = try? JSONSerialization.data(withJSONObject: q) else { done(3, Data()); return }
        k.ask(op, b) { s, d in DispatchQueue.main.async { done(s, d) } }
    }
    private var asked: [(String, URL, Bool, (Error?) -> Void)] = []
    /// Copia do celular para [dest]. Vários pedidos seguidos viram um envio só.
    func pull(_ path: String, dir: Bool, to dest: URL, _ done: @escaping (Error?) -> Void) {
        asked.append((path, dest, dir, done))
        if asked.count == 1 { DispatchQueue.main.asyncAfter(deadline: .now() + 0.12) { [weak self] in self?.flush() } }
    }
    private var group = 0
    private struct Reply: Decodable { var f: [Int]; var v: [Int] }
    private func flush() {
        let l = asked; asked = []; group += 1
        guard link != nil else { l.forEach { $0.3(WireError.closed) }; return }
        // Cada pedido cabe folgado em uma mensagem.
        for from in stride(from: 0, to: l.count, by: 400) {
            group += 1; let g = group, p = pulls
            let i = l[from..<min(from + 400, l.count)].map { ["k": p.add(group: g, dest: $0.1, dir: $0.2, done: $0.3), "p": $0.0] as [String: Any] }
            ask(4, ["i": i]) { s, d in
                guard s == 0, let r = try? JSONDecoder().decode(Reply.self, from: d) else { p.fail(group: g); return }
                DispatchQueue.global().async { p.missing(r.f); p.empty(r.v) }
            }
        }
    }
    /// Copia para a pasta Downloads, como qualquer recebimento.
    func fetch(_ paths: [String]) { ask(4, ["i": paths.map { ["k": 0, "p": $0] as [String: Any] }]) { s, _ in if s != 0 { NSSound.beep() } } }

    func cancel() {
        guard let k = link, case .busy(let p) = state else { return }
        DispatchQueue.global().async { if p.sending { k.cancelSend() } else { k.cancelReceive() } }
    }
    /// A pessoa fechou: desliga e a janelinha some.
    func disconnect() {
        let k = link; link = nil; phone = nil; lost = false
        if let k { DispatchQueue.global().async { k.close() } }
        state = .idle
    }
    var canReconnect: Bool { lost && last != nil }
    func reconnect() { if canReconnect, let d = last { reach(d, files: [], say: { _ in }, done: { _ in }) } }

    /// O que dá para saber de um aparelho, em linhas "rótulo: valor".
    func info(_ d: Nearby) -> [String] {
        let kind = ["cel": "Celular", "tab": "Tablet", "tv": "TV", "pc": "Computador Windows", "mac": "Mac"][d.kind] ?? "Aparelho"
        var l = ["Nome: \(d.name)", "Tipo: \(kind)", "IP: \(d.hosts.prefix(3).joined(separator: ", "))"]
        if d.port > 0 { l.append("Porta: \(d.port)") }
        if !d.system.isEmpty { l.append("Sistema: \(d.system)") }
        if !d.version.isEmpty { l.append("Cometa: \(d.version)") }
        l.append("Autorizado: \(store.peer(d.id) != nil ? "sim" : "ainda não")")
        l.append("Código: " + d.id.prefix(4).map { String(format: "%02x", $0) }.joined())
        return l
    }
    func connectedInfo() -> [String] {
        guard let p = phone else { return [] }
        var d = seen[p.id] ?? Nearby(id: p.id, name: p.name, kind: phoneKind, hosts: [], port: 0)
        d.name = p.name
        if let a = link?.address, !a.isEmpty { d.hosts = [a] }
        return info(d) + ["Situação: \(link != nil ? "conectado" : "desconectado")"]
    }
    func showReceived() {
        let r = received.filter { FileManager.default.fileExists(atPath: $0.path) }
        if r.isEmpty { NSWorkspace.shared.open(FileManager.default.urls(for: .downloadsDirectory, in: .userDomainMask)[0]) }
        else { NSWorkspace.shared.activateFileViewerSelecting(r) }
    }
}
