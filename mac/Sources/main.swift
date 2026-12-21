import AppKit

MainActor.assumeIsolated {
    let app = NSApplication.shared
    let delegate = AppDelegate()
    app.delegate = delegate
    app.setActivationPolicy(.accessory)   // só o ícone na barra de menus, sem janela nem Dock
    withExtendedLifetime(delegate) { app.run() }
}
