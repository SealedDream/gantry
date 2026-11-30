import Foundation
import BastionCore

/// While Bastion's own SSH agent runs, a new Local Shell tab gets its socket in `SSH_AUTH_SOCK`, so
/// `ssh`, `git` and friends in that shell sign with the keys added in View › SSH Agent. The core PTY
/// spawner takes no environment, so the shell starts as `/usr/bin/env SSH_AUTH_SOCK=… <shell> -l`
/// (the same approach as Tauri, #216). `BASTION_SSH_AUTH_SOCK` carries the same path, because a shell
/// profile may export its own agent over ours.
enum LocalShellAgent {
    static let envProgram = "/usr/bin/env"
    static let fallbackShell = "/bin/zsh"

    /// The program and arguments for a local login shell, or nil to use the core's plain login shell.
    /// `chosen` is Settings › Terminal › New tab opens (a path from /etc/shells; nil = the login shell).
    static func launch(socket: String?, shell: String?, chosen: String? = nil) -> (program: String, args: [String])? {
        let picked = chosen.flatMap { NewTabShell.isUsable($0) ? $0 : nil }
        guard let socket, !socket.isEmpty else { return picked.map { ($0, ["-l"]) } }
        let login = picked ?? shell.flatMap { $0.hasPrefix("/") ? $0 : nil } ?? fallbackShell
        return (envProgram, ["SSH_AUTH_SOCK=\(socket)", "BASTION_SSH_AUTH_SOCK=\(socket)", login, "-l"])
    }

    /// The program and arguments to start, read on the main actor (the agent status lives there).
    @MainActor
    static func plan() -> (program: String, args: [String])? {
        let status = AgentKeysModel.shared.status
        return launch(socket: status.running ? status.socket : nil, shell: ProcessInfo.processInfo.environment["SHELL"],
                      chosen: NewTabShell.chosen)
    }

    /// A Local Shell terminal for `plan`: wrapped with the agent socket while the agent runs. Any thread.
    static func terminal(_ plan: (program: String, args: [String])?, cols: UInt16, rows: UInt16) throws -> Terminal {
        guard let (program, args) = plan else { return try Terminal.localShell(cols: cols, rows: rows) }
        return try Terminal.localProgram(program: program, args: args, cols: cols, rows: rows)
    }
}

/// Settings › Terminal › New tab opens, the Mac side of Windows' `terminal.new-tab` (the core's choices are Windows
/// shells, so the Mac keeps its own preference). "" is the login shell; otherwise a path listed in /etc/shells.
enum NewTabShell {
    static let key = "terminal.new-tab-shell"

    /// The chosen shell path, or nil for the login shell.
    static var chosen: String? {
        let v = UserDefaults.standard.string(forKey: key) ?? ""
        return v.isEmpty ? nil : v
    }

    /// The shells /etc/shells lists that exist and run, in file order, without duplicates.
    static func available(from text: String? = try? String(contentsOfFile: "/etc/shells", encoding: .utf8)) -> [String] {
        var seen = Set<String>()
        return (text ?? "").split(whereSeparator: \.isNewline)
            .map { $0.trimmingCharacters(in: .whitespaces) }
            .filter { $0.hasPrefix("/") && seen.insert($0).inserted && isUsable($0) }
    }

    static func isUsable(_ path: String) -> Bool {
        path.hasPrefix("/") && FileManager.default.isExecutableFile(atPath: path)
    }

    /// "zsh (/bin/zsh)" style label.
    static func label(_ path: String) -> String { "\((path as NSString).lastPathComponent) (\(path))" }
}
