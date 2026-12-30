import AppKit
import SwiftUI

@main
enum SystemLoadMain {
    static func main() {
        let args = Array(CommandLine.arguments.dropFirst())
        if args.first == "--dump" {
            guard args.count == 2 else {
                FileHandle.standardError.write(Data("Usage: System Load --dump <file>\n".utf8))
                exit(64)
            }
            Task {
                do {
                    let sampler = Sampler()
                    _ = await sampler.read()
                    try await Task.sleep(for: .seconds(1))
                    let sample = await sampler.read()
                    let encoder = JSONEncoder()
                    encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
                    encoder.dateEncodingStrategy = .iso8601
                    try encoder.encode(sample).write(to: URL(fileURLWithPath: args[1]), options: .atomic)
                    exit(0)
                } catch {
                    FileHandle.standardError.write(Data("\(error.localizedDescription)\n".utf8))
                    exit(1)
                }
            }
            dispatchMain()
        }
        SystemLoadApp.main()
    }
}

struct SystemLoadApp: App {
    @State private var monitor = Monitor()
    @AppStorage("keepOnTop") private var keepOnTop = false

    var body: some Scene {
        Window("System Load", id: "dashboard") {
            Dashboard(monitor: monitor)
                .background(WindowLevel(pinned: keepOnTop))
                .task { await monitor.poll() }
        }
        .defaultSize(width: 1080, height: 740)
        .windowToolbarStyle(.unifiedCompact)
        .commands {
            CommandGroup(after: .windowArrangement) {
                Toggle("Keep on Top", isOn: $keepOnTop)
            }
        }
    }
}

private struct WindowLevel: NSViewRepresentable {
    let pinned: Bool

    final class View: NSView {
        var pinned = false
        override func viewDidMoveToWindow() { updateLevel() }
        func updateLevel() { window?.level = pinned ? .floating : .normal }
    }

    func makeNSView(context: Context) -> View { View() }
    func updateNSView(_ view: View, context: Context) {
        view.pinned = pinned
        view.updateLevel()
    }
}

@MainActor @Observable
final class Monitor {
    struct Point: Identifiable {
        let date: Date
        let value: Double?
        var id: Date { date }
    }

    private let sampler = Sampler()
    private(set) var latest: Sample?
    private(set) var cpuHistory: [Point] = []
    private(set) var gpuHistory: [Point] = []

    func poll() async {
        while !Task.isCancelled {
            let sample = await sampler.read()
            latest = sample
            let cutoff = sample.date.addingTimeInterval(-300)
            cpuHistory.removeAll { $0.date < cutoff }
            gpuHistory.removeAll { $0.date < cutoff }
            cpuHistory.append(Point(date: sample.date, value: sample.cpu))
            gpuHistory.append(Point(date: sample.date, value: sample.gpu.map { $0 / 100 }))
            do {
                try await Task.sleep(for: .seconds(2))
            } catch {
                return
            }
        }
    }
}
