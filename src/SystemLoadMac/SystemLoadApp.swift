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

private enum Appearance: String, CaseIterable {
    case system = "System"
    case light = "Light"
    case dark = "Dark"

    var scheme: ColorScheme? {
        switch self {
        case .system: nil
        case .light: .light
        case .dark: .dark
        }
    }
}

struct SystemLoadApp: App {
    @AppStorage("appearance") private var appearance = Appearance.system
    @State private var monitor = Monitor()
    @AppStorage("keepOnTop") private var keepOnTop = false

    private var appearancePicker: some View {
        Picker("Appearance", selection: $appearance) {
            ForEach(Appearance.allCases, id: \.self) { option in
                Text(option.rawValue).tag(option)
            }
        }
        .pickerStyle(.inline)
    }

    private var statusItem: some ToolbarContent {
        ToolbarItem(placement: .primaryAction) {
            if let sample = monitor.latest {
                HStack(spacing: 16) {
                    Label("Thermal state: \(sample.thermalState)", systemImage: "thermometer.medium")
                        .labelStyle(.titleAndIcon)
                        .foregroundStyle(thermalColor(sample.thermalState))
                    Text("Updated \(sample.date, format: .dateTime.hour().minute().second())")
                        .monospacedDigit()
                        .foregroundStyle(.secondary)
                }
                .font(.subheadline)
                .padding(.horizontal, 12)
                .fixedSize()
            }
        }
    }

    var body: some Scene {
        Window("System Load", id: "dashboard") {
            Dashboard(monitor: monitor)
                .toolbar {
                    if #available(macOS 26, *) {
                        statusItem.sharedBackgroundVisibility(.hidden)
                    } else {
                        statusItem
                    }
                    ToolbarItemGroup(placement: .primaryAction) {
                        Menu("Appearance", systemImage: "circle.lefthalf.filled") {
                            appearancePicker
                        }
                        .help("Appearance: \(appearance.rawValue)")
                        Toggle("Keep on Top", systemImage: "pin", isOn: $keepOnTop)
                            .help("Keep on Top")
                    }
                }
                .preferredColorScheme(appearance.scheme)
                .background(WindowLevel(pinned: keepOnTop))
                .task { await monitor.poll() }
        }
        .defaultSize(width: 1080, height: 740)
        .windowToolbarStyle(.unified)
        .commands {
            CommandGroup(after: .toolbar) {
                Menu("Appearance") { appearancePicker }
            }
            CommandGroup(after: .windowArrangement) {
                Toggle("Keep on Top", isOn: $keepOnTop)
            }
        }
    }
}

private func thermalColor(_ state: String) -> Color {
    switch state {
    case "Critical": .red
    case "Serious": .orange
    default: .secondary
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
