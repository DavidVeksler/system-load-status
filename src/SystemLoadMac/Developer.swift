import Darwin
import Foundation

struct Listener: Identifiable, Codable, Sendable {
    let pid: Int32
    let name: String
    let endpoint: String
    let folder: String?
    let developer: Bool

    var id: String { "\(pid):\(endpoint)" }

    var localURL: URL? {
        guard let separator = endpoint.lastIndex(of: ":"),
              let port = UInt16(endpoint[endpoint.index(after: separator)...]) else { return nil }
        let host = endpoint[..<separator]
        let localHost: String
        switch host {
        case "127.0.0.1": localHost = "127.0.0.1"
        case "[::1]", "[::]": localHost = "[::1]"
        case "*", "0.0.0.0": localHost = "localhost"
        default: return nil
        }
        let scheme = [443, 5001, 8443, 44300].contains(port) ? "https" : "http"
        return URL(string: "\(scheme)://\(localHost):\(port)")
    }
}

struct Checkout: Identifiable, Sendable {
    let path: String
    let repository: String
    let branch: String
    let commit: String
    let primary: Bool
    var lastCommit: Date?
    var status = "Unavailable"
    var divergence = ""
    var id: String { path }
    var location = ""
    var canOpen = false
    var displayName: String { primary ? repository : "\(repository) · \(location)" }

    var finderURL: URL? {
        canOpen ? URL(fileURLWithPath: path, isDirectory: true) : nil
    }
}

enum Developer {
    static let projectRoot = FileManager.default.homeDirectoryForCurrentUser.appending(path: "Projects")

    static func listeners() -> [Listener]? {
        guard let result = run("/usr/sbin/lsof", ["-nP", "-iTCP", "-sTCP:LISTEN", "-Fpcn"]),
              result.status == 0 || (result.status == 1 && result.output.isEmpty) else { return nil }
        let hosts: Set<String> = [
            "node", "bun", "deno", "dotnet", "python", "python3", "uv", "uvicorn", "java",
            "ruby", "php", "go", "nginx", "httpd", "caddy", "docker", "postgres", "mysqld", "redis-server"
        ]
        let ports: Set<UInt16> = [3000, 3001, 4200, 5000, 5001, 5173, 5174, 5432, 8000, 8080, 8443]
        var pid: Int32?
        var name = ""
        var folder: String?
        var rows: [String: Listener] = [:]
        for line in result.output.split(separator: "\n") {
            let value = String(line.dropFirst())
            switch line.first {
            case "p":
                pid = Int32(value)
                name = ""
                folder = pid.flatMap(workingFolder)
            case "c":
                name = value
            case "n":
                guard let pid, let port = value.split(separator: ":").last.flatMap({ UInt16($0) }) else { continue }
                let isProject = folder?.hasPrefix(projectRoot.path + "/") == true
                let developer = isProject || hosts.contains(name.lowercased()) || ports.contains(port)
                let row = Listener(pid: pid, name: name, endpoint: value, folder: folder, developer: developer)
                rows[row.id] = row
            default: break
            }
        }
        return rows.values.sorted { ($0.name.lowercased(), $0.endpoint, $0.pid) < ($1.name.lowercased(), $1.endpoint, $1.pid) }
    }

    static func checkouts(root: URL = projectRoot) -> [Checkout]? {
        guard let folders = try? FileManager.default.contentsOfDirectory(
            at: root, includingPropertiesForKeys: nil, options: .skipsHiddenFiles
        ) else { return nil }
        var rows: [Checkout] = []
        var seen: Set<String> = []
        let projectFolders = folders.sorted { $0.path < $1.path }
        for folder in projectFolders {
            guard !Task.isCancelled else { return nil }
            var isDirectory: ObjCBool = false
            guard FileManager.default.fileExists(atPath: folder.appending(path: ".git").path, isDirectory: &isDirectory),
                  isDirectory.boolValue,
                  let list = git(folder.path, ["worktree", "list", "--porcelain", "-z"]) else { continue }
            let entries = list.components(separatedBy: "\0\0").filter { !$0.isEmpty }
            let primaryPath = entries.first?.split(separator: "\0").first?.dropFirst("worktree ".count)
            let repository = primaryPath.map { URL(fileURLWithPath: String($0)).lastPathComponent }
                ?? folder.lastPathComponent
            for (index, entry) in entries.enumerated() {
                guard !Task.isCancelled else { return nil }
                let fields = entry.split(separator: "\0")
                guard let location = fields.first, location.hasPrefix("worktree ") else { continue }
                let path = String(location.dropFirst("worktree ".count))
                let url = URL(fileURLWithPath: path, isDirectory: true)
                guard seen.insert(url.resolvingSymlinksInPath().path).inserted else { continue }
                let branch = fields.first { $0.hasPrefix("branch refs/heads/") }?.dropFirst("branch refs/heads/".count)
                let commit = fields.first { $0.hasPrefix("HEAD ") }?.dropFirst(5)
                var row = Checkout(path: path, repository: repository,
                                   branch: branch.map(String.init) ?? "Detached",
                                   commit: commit.map { String($0.prefix(8)) } ?? "", primary: index == 0)
                if row.primary, let commit, commit.contains(where: { $0 != "0" }),
                   let output = git(path, ["log", "-1", "--format=%ct", String(commit), "--"]),
                   let seconds = Int64(output.trimmingCharacters(in: .whitespacesAndNewlines)) {
                    row.lastCommit = Date(timeIntervalSince1970: TimeInterval(seconds))
                }
                if fields.contains(where: { $0 == "prunable" || $0.hasPrefix("prunable ") }) {
                    row.status = "Prunable"
                } else if let status = git(path, ["status", "--porcelain=v2", "--branch", "-z",
                                                  "--no-renames", "--untracked-files=normal", "--ignore-submodules=all"]) {
                    row.canOpen = true
                    let entries = status.split(separator: "\0")
                    let changed = entries.count { !$0.hasPrefix("# ") }
                    row.status = changed == 0 ? "Clean" : "\(changed) changed"
                    if let counts = entries.first(where: { $0.hasPrefix("# branch.ab ") }) {
                        row.divergence = counts.dropFirst("# branch.ab ".count)
                            .replacingOccurrences(of: "+", with: "↑").replacingOccurrences(of: "-", with: "↓")
                    }
                }
                if row.status == "Unavailable", !FileManager.default.fileExists(atPath: path) {
                    row.status = "Missing"
                }
                if fields.contains(where: { $0 == "locked" || $0.hasPrefix("locked ") }) {
                    row.status += " · Locked"
                }
                rows.append(row)
            }
        }
        identifyLocations(in: &rows)
        return rows.sorted { ($0.status == "Clean" ? 1 : 0, $0.repository, $0.path) <
            ($1.status == "Clean" ? 1 : 0, $1.repository, $1.path) }
    }

    private static func identifyLocations(in rows: inout [Checkout]) {
        let parts = rows.map { $0.path.split(separator: "/") }
        let worktreeIndices = rows.indices.filter { !rows[$0].primary }
        let groups = Dictionary(grouping: worktreeIndices) {
            [rows[$0].repository, String(parts[$0].last ?? "")]
        }
        for indices in groups.values {
            for index in indices {
                let path = parts[index]
                let length = (1...max(1, path.count)).first { length in
                    !indices.contains { peer in
                        peer != index && parts[peer].suffix(length).elementsEqual(path.suffix(length))
                    }
                }
                rows[index].location = length.map { path.suffix($0).joined(separator: "/") } ?? rows[index].path
            }
        }
    }

    private static func git(_ folder: String, _ args: [String]) -> String? {
        guard let result = run("/usr/bin/git",
                               ["--no-optional-locks", "-c", "core.fsmonitor=false", "-C", folder] + args),
              result.status == 0 else { return nil }
        return result.output
    }

    private static func workingFolder(_ pid: Int32) -> String? {
        var info = proc_vnodepathinfo()
        let size = Int32(MemoryLayout<proc_vnodepathinfo>.size)
        guard proc_pidinfo(pid, PROC_PIDVNODEPATHINFO, 0, &info, size) == size else { return nil }
        return withUnsafeBytes(of: &info.pvi_cdir.vip_path) {
            let path = String(decoding: $0.prefix { $0 != 0 }, as: UTF8.self)
            return path.isEmpty ? nil : path
        }
    }

    private static func run(_ executable: String, _ arguments: [String]) -> (output: String, status: Int32)? {
        let process = Process()
        let pipe = Pipe()
        process.executableURL = URL(fileURLWithPath: executable)
        process.arguments = arguments
        process.standardOutput = pipe
        process.standardError = FileHandle.nullDevice
        do {
            try process.run()
            let data = pipe.fileHandleForReading.readDataToEndOfFile()
            process.waitUntilExit()
            return (String(decoding: data, as: UTF8.self), process.terminationStatus)
        } catch {
            return nil
        }
    }
}
