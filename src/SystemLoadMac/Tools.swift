import AppKit
import SwiftUI

enum MacTool: String, Identifiable {
    case activityMonitor = "Activity Monitor"
    case diskUtility = "Disk Utility"
    case systemInformation = "System Information"
    case networkSettings = "Network Settings"
    case batterySettings = "Battery Settings"

    var id: Self { self }

    private var url: URL {
        switch self {
        case .activityMonitor, .diskUtility, .systemInformation:
            URL(fileURLWithPath: "/System/Applications/Utilities/\(rawValue).app")
        case .networkSettings:
            URL(string: "x-apple.systempreferences:com.apple.Network-Settings.extension")!
        case .batterySettings:
            URL(string: "x-apple.systempreferences:com.apple.Battery-Settings.extension")!
        }
    }

    @MainActor func open() {
        guard !NSWorkspace.shared.open(url) else { return }
        let alert = NSAlert()
        alert.messageText = "Couldn’t open \(rawValue)"
        alert.runModal()
    }
}

struct ToolMenu: View {
    let tools: [MacTool]
    let section: String

    var body: some View {
        Menu {
            ForEach(tools) { tool in
                Button(tool.rawValue) { tool.open() }
            }
        } label: {
            Image(systemName: "ellipsis.circle")
                .font(.subheadline)
                .foregroundStyle(.secondary)
        }
        .menuStyle(.borderlessButton)
        .menuIndicator(.hidden)
        .fixedSize()
        .accessibilityLabel("Tools for \(section)")
        .help("Tools for \(section)")
    }
}
