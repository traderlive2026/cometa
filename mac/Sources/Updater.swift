import AppKit
import CryptoKit

/// Atualização pelo GitHub Releases. Só instala pacotes assinados com a chave deste app.
enum Updater {
    struct Release { var version: String; var zip: URL; var sig: URL }
    private static func info(_ k: String) -> String { Bundle.main.infoDictionary?[k] as? String ?? "" }

    static func newer(_ a: String, _ b: String) -> Bool { a.compare(b, options: .numeric) == .orderedDescending }

    static func check(_ current: String, _ done: @escaping (_ new: Release?, _ reached: Bool) -> Void) {
        let repo = info("CometaRepo")
        let base = "https://github.com/\(repo)/releases"
        guard !repo.isEmpty, let u = URL(string: base + "/latest") else { done(nil, false); return }
        // A página comum do GitHub redireciona para a versão mais nova. A API tem limite de 60 consultas
        // por hora por internet, e muita gente divide o mesmo endereço.
        var q = URLRequest(url: u, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 15)
        q.httpMethod = "HEAD"
        URLSession.shared.dataTask(with: q) { _, a, _ in
            var r: Release?, reached = false
            if let last = a?.url?.lastPathComponent, last.range(of: "^v[0-9]+(\\.[0-9]+){1,2}$", options: .regularExpression) != nil {
                reached = true
                let v = String(last.dropFirst())
                if newer(v, current), let z = URL(string: "\(base)/download/v\(v)/Cometa-\(v)-mac.zip"), let s = URL(string: z.absoluteString + ".sig") {
                    r = Release(version: v, zip: z, sig: s)
                }
            }
            DispatchQueue.main.async { [r, reached] in done(r, reached) }
        }.resume()
    }

    private struct Fail: Error { var why: String }
    private static func run(_ path: String, _ args: [String]) throws {
        let p = Process(); p.executableURL = URL(fileURLWithPath: path); p.arguments = args
        try p.run(); p.waitUntilExit()
        if p.terminationStatus != 0 { throw Fail(why: "O pacote baixado está com problema.") }
    }
    private static var old: URL { Bundle.main.bundleURL.deletingLastPathComponent().appendingPathComponent(".Cometa-antigo.app") }
    static func clean() { try? FileManager.default.removeItem(at: old) }

    static func install(_ r: Release, _ fail: @escaping (String) -> Void) {
        DispatchQueue.global(qos: .userInitiated).async {
            let fm = FileManager.default, me = Bundle.main.bundleURL
            let tmp = fm.temporaryDirectory.appendingPathComponent("cometa-" + UUID().uuidString)
            do {
                defer { try? fm.removeItem(at: tmp) }
                guard fm.isWritableFile(atPath: me.deletingLastPathComponent().path), !me.path.contains("/AppTranslocation/") else {
                    throw Fail(why: "Coloque o Cometa na pasta Aplicativos e tente de novo.")
                }
                guard let zip = try? Data(contentsOf: r.zip), let sig = try? Data(contentsOf: r.sig) else { throw Fail(why: "Não consegui baixar. O pacote do Mac desta versão pode ainda não estar publicado, ou a internet falhou.") }
                guard let raw = Data(base64Encoded: info("CometaChave")), let key = try? Curve25519.Signing.PublicKey(rawRepresentation: raw),
                      key.isValidSignature(sig, for: zip) else { throw Fail(why: "A assinatura do pacote não confere. Nada foi instalado.") }
                try fm.createDirectory(at: tmp, withIntermediateDirectories: true)
                let file = tmp.appendingPathComponent("p.zip"); try zip.write(to: file)
                try run("/usr/bin/ditto", ["-xk", file.path, tmp.path])
                let new = tmp.appendingPathComponent("Cometa.app")
                // Um pacote antigo, mesmo assinado, não pode substituir um mais novo.
                guard let b = Bundle(url: new), b.bundleIdentifier == Bundle.main.bundleIdentifier,
                      b.infoDictionary?["CFBundleShortVersionString"] as? String == r.version else { throw Fail(why: "O pacote baixado está com problema.") }
                try run("/usr/bin/codesign", ["--verify", "--deep", new.path])
                try? fm.removeItem(at: old)
                try fm.moveItem(at: me, to: old)
                do { try fm.moveItem(at: new, to: me) } catch { try? fm.moveItem(at: old, to: me); throw error }
                // Reabre assim que este processo sair.
                let p = Process(); p.executableURL = URL(fileURLWithPath: "/bin/sh")
                p.arguments = ["-c", "while kill -0 \"$1\" 2>/dev/null; do sleep 0.2; done; open \"$2\"", "sh", "\(ProcessInfo.processInfo.processIdentifier)", me.path]
                try p.run()
                DispatchQueue.main.async { NSApp.terminate(nil) }
            } catch {
                let m = (error as? Fail)?.why ?? "Tente de novo mais tarde."
                DispatchQueue.main.async { fail(m) }
            }
        }
    }
}
