import Foundation
// Uso: peer <pasta recebidos> <arquivo a devolver>
setvbuf(stdout, nil, _IOLBF, 0)
let a = CommandLine.arguments
// Modo cliente: peer cliente <host> <porta> <mac|cel> <arquivo> — o Mac indo até outro aparelho.
if a[1] == "cliente" {
    let id = Data((0..<16).map { UInt8($0 + 100) }), port = UInt16(a[3])!, computer = a[4] == "mac"
    let pairing = try Client.pair(try Client.dial(a[2], port), id: id, name: "Mac cliente")
    print("codigo", pairing.code); pairing.answer(true)
    guard let peer = pairing.wait() else { print("FALHA autorizar"); exit(1) }
    var link: Link?
    for _ in 0..<10 where link == nil { usleep(300_000); link = try? Client.connect(try Client.dial(a[2], port), id: id, peer: peer, computer: computer) }
    guard let k = link else { print("FALHA conectar"); exit(1) }
    k.finished = { o in print("cliente fim", o.ok, o.count); exit(o.ok == o.count ? 0 : 1) }
    k.start(); k.send(expand(a.dropFirst(5).map { URL(fileURLWithPath: $0) }))
    sleep(30); print("FALHA sem resposta"); exit(1)
}
let dest = URL(fileURLWithPath: a[1]), back = a.dropFirst(2).map { URL(fileURLWithPath: $0) }
let me = Data((0..<16).map { UInt8($0) })
var peers: [Data: Peer] = [:]
let l = Listener(preferred: UInt16(ProcessInfo.processInfo.environment["PORTA"] ?? "") ?? 47800)!
print("porta", l.port)
l.run { s in
    do {
        switch try Server.accept(s, id: me, name: "Mac de teste", peer: { peers[$0] }) {
        case .pairing(let p):
            print("codigo", p.code); p.answer(true)
            if let ok = p.wait() { peers[ok.id] = ok; print("autorizado", ok.name) } else { print("recusado") }
        case .delivery(let k, let p):
            print("entrega de", p.name)
            k.create = { n, _, _ in try FileTarget(folder: dest, name: n) }
            k.finished = { o in print("fim", o) }
            k.start()
        case .link(let k, let p):
            print("conectado", p.name)
            k.create = { n, _, _ in try FileTarget(folder: dest, name: n) }
            k.finished = { o in print("fim", o); if !o.sending { k.send(expand(back)) } }
            k.closed = { print("fechou") }
            k.start()
        }
    } catch { print("erro", error) }
}
while true { sleep(100) }
