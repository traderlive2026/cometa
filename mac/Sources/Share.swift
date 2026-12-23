import AppKit
import ImageIO

/// O que outro computador autorizado pode ver daqui: só a pasta Downloads, e nada fora dela.
enum Share {
    private static func isLink(_ u: URL) -> Bool { (try? u.resourceValues(forKeys: [.isSymbolicLinkKey]))?.isSymbolicLink ?? false }

    /// O caminho vem da rede: cada pedaço precisa ser um nome simples, e atalhos não são seguidos.
    static func resolve(_ root: URL, _ path: String) throws -> URL {
        var u = root
        for part in path.split(separator: "/", omittingEmptySubsequences: true) {
            if part.hasPrefix(".") || part.contains("\0") { throw WireError.invalid }
            u.appendPathComponent(String(part))
            if isLink(u) { throw WireError.invalid }
        }
        return u
    }

    static func answer(_ root: URL, _ op: Int, _ body: Data, send: ([Item]) -> Void) -> (Int, Data) {
        do {
            guard let q = try JSONSerialization.jsonObject(with: body) as? [String: Any] else { return (2, Data()) }
            switch op {
            case 1: return (0, try JSONSerialization.data(withJSONObject: list(root, q["p"] as? String ?? "", q["o"] as? Int ?? 0)))
            case 3: return (0, try thumb(resolve(root, q["p"] as? String ?? ""), q["z"] as? Int ?? 96))
            case 4: return (0, try JSONSerialization.data(withJSONObject: pull(root, q["i"] as? [[String: Any]] ?? [], send)))
            case 5: return (0, try JSONSerialization.data(withJSONObject: delete(root, q["p"] as? [String] ?? [])))
            case 6:
                try rename(root, q["p"] as? String ?? "", q["n"] as? String ?? "")
                return (0, Data("{}".utf8))
            default: return (2, Data())
            }
        } catch { return (2, Data()) }
    }

    /// Um item que existe dentro da pasta, nunca a própria pasta.
    private static func item(_ root: URL, _ path: String) throws -> URL {
        let u = try resolve(root, path)
        if u.path == root.path || !FileManager.default.fileExists(atPath: u.path) { throw WireError.invalid }
        return u
    }
    private static func delete(_ root: URL, _ paths: [String]) -> [String: Any] {
        var failed: [Int] = []
        for (n, p) in paths.enumerated() {
            do { try FileManager.default.trashItem(at: item(root, p), resultingItemURL: nil) } catch { failed.append(n) }
        }
        return ["f": failed]
    }
    private static func rename(_ root: URL, _ path: String, _ name: String) throws {
        let from = try item(root, path)
        if name.isEmpty || name.hasPrefix(".") || name.contains("/") || name.contains("\0") { throw WireError.invalid }
        try FileManager.default.moveItem(at: from, to: from.deletingLastPathComponent().appendingPathComponent(name))
    }

    private static func list(_ root: URL, _ path: String, _ from: Int) throws -> [String: Any] {
        let keys: [URLResourceKey] = [.isDirectoryKey, .isSymbolicLinkKey, .isPackageKey, .fileSizeKey, .contentModificationDateKey]
        let found = try FileManager.default.contentsOfDirectory(at: resolve(root, path), includingPropertiesForKeys: keys, options: [.skipsHiddenFiles])
        var all: [(name: String, dir: Bool, size: Int, time: Int)] = found.compactMap { u in
            guard let v = try? u.resourceValues(forKeys: Set(keys)), v.isSymbolicLink != true else { return nil }
            return (u.lastPathComponent, v.isDirectory == true, v.fileSize ?? 0, Int(v.contentModificationDate?.timeIntervalSince1970 ?? 0))
        }
        all.sort { $0.dir != $1.dir ? $0.dir : $0.name.localizedStandardCompare($1.name) == .orderedAscending }
        var e: [[String: Any]] = [], size = 0, i = max(0, from)
        // A resposta tem que caber em uma mensagem.
        while i < all.count && e.count < 300 && size < 150_000 {
            let f = all[i]
            var one: [String: Any] = ["n": f.name, "t": f.time]
            if f.dir { one["d"] = 1 } else { one["s"] = f.size }
            e.append(one); size += f.name.utf8.count + 60; i += 1
        }
        return ["e": e, "o": i < all.count ? i : -1]
    }

    private static func thumb(_ u: URL, _ z: Int) throws -> Data {
        let z = max(64, min(z, 512))
        guard let s = CGImageSourceCreateWithURL(u as CFURL, nil),
              let i = CGImageSourceCreateThumbnailAtIndex(s, 0, [kCGImageSourceCreateThumbnailFromImageAlways: true,
                  kCGImageSourceCreateThumbnailWithTransform: true, kCGImageSourceThumbnailMaxPixelSize: z * 3 / 2] as CFDictionary),
              let d = NSBitmapImageRep(cgImage: i).representation(using: .jpeg, properties: [.compressionFactor: 0.78]),
              d.count < 200_000 else { throw WireError.invalid }
        return d
    }

    /// Manda o que o outro puxou. Cada item volta com o número que ele deu.
    private static func pull(_ root: URL, _ wanted: [[String: Any]], _ send: ([Item]) -> Void) -> [String: Any] {
        var items: [Item] = [], missing: [Int] = [], empty: [Int] = []
        for w in wanted {
            let k = w["k"] as? Int ?? 0
            var isDir: ObjCBool = false
            guard let p = w["p"] as? String, let u = try? resolve(root, p), u.path != root.path,
                  FileManager.default.fileExists(atPath: u.path, isDirectory: &isDir) else { missing.append(k); continue }
            var found = expand([u])
            if isDir.boolValue {
                if found.isEmpty { empty.append(k) }
                // O nome vem como "pasta/dentro/arquivo"; quem pediu com número já sabe a pasta.
                if k > 0 { for i in found.indices { let n = found[i].name; found[i].name = String(n[n.index(after: n.firstIndex(of: "/") ?? n.startIndex)...]) } }
            }
            if k > 0 { for i in found.indices { found[i].name = tagged("\(k)", found[i].name) } }
            items += found
        }
        if !items.isEmpty { send(items) }
        return ["f": missing, "v": empty]
    }
}
