import Foundation
#if canImport(CryptoKit)
import CryptoKit
#else
import Crypto
#endif
#if canImport(Darwin)
import Darwin
private let streamType = SOCK_STREAM
#else
import Glibc
private let streamType = Int32(SOCK_STREAM.rawValue)
#endif

// `Client.connect` tem o mesmo nome da chamada do sistema.
private let sysConnect = connect

// Núcleo sem interface: também é compilado e testado fora do Mac.

let chunk = 256 * 1024
private let maxFrame = chunk + 1024
private let magic = Data("PNT1".utf8)

enum WireError: Error { case closed, invalid, notAuthorized }

struct Peer: Codable { var id: Data; var name: String; var key: Data }

// MARK: Bytes

extension Data {
    mutating func be32(_ v: Int) { Swift.withUnsafeBytes(of: UInt32(v).bigEndian) { append(contentsOf: $0) } }
    mutating func be64(_ v: Int64) { Swift.withUnsafeBytes(of: v.bigEndian) { append(contentsOf: $0) } }
    func u32(_ at: Int) -> Int { (0..<4).reduce(0) { $0 << 8 | Int(self[startIndex + at + $1]) } }
    func i64(_ at: Int) -> Int64 {
        Int64(bitPattern: (0..<8).reduce(UInt64(0)) { $0 << 8 | UInt64(self[startIndex + at + $1]) })
    }
    func cut(_ a: Int, _ b: Int) -> Data { Data(self[(startIndex + a)..<(startIndex + b)]) }
    static func random(_ n: Int) -> Data {
        var g = SystemRandomNumberGenerator()
        return Data((0..<n).map { _ in UInt8.random(in: 0...255, using: &g) })
    }
}

enum Crypt {
    static func transcript(_ parts: Data...) -> Data {
        var h = SHA256()
        for p in parts { var n = Data(); n.be32(p.count); h.update(data: n); h.update(data: p) }
        return Data(h.finalize())
    }
    static func sha(_ d: Data) -> Data { Data(SHA256.hash(data: d)) }
    static func hmac(_ key: Data, _ label: String, _ t: Data) -> Data {
        Data(HMAC<SHA256>.authenticationCode(for: Data(label.utf8) + t, using: SymmetricKey(data: key)))
    }
    static func same(_ mac: Data, _ key: Data, _ label: String, _ t: Data) -> Bool {
        HMAC<SHA256>.isValidAuthenticationCode(mac, authenticating: Data(label.utf8) + t, using: SymmetricKey(data: key))
    }
    static func hkdf(_ ikm: Data, _ salt: Data, _ info: String, _ n: Int) -> Data {
        HKDF<SHA256>.deriveKey(inputKeyMaterial: SymmetricKey(data: ikm), salt: salt, info: Data(info.utf8),
                               outputByteCount: n).withUnsafeBytes { Data($0) }
    }
    static func agree(_ mine: P256.KeyAgreement.PrivateKey, _ other: Data) throws -> Data {
        let pub = try P256.KeyAgreement.PublicKey(x963Representation: other)
        return try mine.sharedSecretFromKeyAgreement(with: pub).withUnsafeBytes { Data($0) }
    }
}

// MARK: Socket

#if canImport(Darwin)
/// O padrão do Mac (128 KB) deixa o Wi-Fi rápido esperando. Pede 4 MB e, se o sistema recusar, menos.
private func roomy(_ fd: Int32, _ what: Int32) {
    for mb in [4, 2, 1] {
        var n = Int32(mb * 1024 * 1024)
        if setsockopt(fd, SOL_SOCKET, what, &n, 4) == 0 { return }
    }
}
#endif

final class Sock {
    private let fd: Int32
    private let lock = NSLock()
    private var isClosed = false
    init(_ fd: Int32) {
        self.fd = fd
        var on: Int32 = 1
        setsockopt(fd, Int32(IPPROTO_TCP), TCP_NODELAY, &on, 4)
        setsockopt(fd, SOL_SOCKET, SO_KEEPALIVE, &on, 4)
        #if canImport(Darwin)
        roomy(fd, SO_SNDBUF)
        setsockopt(fd, SOL_SOCKET, SO_NOSIGPIPE, &on, 4)
        // Celular que sumiu da rede é percebido em até uns 2 minutos, sem tráfego constante.
        var idle: Int32 = 90, every: Int32 = 10, tries: Int32 = 3
        setsockopt(fd, Int32(IPPROTO_TCP), TCP_KEEPALIVE, &idle, 4)
        setsockopt(fd, Int32(IPPROTO_TCP), TCP_KEEPINTVL, &every, 4)
        setsockopt(fd, Int32(IPPROTO_TCP), TCP_KEEPCNT, &tries, 4)
        #endif
        var w = timeval(tv_sec: 20, tv_usec: 0)
        setsockopt(fd, SOL_SOCKET, SO_SNDTIMEO, &w, socklen_t(MemoryLayout<timeval>.size))
    }
    func timeout(_ s: Int) {
        var t = timeval(tv_sec: s, tv_usec: 0)
        setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &t, socklen_t(MemoryLayout<timeval>.size))
    }
    /// Só encerra a conversa; o descritor é liberado quando ninguém mais usa este objeto.
    func close() {
        lock.lock(); defer { lock.unlock() }
        if !isClosed { isClosed = true; _ = shutdown(fd, Int32(2)) }
    }
    deinit {
        #if canImport(Darwin)
        _ = Darwin.close(fd)
        #else
        _ = Glibc.close(fd)
        #endif
    }
    func read(_ n: Int) throws -> Data {
        var d = Data(count: n)
        try d.withUnsafeMutableBytes { p in
            var got = 0
            while got < n {
                let r = recv(fd, p.baseAddress! + got, n - got, 0)
                if r > 0 { got += r } else if r < 0 && errno == EINTR { continue } else { throw WireError.closed }
            }
        }
        return d
    }
    func write(_ d: Data) throws {
        try d.withUnsafeBytes { p in
            var sent = 0
            while sent < d.count {
                #if canImport(Darwin)
                let r = Darwin.send(fd, p.baseAddress! + sent, d.count - sent, 0)
                #else
                let r = Glibc.send(fd, p.baseAddress! + sent, d.count - sent, Int32(MSG_NOSIGNAL))
                #endif
                if r > 0 { sent += r } else if r < 0 && errno == EINTR { continue } else { throw WireError.closed }
            }
        }
    }
    func frame(_ parts: Data...) throws {
        var d = Data(); d.be32(parts.reduce(0) { $0 + $1.count }); parts.forEach { d.append($0) }
        try write(d)
    }
    var address: String {
        var a = sockaddr_storage(); var n = socklen_t(MemoryLayout<sockaddr_storage>.size)
        var h = [CChar](repeating: 0, count: 1025)
        let ok = withUnsafeMutablePointer(to: &a) { $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
            getpeername(fd, $0, &n) == 0 && getnameinfo($0, n, &h, socklen_t(h.count), nil, 0, NI_NUMERICHOST) == 0 } }
        let s = ok ? String(cString: h) : ""
        return s.hasPrefix("::ffff:") ? String(s.dropFirst(7)) : s
    }
    func frame(max: Int = 1024) throws -> Data {
        let n = try read(4).u32(0)
        guard n >= 1 && n <= max else { throw WireError.invalid }
        return try read(n)
    }
}

final class Listener {
    let port: UInt16
    private let fd: Int32
    init?(preferred: UInt16) {
        // IPv6 atende também IPv4; sem IPv6 na máquina, usa só IPv4.
        guard let s = Listener.open(v6: true, preferred) ?? Listener.open(v6: false, preferred) else { return nil }
        (fd, port) = s
    }
    private static func open(v6: Bool, _ preferred: UInt16) -> (Int32, UInt16)? {
        let s = socket(v6 ? AF_INET6 : AF_INET, streamType, 0)
        guard s >= 0 else { return nil }
        var on: Int32 = 1, off: Int32 = 0
        setsockopt(s, SOL_SOCKET, SO_REUSEADDR, &on, 4)
        #if canImport(Darwin)
        roomy(s, SO_RCVBUF)  // Precisa vir antes da conexão; quem conecta herda.
        #endif
        if v6 { setsockopt(s, Int32(IPPROTO_IPV6), IPV6_V6ONLY, &off, 4) }
        func tryBind(_ p: UInt16) -> Bool {
            var a = sockaddr_storage(); let n: Int
            if v6 {
                n = MemoryLayout<sockaddr_in6>.size
                var x = sockaddr_in6(); x.sin6_family = sa_family_t(AF_INET6); x.sin6_port = p.bigEndian; x.sin6_addr = in6addr_any
                #if canImport(Darwin)
                x.sin6_len = UInt8(n)
                #endif
                withUnsafeMutableBytes(of: &a) { $0.storeBytes(of: x, as: sockaddr_in6.self) }
            } else {
                n = MemoryLayout<sockaddr_in>.size
                var x = sockaddr_in(); x.sin_family = sa_family_t(AF_INET); x.sin_port = p.bigEndian
                #if canImport(Darwin)
                x.sin_len = UInt8(n)
                #endif
                withUnsafeMutableBytes(of: &a) { $0.storeBytes(of: x, as: sockaddr_in.self) }
            }
            return withUnsafePointer(to: &a) { $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { bind(s, $0, socklen_t(n)) } } == 0
        }
        guard tryBind(preferred) || tryBind(0), listen(s, 8) == 0 else { _ = shutdown(s, Int32(2)); return nil }
        var a = sockaddr_storage(); var n = socklen_t(MemoryLayout<sockaddr_storage>.size)
        _ = withUnsafeMutablePointer(to: &a) { $0.withMemoryRebound(to: sockaddr.self, capacity: 1) { getsockname(s, $0, &n) } }
        // A porta fica no mesmo lugar (bytes 2 e 3) em IPv4 e IPv6.
        let port = withUnsafeBytes(of: &a) { UInt16($0[2]) << 8 | UInt16($0[3]) }
        return (s, port)
    }
    func run(_ handle: @escaping (Sock) -> Void) {
        let fd = self.fd
        let slots = DispatchSemaphore(value: 8)
        Thread.detachNewThread {
            while true {
                let c = accept(fd, nil, nil)
                if c < 0 { if errno == EBADF || errno == EINVAL { return }; usleep(50_000); continue }
                slots.wait()
                Thread.detachNewThread { handle(Sock(c)); slots.signal() }
            }
        }
    }
}

// MARK: Entrada de um celular

final class Pairing: NSObject {
    let code: String, peer: Peer
    private let sock: Sock, t: Data
    private let answered = DispatchSemaphore(value: 0)
    private let lock = NSLock()
    private var choice: Bool?
    private let mine: String, other: String
    /// [server]: quem foi encontrado. Muda só o rótulo de cada confirmação.
    init(_ s: Sock, _ t: Data, _ code: String, _ peer: Peer, server: Bool = true) {
        sock = s; self.t = t; self.code = code; self.peer = peer
        mine = server ? "ok-s" : "ok-c"; other = server ? "ok-c" : "ok-s"
    }

    func answer(_ ok: Bool) {
        lock.lock(); defer { lock.unlock() }
        if choice == nil { choice = ok; answered.signal() }
    }
    /// Espera as duas confirmações. Só devolve o aparelho se os dois lados aceitaram.
    func wait() -> Peer? {
        guard answered.wait(timeout: .now() + 120) == .success, choice == true else {
            try? sock.frame(Data([0])); sock.close(); return nil
        }
        defer { sock.close() }
        do {
            try sock.frame(Data([1]), Crypt.hmac(peer.key, mine, t))
            sock.timeout(120)
            let r = try sock.frame()
            return r.count == 33 && r[0] == 1 && Crypt.same(r.cut(1, 33), peer.key, other, t) ? peer : nil
        } catch { return nil }
    }
}

/// link: um celular que fica conectado. delivery: outro computador que veio só entregar arquivos.
enum Incoming { case pairing(Pairing), link(Link, Peer), delivery(Link, Peer) }

enum Server {
    static func accept(_ s: Sock, id: Data, name: String, peer: (Data) -> Peer?) throws -> Incoming {
        s.timeout(10)
        let f1 = try s.frame()
        guard f1.count >= 21, f1.cut(0, 4) == magic else { s.close(); throw WireError.invalid }
        let cid = f1.cut(5, 21), keys = P256.KeyAgreement.PrivateKey(), pk = keys.publicKey.x963Representation, n = Data.random(32)
        if f1[4] == 1 {
            guard f1.count >= 53 else { throw WireError.invalid }
            let f2 = pk + n + id + Data(name.utf8.prefix(200))
            try s.frame(f2)
            let f3 = try s.frame()
            guard f3.count == 97, Crypt.sha(f3) == f1.cut(21, 53) else { throw WireError.invalid }
            let z = try Crypt.agree(keys, f3.cut(0, 65)), t = Crypt.transcript(f1, f2, f3)
            let c = Crypt.hkdf(z, t, "cometa par codigo", 4).u32(0) % 1_000_000
            let who = String(decoding: f1.cut(53, f1.count), as: UTF8.self)
            return .pairing(Pairing(s, t, String(format: "%06d", c),
                                    Peer(id: cid, name: who.isEmpty ? "Celular" : String(who.prefix(60)),
                                         key: Crypt.hkdf(z, t, "cometa par chave", 32))))
        }
        guard f1[4] >= 2 && f1[4] <= 5, f1.count == 118 else { throw WireError.invalid }
        guard let p = peer(cid) else { try s.frame(Data([0])); s.close(); throw WireError.notAuthorized }
        let f2 = pk + n, t = Crypt.transcript(f1, f2)
        try s.frame(f2, Crypt.hmac(p.key, "s", t))
        guard Crypt.same(try s.frame(), p.key, "c", t) else { s.close(); throw WireError.notAuthorized }
        let z = try Crypt.agree(keys, f1.cut(21, 86)) + p.key
        s.timeout(0)
        let k = Link(s, sendKey: Crypt.hkdf(z, t, "s2c", 32), recvKey: Crypt.hkdf(z, t, "c2s", 32))
        k.computer = f1[4] == 4 ? "pc" : f1[4] == 5 ? "mac" : nil
        return f1[4] == 3 ? .delivery(k, p) : .link(k, p)
    }
}

/// O lado que encontrou e conecta: o Mac chamando um celular, tablet, TV ou outro computador.
enum Client {
    static func dial(_ host: String, _ port: UInt16, ms: Int32 = 2500) throws -> Sock {
        var hint = addrinfo(); hint.ai_socktype = streamType; hint.ai_flags = AI_NUMERICSERV
        var list: UnsafeMutablePointer<addrinfo>?
        guard getaddrinfo(host, String(port), &hint, &list) == 0 else { throw WireError.closed }
        defer { freeaddrinfo(list) }
        var next = list
        while let a = next {
            next = a.pointee.ai_next
            let fd = socket(a.pointee.ai_family, streamType, 0)
            guard fd >= 0 else { continue }
            let s = Sock(fd)  // se não conectar, o descritor é liberado junto
            #if canImport(Darwin)
            roomy(fd, SO_RCVBUF)
            #endif
            let flags = fcntl(fd, F_GETFL, 0)
            _ = fcntl(fd, F_SETFL, flags | O_NONBLOCK)
            var ok = sysConnect(fd, a.pointee.ai_addr, a.pointee.ai_addrlen) == 0
            if !ok && errno == EINPROGRESS {
                var p = pollfd(fd: fd, events: Int16(POLLOUT), revents: 0)
                if poll(&p, 1, ms) == 1 {
                    var err: Int32 = 0; var n = socklen_t(4)
                    ok = getsockopt(fd, SOL_SOCKET, SO_ERROR, &err, &n) == 0 && err == 0
                }
            }
            if ok { _ = fcntl(fd, F_SETFL, flags); return s }
        }
        throw WireError.closed
    }

    static func pair(_ s: Sock, id: Data, name: String) throws -> Pairing {
        s.timeout(15)
        let keys = P256.KeyAgreement.PrivateKey(), pk = keys.publicKey.x963Representation, n = Data.random(32)
        let f3 = pk + n
        let f1 = magic + Data([1]) + id + Crypt.sha(f3) + Data(name.utf8.prefix(200))
        try s.frame(f1)
        let f2 = try s.frame()
        guard f2.count >= 113 else { throw WireError.invalid }
        try s.frame(f3)
        let z = try Crypt.agree(keys, f2.cut(0, 65)), t = Crypt.transcript(f1, f2, f3)
        let c = Crypt.hkdf(z, t, "cometa par codigo", 4).u32(0) % 1_000_000
        let who = String(decoding: f2.cut(113, f2.count), as: UTF8.self)
        return Pairing(s, t, String(format: "%06d", c),
                       Peer(id: f2.cut(97, 113), name: who.isEmpty ? "Aparelho" : String(who.prefix(60)),
                            key: Crypt.hkdf(z, t, "cometa par chave", 32)), server: false)
    }

    /// [computer]: entrega entre computadores, que não vira o "celular conectado" do outro lado.
    /// [browse]: liga este Mac a outro computador, para um ver a pasta Downloads do outro.
    static func connect(_ s: Sock, id: Data, peer: Peer, computer: Bool, browse: Bool = false) throws -> Link {
        s.timeout(10)
        let keys = P256.KeyAgreement.PrivateKey()
        let f1 = magic + Data([browse ? 5 : computer ? 3 : 2]) + id + keys.publicKey.x963Representation + Data.random(32)
        try s.frame(f1)
        let r = try s.frame()
        guard r.count == 129 else { throw WireError.notAuthorized }
        let f2 = r.cut(0, 97), t = Crypt.transcript(f1, f2)
        guard Crypt.same(r.cut(97, 129), peer.key, "s", t) else { throw WireError.notAuthorized }
        try s.frame(Crypt.hmac(peer.key, "c", t))
        let z = try Crypt.agree(keys, f2.cut(0, 65)) + peer.key
        s.timeout(0)
        return Link(s, sendKey: Crypt.hkdf(z, t, "c2s", 32), recvKey: Crypt.hkdf(z, t, "s2c", 32))
    }
}

// MARK: Conexão

struct Item { var name: String; var url: URL; var size: Int64 }

/// Um nome pode vir com destino: \u{1}destino\u{1}nome.
func splitName(_ raw: String) -> (tag: String?, name: String) {
    guard raw.hasPrefix("\u{1}"), let e = raw.dropFirst().firstIndex(of: "\u{1}") else { return (nil, raw) }
    return (String(raw[raw.index(after: raw.startIndex)..<e]), String(raw[raw.index(after: e)...]))
}
func tagged(_ tag: String, _ name: String) -> String { "\u{1}\(tag)\u{1}\(name)" }

protocol Target: AnyObject { func write(_ d: Data) throws; func commit() throws; func abort() }

struct Progress { var sending: Bool; var name: String; var index: Int; var count: Int; var done: Int64; var total: Int64 }
struct Outcome { var sending: Bool; var ok: Int; var count: Int; var cancelled: Bool }

/// Conexão cifrada, usada nos dois sentidos ao mesmo tempo. Parada, não gasta processador.
final class Link {
    var create: (String, Int64, String?) throws -> Target = { _, _, _ in throw WireError.invalid }
    var progress: (Progress) -> Void = { _ in }
    var finished: (Outcome) -> Void = { _ in }
    var closed: () -> Void = {}
    /// O celular avisou que vale a pena olhar de novo.
    var poked: () -> Void = {}
    /// Pedido do outro lado (abrir uma pasta, puxar um arquivo). Só computadores ligados entre si respondem.
    var answer: (Int, Data) -> (Int, Data) = { _, _ in (2, Data()) }
    /// Quem chegou: "pc" ou "mac" quando é outro computador querendo ficar ligado.
    var computer: String?

    private let sock: Sock, sk: SymmetricKey, rk: SymmetricKey
    private var sn: UInt64 = 0, rn: UInt64 = 0
    private let out = NSLock(), gate = NSCondition()
    private let queue = DispatchQueue(label: "cometa.envia", qos: .userInitiated)
    // Protegidos por `gate`.
    private var waiting = Set<Int>(), okCount = 0, isOpen = true, stopSend = false, refused = false
    private var nextId = 1
    private var asks: [Int: (Int, Data) -> Void] = [:], nextAsk = 1   // protegidos por `gate`

    init(_ s: Sock, sendKey: Data, recvKey: Data) { sock = s; sk = SymmetricKey(data: sendKey); rk = SymmetricKey(data: recvKey) }

    func start() {
        let t = Thread { [self] in readLoop() }
        t.qualityOfService = .userInitiated; t.name = "cometa.le"; t.start()
    }
    func send(_ items: [Item]) { if !items.isEmpty { queue.async { [self] in sendBatch(items) } } }
    /// Pergunta algo ao celular. Situação: 0 certo, 1 falta liberar no celular, 2 erro, 3 sem resposta.
    func ask(_ op: UInt8, _ body: Data, _ done: @escaping (Int, Data) -> Void) {
        let id = with { () -> Int in let i = nextAsk; nextAsk += 1; if isOpen { asks[i] = done; return i }; return -1 }
        guard id > 0 else { done(3, Data()); return }
        askQueue.async { [self] in
            var b = Data(); b.be32(id); b.append(op); b.append(body)
            if (try? put(8, b)) == nil { answered(id, 3, Data()) }
        }
        // Um Cometa antigo no celular não responde.
        askQueue.asyncAfter(deadline: .now() + 25) { [weak self] in self?.answered(id, 3, Data()) }
    }
    private let askQueue = DispatchQueue(label: "cometa.pede", qos: .userInitiated)
    private func answered(_ id: Int, _ st: Int, _ d: Data) { if let f = with({ asks.removeValue(forKey: id) }) { f(st, d) } }

    /// Endereço de rede do outro lado.
    var address: String { sock.address }
    func cancelSend() { with { stopSend = true; gate.broadcast() } }
    func cancelReceive() { with { refused = true }; try? put(6, Data([2])) }
    func close() { try? put(7); shut() }

    private func with<T>(_ f: () -> T) -> T { gate.lock(); defer { gate.unlock() }; return f() }
    private func shut() {
        let was = with { () -> Bool in let o = isOpen; isOpen = false; gate.broadcast(); return o }
        guard was else { return }
        sock.close()
        let left = with { () -> [(Int, Data) -> Void] in let l = Array(asks.values); asks = [:]; return l }
        left.forEach { $0(3, Data()) }
        closed()
    }
    private func nonce(_ n: UInt64) throws -> AES.GCM.Nonce {
        var d = Data(count: 4); withUnsafeBytes(of: n.bigEndian) { d.append(contentsOf: $0) }
        return try AES.GCM.Nonce(data: d)
    }
    private func put(_ type: UInt8, _ body: Data = Data()) throws {
        var p = Data(capacity: body.count + 1); p.append(type); p.append(body)
        out.lock(); defer { out.unlock() }
        let b = try AES.GCM.seal(p, using: sk, nonce: nonce(sn)); sn += 1
        var f = Data(capacity: p.count + 20); f.be32(p.count + 16); f.append(b.ciphertext); f.append(b.tag)
        try sock.write(f)
    }

    private func sendBatch(_ items: [Item]) {
        guard with({ () -> Bool in stopSend = false; waiting.removeAll(); okCount = 0; return isOpen }) else {
            finished(Outcome(sending: true, ok: 0, count: items.count, cancelled: false)); return
        }
        do {
            let total = items.reduce(Int64(0)) { $0 + $1.size }
            var head = Data(); head.be32(items.count); head.be64(total); try put(1, head)
            var done: Int64 = 0
            for (i, it) in items.enumerated() {
                if with({ stopSend }) { break }
                let id = nextId, shown = splitName(it.name).name; nextId += 1
                with { _ = waiting.insert(id) }
                var b = Data(); b.be32(id); b.be64(it.size); b.append(contentsOf: it.name.utf8); try put(2, b)
                progress(Progress(sending: true, name: shown, index: i + 1, count: items.count, done: done, total: total))
                var failed = false
                if let f = try? FileHandle(forReadingFrom: it.url) {
                    defer { try? f.close() }
                    while !with({ stopSend }) {
                        var d: Data?
                        do { d = try autoreleasepoolIfNeeded { try f.read(upToCount: chunk) } } catch { failed = true; break }
                        guard let part = d, !part.isEmpty else { break }
                        var m = Data(capacity: part.count + 4); m.be32(id); m.append(part)
                        try put(3, m)
                        done += Int64(part.count)
                        progress(Progress(sending: true, name: shown, index: i + 1, count: items.count, done: done, total: total))
                    }
                } else { failed = true }
                if !with({ stopSend }) || failed { var e = Data(); e.be32(id); e.append(failed ? 1 : 0); try put(4, e) }
            }
            let (ok, stop) = with { () -> (Int, Bool) in
                while isOpen && !stopSend && !waiting.isEmpty { gate.wait() }
                return (okCount, stopSend)
            }
            if stop { try put(6, Data([1])) }
            finished(Outcome(sending: true, ok: ok, count: items.count, cancelled: stop))
        } catch {
            finished(Outcome(sending: true, ok: 0, count: items.count, cancelled: false)); shut()
        }
    }

    private func readLoop() {
        var target: Target?, cur = 0, size: Int64 = 0, got: Int64 = 0, name = ""
        var count = 0, index = 0, total: Int64 = 0, done: Int64 = 0, saved = 0, active = false
        func drop() { target?.abort(); target = nil }
        func tell() { if !with({ refused }) { progress(Progress(sending: false, name: name, index: index, count: count, done: done, total: total)) } }
        func one() throws -> Bool {
            let n = try sock.read(4).u32(0)
            guard n >= 17 && n <= maxFrame else { throw WireError.invalid }
            let c = try sock.read(n)
            let b = try AES.GCM.open(AES.GCM.SealedBox(nonce: nonce(rn), ciphertext: c.prefix(n - 16), tag: c.suffix(16)), using: rk)
            rn += 1
            func need(_ k: Int) throws { if b.count < k { throw WireError.invalid } }
            try need(1)
            switch b[b.startIndex] {
            case 1:
                try need(13); drop(); with { refused = false }; active = true
                count = b.u32(1); total = b.i64(5); index = 0; done = 0; saved = 0
            case 2:
                try need(14); drop()
                cur = b.u32(1); size = b.i64(5); got = 0; index += 1
                let full = splitName(String(decoding: b.dropFirst(13), as: UTF8.self)); name = full.name
                if !with({ refused }) { target = try? create(cleanName(name), size, full.tag) }
                tell()
            case 3:
                try need(5); let k = b.count - 5; got += Int64(k); done += Int64(k)
                if b.u32(1) == cur, let t = target { do { try t.write(b.dropFirst(5)) } catch { drop() } }
                tell()
            case 4:
                try need(6); let t = target; target = nil; var ok = false
                if let t = t {
                    if b[b.startIndex + 5] == 0 && (size < 0 || got == size) { ok = (try? t.commit()) != nil }
                    if !ok { t.abort() }
                }
                if ok { saved += 1 }
                if !with({ refused }) {
                    var a = b.cut(1, 5); a.append(ok ? 0 : 1); try put(5, a)
                    if index == count { active = false; finished(Outcome(sending: false, ok: saved, count: count, cancelled: false)) }
                }
            case 5:
                try need(6)
                with { if waiting.remove(b.u32(1)) != nil && b[b.startIndex + 5] == 0 { okCount += 1 }; gate.broadcast() }
            case 6:
                try need(2)
                if b[b.startIndex + 1] == 1 {
                    drop()
                    if active { active = false; finished(Outcome(sending: false, ok: saved, count: count, cancelled: true)) }
                } else { cancelSend() }
            case 7: return false
            case 8:
                try need(6)
                let head = b.cut(1, 5), op = Int(b[b.startIndex + 5]), query = b.cut(6, b.count)
                DispatchQueue.global(qos: .userInitiated).async { [self] in
                    let (st, data) = answer(op, query)
                    var r = head; r.append(UInt8(st)); r.append(data); try? put(9, r)
                }
            case 9: try need(6); answered(b.u32(1), Int(b[b.startIndex + 5]), b.cut(6, b.count))
            case 10: poked()
            default: break
            }
            return true
        }
        while (try? autoreleasepoolIfNeeded { try one() }) == true {}
        drop()
        if active { finished(Outcome(sending: false, ok: saved, count: count, cancelled: false)) }
        shut()
    }
}

func autoreleasepoolIfNeeded<T>(_ f: () throws -> T) rethrows -> T {
    #if canImport(Darwin)
    return try autoreleasepool(invoking: f)
    #else
    return try f()
    #endif
}

// MARK: Arquivos

/// Nada que venha da rede pode escrever fora da pasta de destino.
func cleanName(_ raw: String) -> String {
    let parts = raw.split(separator: "/").map { p -> String in
        var s = String(String.UnicodeScalarView(p.unicodeScalars.filter { $0.value >= 32 && !"\\:".unicodeScalars.contains($0) }))
        s = s.trimmingCharacters(in: .whitespaces)
        while s.hasPrefix(".") { s.removeFirst() }
        return s.count > 120 ? String(s.prefix(100)) + String(s.suffix(20)) : s
    }.filter { !$0.isEmpty }
    return parts.isEmpty ? "arquivo" : parts.suffix(8).joined(separator: "/")
}

final class FileTarget: Target {
    private let h: FileHandle, tmp: URL
    private(set) var final: URL
    private let replace: Bool
    init(folder: URL, name: String, replace: Bool = false) throws {
        self.replace = replace
        final = folder.appendingPathComponent(name)
        try FileManager.default.createDirectory(at: final.deletingLastPathComponent(), withIntermediateDirectories: true)
        tmp = final.deletingLastPathComponent().appendingPathComponent(".cometa-\(UUID().uuidString)")
        guard FileManager.default.createFile(atPath: tmp.path, contents: nil) else { throw WireError.invalid }
        h = try FileHandle(forWritingTo: tmp)
    }
    func write(_ d: Data) throws { try h.write(contentsOf: d) }
    func commit() throws {
        try h.close()
        let base = final, ext = base.pathExtension, stem = base.deletingPathExtension().lastPathComponent
        var n = 1
        if replace && FileManager.default.fileExists(atPath: final.path) { try FileManager.default.trashItem(at: final, resultingItemURL: nil) }
        while FileManager.default.fileExists(atPath: final.path) {
            n += 1
            final = base.deletingLastPathComponent().appendingPathComponent(ext.isEmpty ? "\(stem) \(n)" : "\(stem) \(n).\(ext)")
        }
        try FileManager.default.moveItem(at: tmp, to: final)
    }
    func abort() { try? h.close(); try? FileManager.default.removeItem(at: tmp) }
}

/// Transforma arquivos e pastas soltos pelo usuário em uma lista de envio.
func expand(_ urls: [URL]) -> [Item] {
    let fm = FileManager.default
    func size(_ u: URL) -> Int64 { Int64((try? u.resourceValues(forKeys: [.fileSizeKey]))?.fileSize ?? 0) }
    func isDir(_ u: URL) -> Bool { (try? u.resourceValues(forKeys: [.isDirectoryKey]))?.isDirectory ?? false }
    var out: [Item] = []
    for u in urls {
        guard isDir(u) else { out.append(Item(name: u.lastPathComponent, url: u, size: size(u))); continue }
        let base = u.standardizedFileURL.path
        guard let e = fm.enumerator(at: u, includingPropertiesForKeys: [.fileSizeKey, .isRegularFileKey], options: [.skipsHiddenFiles]) else { continue }
        for case let f as URL in e where (try? f.resourceValues(forKeys: [.isRegularFileKey]))?.isRegularFile == true {
            let p = f.standardizedFileURL.path
            guard p.hasPrefix(base + "/") else { continue }
            out.append(Item(name: u.lastPathComponent + "/" + p.dropFirst(base.count + 1), url: f, size: size(f)))
        }
    }
    return out
}

// MARK: Puxar do celular

/// O que foi puxado do celular e onde cada coisa deve cair.
final class Pulls {
    private struct One { var group: Int; var dest: URL; var dir: Bool; var bad = false; var done: (Error?) -> Void }
    private let lock = NSLock()
    private var all: [Int: One] = [:], next = 1, active: Int?
    private func with<T>(_ f: () -> T) -> T { lock.lock(); defer { lock.unlock() }; return f() }

    func add(group: Int, dest: URL, dir: Bool, done: @escaping (Error?) -> Void) -> Int {
        with { let k = next; next += 1; all[k] = One(group: group, dest: dest, dir: dir, done: done); return k }
    }
    private func end(_ k: Int, _ e: Error?) { if let o = with({ all.removeValue(forKey: k) }) { o.done(e) } }

    /// Chamado para cada arquivo que chega com número. Número desconhecido é recusado.
    func target(_ tag: String, _ name: String) throws -> Target {
        guard let k = Int(tag), let o = with({ () -> One? in let o = all[k]; if let o { active = o.group }; return o }) else { throw WireError.invalid }
        let t = o.dir ? try FileTarget(folder: o.dest, name: name)
                      : try FileTarget(folder: o.dest.deletingLastPathComponent(), name: o.dest.lastPathComponent)
        return Watched(t) { [weak self] ok in
            guard let self else { return }
            if !o.dir { self.end(k, ok ? nil : WireError.closed) } else if !ok { self.with { self.all[k]?.bad = true } }
        }
    }
    /// Acabou uma leva: o que era dela e não chegou, não chega mais.
    func batchEnded(_ whole: Bool) {
        guard let g = with({ () -> Int? in let a = active; active = nil; return a }) else { return }
        for (k, o) in with({ all.filter { $0.value.group == g } }) { end(k, whole && o.dir && !o.bad ? nil : WireError.closed) }
    }
    func missing(_ k: [Int]) { k.forEach { end($0, WireError.closed) } }
    func empty(_ k: [Int]) {
        for i in k { if let o = with({ all[i] }) {
            do { try FileManager.default.createDirectory(at: o.dest, withIntermediateDirectories: true); end(i, nil) } catch { end(i, error) }
        } }
    }
    func fail(group: Int) { for k in with({ all.filter { $0.value.group == group }.map(\.key) }) { end(k, WireError.closed) } }
    func failAll() { for k in with({ Array(all.keys) }) { end(k, WireError.closed) } }

    private final class Watched: Target {
        let t: FileTarget, end: (Bool) -> Void
        init(_ t: FileTarget, _ e: @escaping (Bool) -> Void) { self.t = t; end = e }
        func write(_ d: Data) throws { try t.write(d) }
        func commit() throws { do { try t.commit() } catch { t.abort(); end(false); throw error }; end(true) }
        func abort() { t.abort(); end(false) }
    }
}
