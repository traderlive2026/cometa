import AppKit
import ServiceManagement

final class AppDelegate: NSObject, NSApplicationDelegate, NSMenuDelegate {
    private let hub = Hub()
    private var item: NSStatusItem!
    private lazy var panel = PhonePanel(hub)
    private var hidden = false
    private var asking: (Pairing, NSAlert)?
    private var update: Updater.Release?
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
        hub.start()
        NSApp.servicesProvider = self
        NSUpdateDynamicServices()
        if !UserDefaults.standard.bool(forKey: "jaAbriu") {
            UserDefaults.standard.set(true, forKey: "jaAbriu")
            tell("O Cometa está na barra de menus", "Abra o Cometa no celular, na mesma rede Wi-Fi, e toque neste Mac.\n\nQuando os dois estiverem conectados, o celular aparece no canto da tela: é só soltar os arquivos em cima dele.")
        }
        Updater.clean()
        check(quiet: true)
        // Uma consulta por dia; o sistema escolhe a melhor hora e junta com outras tarefas.
        let t = Timer(timeInterval: 24 * 3600, target: self, selector: #selector(daily), userInfo: nil, repeats: true)
        t.tolerance = 3 * 3600; RunLoop.main.add(t, forMode: .common)
    }

    private func refresh() {
        panel.phone.needsDisplay = true
        if hub.link != nil && !hidden { if !panel.isVisible { panel.place(); panel.orderFrontRegardless() } }
        else if panel.isVisible { panel.orderOut(nil) }
        if hub.link == nil { hidden = false }
        item.button?.appearsDisabled = hub.link == nil
    }

    // MARK: Autorizar

    @objc private func ask(_ p: Pairing) {
        guard asking == nil else { p.answer(false); return }
        let a = NSAlert()
        a.messageText = "Autorizar \(p.peer.name)?"
        a.informativeText = "Confira se o celular mostra este mesmo número:\n\n\(p.code.prefix(3)) \(p.code.suffix(3))\n\nDepois disso ele conecta e envia sem perguntar."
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
        if let u = update { add("Atualizar para a versão \(u.version)", #selector(install)); m.addItem(.separator()) }
        if let p = hub.phone {
            add("Conectado: \(p.name)", nil)
            add(hidden ? "Mostrar o celular na tela" : "Esconder o celular da tela", #selector(toggle))
            add("Desconectar", #selector(leave))
        } else { add("Nenhum celular conectado", nil) }
        add("Mostrar recebidos", #selector(received)); m.addItem(.separator())
        let ps = hub.store.peers
        if !ps.isEmpty {
            let sub = NSMenu(); for (i, p) in ps.enumerated() { add("Esquecer \(p.name)", #selector(forget(_:)), to: sub, tag: i) }
            let i = NSMenuItem(title: "Celulares autorizados", action: nil, keyEquivalent: ""); i.submenu = sub; m.addItem(i)
        }
        add("Abrir quando ligar o Mac", #selector(login), on: SMAppService.mainApp.status == .enabled)
        add("Procurar atualização", #selector(checkNow)); m.addItem(.separator())
        add("Cometa \(version)", nil); add("Sair", #selector(quit))
    }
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

    @objc private func checkNow() { check(quiet: false) }
    @objc private func daily() { check(quiet: true) }
    private func check(quiet: Bool) {
        Updater.check(version) { [weak self] r, reached in
            guard let self else { return }
            if let r { self.update = r; if !quiet { self.install() } }
            else if !quiet && !reached { self.tell("Não consegui verificar", "Veja a internet e tente de novo em alguns minutos.") }
            else if !quiet { self.tell("Nenhuma atualização encontrada", "Você está na versão \(self.version).") }
        }
    }
    @objc private func install() {
        guard let u = update else { return }
        if case .busy = hub.state { tell("Há um envio em andamento", "Atualize quando ele terminar."); return }
        Updater.install(u) { [weak self] e in self?.tell("Não deu para atualizar", e) }
    }

    private func tell(_ t: String, _ d: String) { perform(#selector(alert(_:)), with: [t, d], afterDelay: 0, inModes: [.common]) }
    @objc private func alert(_ w: [String]) {
        let a = NSAlert(); a.messageText = w[0]; a.informativeText = w[1]
        NSApp.activate(ignoringOtherApps: true); a.runModal()
    }
}
