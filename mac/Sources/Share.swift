import AppKit
import ImageIO

/// O que outro computador autorizado pode ver daqui: as pastas pessoais, sem as ocultas nem a do sistema.
enum Share {
    private static func isLink(_ u: URL) -> Bool { (try? u.resourceValues(forKeys: [.isSymbolicLinkKey]))?.isSymbolicLink ?? false }

    /// O caminho vem da rede: cada pedaço precisa ser um nome simples, e atalhos não são seguidos.
    static func resolve(_ root: URL, _ path: String) throws -> URL {
        var u = root
        for (n, part) in path.split(separator: "/", omittingEmptySubsequences: true).enumerated() {
            if n == 0 && ["library", "appdata"].contains(part.lowercased()) { throw WireError.invalid }
            if part.hasPrefix(".") || part.contains("\0") { throw WireError.invalid }
            u.appendPathComponent(String(part))
            if isLink(u) || (try? u.resourceValues(forKeys: [.isHiddenKey]))?.isHidden == true { throw WireError.invalid }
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
            case 7: return (0, try JSONSerialization.data(withJSONObject: search(root, q["q"] as? String ?? "", q["m"] != nil)))
            default: return (2, Data())
            }
        } catch { return (2, Data()) }
    }

    private static let main: Set<String> = ["desktop", "documents", "downloads", "pictures", "music", "videos", "movies"]
    private static let media: Set<String> = ["jpg", "jpeg", "png", "webp", "heic", "heif", "gif", "mp4", "mov", "mkv", "webm", "avi", "3gp"]
    /// Procura em todas as pastas pessoais, pelo nome; [onlyMedia]: só fotos e vídeos. Para em 4 segundos.
    private static func search(_ root: URL, _ text: String, _ onlyMedia: Bool) -> [String: Any] {
        let keys: [URLResourceKey] = [.isDirectoryKey, .isSymbolicLinkKey, .isPackageKey, .fileSizeKey, .contentModificationDateKey]
        let words = text.split(separator: " ").map(String.init), start = Date()
        var next = [""], at = 0, found: [(name: String, path: String, dir: Bool, size: Int, time: Int)] = []
        while at < next.count && found.count < 3000 && Date().timeIntervalSince(start) < 4 {
            let rel = next[at]; at += 1
            guard let dir = try? resolve(root, rel), let inside = try? FileManager.default.contentsOfDirectory(at: dir, includingPropertiesForKeys: keys, options: [.skipsHiddenFiles]) else { continue }
            for u in inside {
                let name = u.lastPathComponent
                guard let v = try? u.resourceValues(forKeys: Set(keys)), v.isSymbolicLink != true else { continue }
                if rel.isEmpty && ["library", "appdata"].contains(name.lowercased()) { continue }
                let path = rel.isEmpty ? name : rel + "/" + name, isDir = v.isDirectory == true
                if isDir && v.isPackage != true && name != "node_modules" { next.append(path) }
                let match = onlyMedia ? !isDir && media.contains(u.pathExtension.lowercased())
                    : words.allSatisfy { name.range(of: $0, options: [.caseInsensitive, .diacriticInsensitive]) != nil }
                if match { found.append((name, path, isDir, v.fileSize ?? 0, Int(v.contentModificationDate?.timeIntervalSince1970 ?? 0))) }
            }
        }
        found.sort { $0.time > $1.time }
        var e: [[String: Any]] = [], size = 0
        for f in found {
            if e.count >= 300 || size >= 150_000 { break }
            var one: [String: Any] = ["n": f.name, "p": f.path, "t": f.time]
            if f.dir { one["d"] = 1 } else { one["s"] = f.size }
            e.append(one); size += f.name.utf8.count + f.path.utf8.count + 60
        }
        return ["e": e, "o": -1]
    }

    /// Um item que existe dentro da pasta, nunca a própria pasta.
    private static func item(_ root: URL, _ path: String) throws -> URL {
        let u = try resolve(root, path)
        var isDir: ObjCBool = false
        if u.path == root.path || !FileManager.default.fileExists(atPath: u.path, isDirectory: &isDir) { throw WireError.invalid }
        // As pastas principais não se apagam nem se renomeiam.
        if isDir.boolValue && u.deletingLastPathComponent().path == root.path && main.contains(u.lastPathComponent.lowercased()) { throw WireError.invalid }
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
            if path.isEmpty && ["library", "appdata"].contains(u.lastPathComponent.lowercased()) { return nil }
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
