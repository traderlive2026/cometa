import Foundation
// Uso: peer <pasta recebidos> <arquivo a devolver>
setvbuf(stdout, nil, _IOLBF, 0)
let a = CommandLine.arguments, dest = URL(fileURLWithPath: a[1]), back = a.dropFirst(2).map { URL(fileURLWithPath: $0) }
let me = Data((0..<16).map { UInt8($0) })
var peers: [Data: Peer] = [:]
let l = Listener(preferred: 47800)!
print("porta", l.port)
l.run { s in
    do {
        switch try Server.accept(s, id: me, name: "Mac de teste", peer: { peers[$0] }) {
        case .pairing(let p):
            print("codigo", p.code); p.answer(true)
            if let ok = p.wait() { peers[ok.id] = ok; print("autorizado", ok.name) } else { print("recusado") }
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
