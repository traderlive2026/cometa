import AppKit
import ServiceManagement

final class AppDelegate: NSObject, NSApplicationDelegate, NSMenuDelegate {
    private let hub = Hub()
    private var item: NSStatusItem!
    private lazy var panel = PhonePanel(hub)
    private var hidden = false
    private lazy var radar = Radar(hub)
    private var asking: (Pairing, NSAlert)?
    private var version: String { Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "0" }

    func applicationDidFinishLaunching(_ n: Notification) {
        item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        let icon = NSImage(systemSymbolName: "macbook.and.iphone", accessibilityDescription: "Cometa") ?? NSImage(systemSymbolName: "iphone", accessibilityDescription: "Cometa")
        icon?.isTemplate = true; item.button?.image = icon
        let m = NSMenu(); m.delegate = self; item.menu = m
        hub.changed = { [weak self] in self?.refresh() }
        // Fora da fila principal: com o aviso aberto, os outros eventos continuam chegando.
        hub.askPair = { [weak self] p in self?.perform(#selector(AppDelegate.ask(_:)), with: p, afterDelay: 0, inModes: [.common]) }
        hub.pairDone = { [weak self] p, ok in self?.paired(p, ok) }
        hub.peek = { [weak self] in guard let p = self?.panel.phone, p.big else { return }; p.browser.show(files: p.browser.files) }
        PhoneView.radar = { [weak self] in self?.radar.open() }
        hub.start()
        NSApp.servicesProvider = self
        NSUpdateDynamicServices()
        if !UserDefaults.standard.bool(forKey: "jaAbriu") {
            UserDefaults.standard.set(true, forKey: "jaAbriu")
            tell("O Cometa está na barra de menus", "Abra o Cometa no celular, na mesma rede Wi-Fi, e toque neste Mac.\n\nQuando os dois estiverem conectados, o celular aparece no canto da tela: é só soltar os arquivos em cima dele.")
        }
        Updater.clean()
    }

    private func refresh() {
        panel.adapt(); panel.phone.needsDisplay = true; panel.phone.browser.update()
        let on = hub.link != nil || hub.lost
        if hub.lost { panel.phone.browser.off() }
        if on && !hidden {
            if !panel.isVisible { panel.place(); panel.orderFrontRegardless() }
            if hub.link != nil { panel.phone.connected() }
        } else if panel.isVisible { panel.orderOut(nil) }
        if !on { hidden = false }
        item.button?.appearsDisabled = hub.link == nil
    }

    // MARK: Autorizar

    @objc private func ask(_ p: Pairing) {
        guard asking == nil else { p.answer(false); return }
        let a = NSAlert()
        a.messageText = "Autorizar \(p.peer.name)?"
        a.informativeText = "Confira se o outro aparelho mostra este mesmo número:\n\n\(p.code.prefix(3)) \(p.code.suffix(3))\n\nDepois disso os dois conectam sem perguntar. Outro computador autorizado vê, muda e apaga os seus arquivos pessoais."
        a.addButton(withTitle: "É igual, autorizar"); a.addButton(withTitle: "Não autorizar")
        a.buttons[0].keyEquivalent = ""       // ninguém autoriza sem querer apertando Enter
        a.window.level = .floating
        asking = (p, a)
        NSApp.activate(ignoringOtherApps: true)
        let r = a.runModal()
        if r == .alertFirstButtonReturn { p.answer(true) } else if r == .alertSecondButtonReturn { p.answer(false) }
        if asking?.0 === p { asking = nil }
    }
    private func paired(_ p: Pairing, _ ok: Bool) {
        if asking?.0 === p { NSApp.abortModal(); asking = nil }
    }

    // MARK: Clique direito em um arquivo

    @objc func enviarParaCelular(_ pb: NSPasteboard, userData: String?, error: AutoreleasingUnsafeMutablePointer<NSString>) {
        let u = pb.readObjects(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) as? [URL] ?? []
        guard hub.link != nil else { tell("Nenhum celular conectado", "Abra o Cometa no celular, na mesma rede Wi-Fi, e tente de novo."); return }
        hub.send(u)
    }

    // MARK: Menu

    func menuNeedsUpdate(_ m: NSMenu) {
        m.removeAllItems()
        func add(_ t: String, _ s: Selector?, on: Bool = false, to menu: NSMenu? = nil, tag: Int = 0) {
            let i = NSMenuItem(title: t, action: s, keyEquivalent: ""); i.target = self; i.state = on ? .on : .off; i.tag = tag
            (menu ?? m).addItem(i)
        }
        if let p = hub.phone {
            add("\(hub.lost ? "Desconectado" : "Conectado"): \(p.name)", nil)
            add(hidden ? "Mostrar \(hub.phoneKind == "tv" ? "a TV" : "o " + hub.device) na tela" : "Esconder \(hub.phoneKind == "tv" ? "a TV" : "o " + hub.device) da tela", #selector(toggle))
            add("Fechar a janelinha", #selector(leave))
        } else { add("Nenhum celular conectado", nil) }
        add("Mostrar dispositivos encontrados", #selector(nearby))
        add("Mostrar recebidos", #selector(received)); m.addItem(.separator())
        let ps = hub.store.peers
        if !ps.isEmpty {
            let sub = NSMenu(); for (i, p) in ps.enumerated() { add("Esquecer \(p.name)", #selector(forget(_:)), to: sub, tag: i) }
            let i = NSMenuItem(title: "Aparelhos autorizados", action: nil, keyEquivalent: ""); i.submenu = sub; m.addItem(i)
        }
        add("Abrir quando ligar o Mac", #selector(login), on: SMAppService.mainApp.status == .enabled)
        add("Procurar atualização", #selector(checkNow)); m.addItem(.separator())
        add("Cometa \(version)", nil); add("Sair", #selector(quit))
    }
    @objc private func nearby() { radar.open() }
    @objc private func toggle() { hidden.toggle(); refresh() }
    @objc private func leave() { hub.disconnect() }
    @objc private func received() { hub.showReceived() }
    @objc private func quit() { hub.link?.close(); NSApp.terminate(nil) }
    @objc private func forget(_ i: NSMenuItem) {
        let ps = hub.store.peers
        guard i.tag < ps.count else { return }
        hub.store.forget(ps[i.tag].id)
        if hub.phone?.id == ps[i.tag].id { hub.disconnect() }
    }
    @objc private func login() {
        do { if SMAppService.mainApp.status == .enabled { try SMAppService.mainApp.unregister() } else { try SMAppService.mainApp.register() } }
        catch { tell("Não deu para mudar", "Coloque o Cometa na pasta Aplicativos e tente de novo.") }
    }

    // MARK: Atualização

    /// Só quando a pessoa pede: nada consulta a internet sozinho.
    @objc private func checkNow() {
        Updater.check(version) { [weak self] r, reached in
            guard let self else { return }
            if let r { self.install(r) }
            else if !reached { self.tell("Não consegui verificar", "Veja a internet e tente de novo.") }
            else { self.tell("Nenhuma atualização encontrada", "Você está na versão \(self.version).") }
        }
    }
    private func install(_ u: Updater.Release) {
        if case .busy = hub.state { tell("Há um envio em andamento", "Atualize quando ele terminar."); return }
        Updater.install(u) { [weak self] e in self?.tell("Não deu para atualizar", e) }
    }

    private func tell(_ t: String, _ d: String) { perform(#selector(alert(_:)), with: [t, d], afterDelay: 0, inModes: [.common]) }
    @objc private func alert(_ w: [String]) {
        let a = NSAlert(); a.messageText = w[0]; a.informativeText = w[1]
        NSApp.activate(ignoringOtherApps: true); a.runModal()
    }
}
