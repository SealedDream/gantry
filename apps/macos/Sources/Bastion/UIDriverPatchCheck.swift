#if BASTION_TEST_HOOKS
import AppKit

/// `patch-check` (V13-SPEED-FIX-MAC-2): the outline's in-place patch must show exactly what a full
/// rebuild shows: the same rows at the same levels with the same names. A sequence of library edits
/// (add, favourite, rename, delete; through `mutate` and through `patch`, as the UI makes them) and
/// filter changes, with and without a filter on, checked after every step. Favourites mirror rows are
/// part of the rows compared. Leaves the library as found.
extension Driver {
    func patchCheck() async {
        guard let c = outline?.coordinator else { return write("FAIL patch-check: no outline") }
        let model = commands.model
        var fails: [String] = []
        var folderId = "", connId = ""

        func snapshot() -> [String] {
            guard let outline else { return [] }
            return (0..<outline.numberOfRows).map { r in
                let node = outline.item(atRow: r) as? OutlineNode
                return "\(outline.level(forRow: r)):\(node?.rowId ?? "?"):\(node.map(name(of:)) ?? "?")"
            }
        }
        func check(_ step: String) async {
            await settle(0.4)
            let patched = snapshot()
            StallWatch.shared.pause()
            c.reload()
            let rebuilt = snapshot()
            StallWatch.shared.resume()
            if patched != rebuilt {
                let diff = zip(patched, rebuilt).first { $0 != $1 }.map { "\($0.0) vs \($0.1)" } ?? "\(patched.count) vs \(rebuilt.count) rows"
                fails.append("\(step): \(diff)")
            }
        }
        func filter(_ text: String) async {
            c.filter = text
            c.reload(diff: true)
            NotificationCenter.default.post(name: .driverLibrarySearch, object: text)
            await check("filter '\(text)'")
        }

        model.mutate { lib in
            folderId = try lib.addFolder(parent: nil, name: "PatchCheck")
            connId = try lib.addConnection(parent: folderId, name: "pc-web-01", protocol: "ssh", host: "10.9.9.1", port: nil, username: nil)
        }
        await check("add")
        model.mutate { try $0.setFavorite(id: connId, favorite: true) }
        await check("favourite")
        await filter("pc-")
        model.mutate { try $0.rename(id: connId, name: "pc-web-02") }
        await check("rename under filter")
        await filter("web-02")
        await filter("")
        model.patch { try $0.rename(id: folderId, name: "PatchCheck2"); return [folderId] }
        await check("rename folder (patch)")
        model.mutate { try $0.setFavorite(id: connId, favorite: false) }
        await check("unfavourite")
        await filter("pc")
        model.patch { try $0.remove(id: connId); return [connId] }
        await check("delete connection under filter (patch)")
        await filter("")
        model.mutate { try $0.remove(id: folderId) }
        await check("delete folder")
        write(fails.isEmpty ? "PATCH-CHECK ok" : "FAIL PATCH-CHECK: " + fails.joined(separator: "; "))
    }
}
#endif
