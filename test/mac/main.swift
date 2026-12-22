import AppKit
// Sobe o núcleo e desenha o celular de verdade, conversando com um "celular" de teste. Uso: visual <pasta das imagens>
let out = URL(fileURLWithPath: CommandLine.arguments[1])
MainActor.assumeIsolated {
    let app = NSApplication.shared; app.setActivationPolicy(.accessory)
    let hub = Hub(), panel = PhonePanel(hub)
    hub.changed = { panel.phone.needsDisplay = true; panel.phone.browser.update(); if hub.link != nil && !panel.isVisible { panel.place(); panel.orderFrontRegardless() } }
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
        at(19) { radarShot("10-pequena"); radar.close(); print("fechada, procurando:", radar.view.devices.count); hub.link?.close(); exit(0) }
    }
    wait(); app.run()
}
