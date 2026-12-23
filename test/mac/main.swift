import AppKit
// Sobe o núcleo e desenha o celular de verdade, conversando com um "celular" de teste. Uso: visual <pasta das imagens>
let out = URL(fileURLWithPath: CommandLine.arguments[1])
MainActor.assumeIsolated {
    let app = NSApplication.shared; app.setActivationPolicy(.accessory)
    let hub = Hub(), panel = PhonePanel(hub)
    hub.changed = {
        panel.adapt(); panel.phone.needsDisplay = true; panel.phone.browser.update()
        if hub.lost { panel.phone.browser.off() }
        if hub.link != nil || hub.lost { if !panel.isVisible { panel.place(); panel.orderFrontRegardless() }; if hub.link != nil && hub.computer { panel.phone.connected() } }
        else if panel.isVisible { panel.orderOut(nil) }
    }
    hub.askPair = { p in print("codigo", p.code); p.answer(true) }
    hub.start()
    func shot(_ n: String) {
        let v = panel.phone; v.layoutSubtreeIfNeeded(); v.display()
        let r = v.bitmapImageRepForCachingDisplay(in: v.bounds)!; v.cacheDisplay(in: v.bounds, to: r)
        try! r.representation(using: .png, properties: [:])!.write(to: out.appendingPathComponent(n + ".png")); print("foto", n, v.bounds.size)
    }
    func at(_ s: Double, _ f: @escaping () -> Void) { DispatchQueue.main.asyncAfter(deadline: .now() + s, execute: f) }
    func wait() {
        guard hub.link != nil else { at(0.3, wait); return }
        at(0.5) { shot("1-pequeno"); panel.toggle() }
        at(4) { shot("2-galeria"); panel.phone.browser.show(files: true) }
        at(6) { shot("3-arquivos"); panel.phone.browser.enter("DCIM/Camera") }
        at(8) { shot("4-pasta")
            hub.pull("DCIM/Camera/foto 1.jpg", dir: false, to: out.appendingPathComponent("puxada.jpg")) { print("puxou arquivo", $0 == nil) }
            hub.pull("Documentos", dir: true, to: out.appendingPathComponent("Docs")) { print("puxou pasta", $0 == nil) }
            hub.pull("naoexiste", dir: false, to: out.appendingPathComponent("x")) { print("inexistente falha", $0 != nil) }
            hub.pull("Vazia", dir: true, to: out.appendingPathComponent("Vazia")) { print("pasta vazia", $0 == nil) } }
        at(10) { hub.state = .busy(Progress(sending: false, name: "Vídeo da viagem de férias.mp4", index: 1, count: 1, done: 64, total: 100)); shot("6-copiando"); hub.state = .idle }
        at(11) { hub.send([out.appendingPathComponent("puxada.jpg")], into: "Documentos") }
        at(14) { panel.toggle(); shot("5-pequeno de novo"); nearby() }
    }
    // A janela dos aparelhos por perto, com um Android (porta 47801) e outro Mac (47802) de verdade.
    let radar = Radar(hub)
    var ads: [NetService] = []
    func ad(_ n: String, _ tipo: String, _ byte: UInt8, _ port: Int32) {
        let s = NetService(domain: "", type: "_cometa._tcp.", name: n, port: port)
        let id = Data(repeating: byte, count: 16).map { String(format: "%02x", $0) }.joined()
        s.setTXTRecord(NetService.data(fromTXTRecord: ["id": Data(id.utf8), "nome": Data(n.utf8), "tipo": Data(tipo.utf8)]))
        s.publish(); ads.append(s)
    }
    func radarShot(_ n: String) {
        let v = radar.view; v.display()
        let r = v.bitmapImageRepForCachingDisplay(in: v.bounds)!; v.cacheDisplay(in: v.bounds, to: r)
        try! r.representation(using: .png, properties: [:])!.write(to: out.appendingPathComponent(n + ".png")); print("foto", n, v.bounds.size, "aviso:", v.note)
    }
    func nearby() {
        // Os ids 09 e 00..0f são os que o Android e o Mac de teste usam.
        ad("Tablet", "tab", 9, 47801)
        let mac = NetService(domain: "", type: "_cometa._tcp.", name: "MacBook do escritório", port: 47802)
        mac.setTXTRecord(NetService.data(fromTXTRecord: ["id": Data("000102030405060708090a0b0c0d0e0f".utf8), "nome": Data("MacBook do escritório".utf8)]))
        mac.publish(); ads.append(mac)
        ad("Fire TV da sala", "tv", 3, 9); ad("PC da sala", "pc", 4, 9); ad("POCO F5 Pro", "cel", 5, 9)
        radar.open()
        at(5) {
            print("achou", radar.view.devices.map { "\($0.name)/\($0.kind)" }); radarShot("7-por-perto")
            let file = out.appendingPathComponent("puxada.jpg")
            if let m = radar.view.devices.first(where: { $0.name.hasPrefix("MacBook") }) { radar.view.drop(m, [file]) }
        }
        at(10) { radarShot("8-enviado-ao-mac")
            if let t = radar.view.devices.first(where: { $0.name == "Tablet" }) { radar.view.drop(t, [out.appendingPathComponent("puxada.jpg")]) } }
        at(16) { print("celular conectado:", hub.phone?.name ?? "nenhum", "janela aberta:", radar.isOpen); shot("9-tablet-conectado")
            radar.open(); radar.view.window?.setContentSize(NSSize(width: 560, height: 350)); }
        at(19) { radarShot("10-pequena"); radar.close(); print("fechada, procurando:", radar.view.devices.count); hub.disconnect(); computers() }
    }
    // Dois computadores: o outro mostra a pasta Downloads dele, e a janelinha só sai quando a pessoa fecha.
    var other: Hub?
    func check(_ t: String, _ ok: Bool) { print(ok ? "OK   " : "FALHA", t) }
    func computers() {
        let fm = FileManager.default, temp = fm.temporaryDirectory.appendingPathComponent("cometa-teste-\(UUID().uuidString)")
        let shared = temp.appendingPathComponent("do-outro"), mine = temp.appendingPathComponent("meus")
        try! fm.createDirectory(at: shared.appendingPathComponent("Fotos"), withIntermediateDirectories: true)
        try! fm.createDirectory(at: mine, withIntermediateDirectories: true)
        try! Data("segredo".utf8).write(to: temp.appendingPathComponent("segredo.txt"))
        try! Data("ola".utf8).write(to: shared.appendingPathComponent("relatorio de dezembro.txt"))
        try! Data("dentro".utf8).write(to: shared.appendingPathComponent("Fotos/dentro.txt"))
        try! Data("x".utf8).write(to: shared.appendingPathComponent(".oculto"))
        try! fm.createSymbolicLink(at: shared.appendingPathComponent("atalho"), withDestinationURL: temp)
        try! fm.copyItem(at: out.appendingPathComponent("puxada.jpg"), to: shared.appendingPathComponent("praia.jpg"))
        let o = Hub(store: Store(folder: temp.appendingPathComponent("loja"))); other = o
        o.askPair = { p in p.answer(true) }; o.downloads = shared; o.personal = shared; hub.downloads = mine; hub.personal = mine; o.start()
        let search = Search(me: hub.store.me)
        var near: Nearby?
        search.changed = { l in if near == nil, let d = l.first(where: { $0.id == o.store.me }) { near = d } }
        search.start()
        at(5) {
            search.stop()
            guard let d = near else { check("achou o outro Mac", false); finish(); return }
            check("o outro avisa que deixa ver a pasta", d.browses && d.computer)
            radar.open(); radar.view.card = hub.info(d); radarShot("11-informacoes"); radar.close()
            print("cartao:", hub.info(d))
            hub.reach(d, files: [], say: { print($0) }, done: { _ in })
        }
        at(10) {
            check("ligou no computador", hub.link != nil && hub.computer && o.link != nil)
            check("janela do computador na tela", panel.isVisible && panel.phone.big)
            shot("12a-galeria-pc"); panel.phone.browser.show(files: true)
            hub.ask(7, ["q": "dentro"]) { s, d in
                let e = ((try? JSONSerialization.jsonObject(with: d)) as? [String: Any])?["e"] as? [[String: Any]] ?? []
                check("a busca acha dentro das pastas", s == 0 && e.compactMap { $0["p"] as? String } == ["Fotos/dentro.txt"])
            }
            hub.ask(1, ["p": "", "o": 0]) { s, d in
                let e = ((try? JSONSerialization.jsonObject(with: d)) as? [String: Any])?["e"] as? [[String: Any]] ?? []
                let names = e.compactMap { $0["n"] as? String }
                print("lista:", names)
                check("as pastas do outro, sem ocultos nem atalhos", s == 0 && names == ["Fotos", "praia.jpg", "relatorio de dezembro.txt"])
            }
            hub.ask(1, ["p": "..", "o": 0]) { s, _ in check("não lista acima da pasta", s == 2) }
            hub.ask(1, ["p": "atalho", "o": 0]) { s, _ in check("não segue atalho", s == 2) }
            hub.pull("relatorio de dezembro.txt", dir: false, to: mine.appendingPathComponent("puxado.txt")) { check("puxou arquivo", $0 == nil) }
            hub.pull("Fotos", dir: true, to: mine.appendingPathComponent("FotosDoOutro")) { check("puxou pasta", $0 == nil && fm.fileExists(atPath: mine.appendingPathComponent("FotosDoOutro/dentro.txt").path)) }
            hub.pull("../segredo.txt", dir: false, to: mine.appendingPathComponent("s1")) { check("não sai da pasta", $0 != nil) }
        }
        at(13) { hub.fetch(["praia.jpg"]); hub.send([out.appendingPathComponent("puxada.jpg")], into: "Fotos"); panel.phone.browser.enter("Fotos") }
        at(16) {
            check("baixar vai para os meus Downloads", fm.fileExists(atPath: mine.appendingPathComponent("praia.jpg").path))
            check("soltar na subpasta grava nela", fm.fileExists(atPath: shared.appendingPathComponent("Fotos/puxada.jpg").path))
            shot("13-subpasta"); o.disconnect()
        }
        at(17) { shot("12-computador"); check("logo que cai a janela ainda está lá", panel.isVisible) }
        at(21) { check("o outro fechou: a janela some sozinha", !panel.isVisible && hub.link == nil && !hub.lost); finish() }
    }
    func finish() { other?.disconnect(); print("FIM"); exit(0) }
    wait(); app.run()
}
