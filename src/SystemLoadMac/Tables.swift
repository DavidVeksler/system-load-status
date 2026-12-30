import AppKit
import SwiftUI

struct AgentTable: View {
    let rows: [AgentReading]
    @State private var sort = [KeyPathComparator(\AgentReading.cpuOrder, order: .reverse)]

    var body: some View {
        Table(rows.sorted(using: sort), sortOrder: $sort) {
            TableColumn("Agent", value: \.name)
            TableColumn("Root PID", value: \.pid) { Text(String($0.pid)).monospacedDigit() }
                .width(min: 66, ideal: 90)
            TableColumn("Processes", value: \.count) { Text(String($0.count)).monospacedDigit() }
                .width(min: 74, ideal: 100)
            TableColumn("CPU", value: \.cpuOrder) { Text(percent($0.cpu)).monospacedDigit() }
                .width(min: 65, ideal: 105)
            TableColumn("Resident Memory", value: \.residentMemory) { Text(bytes($0.residentMemory)).monospacedDigit() }
                .width(min: 120, ideal: 155)
        }
        .overlay {
            if rows.isEmpty {
                ContentUnavailableView("No agents detected", systemImage: "chevron.left.forwardslash.chevron.right")
            }
        }
        .tableFooter("CPU is relative to one core. Resident memory can include shared pages.")
    }
}

struct ProcessTable: View {
    let rows: [ProcessReading]
    @State private var sort = [KeyPathComparator(\ProcessReading.cpuOrder, order: .reverse)]
    @State private var search = ""

    var body: some View {
        VStack(spacing: 0) {
            HStack {
                Image(systemName: "magnifyingglass").foregroundStyle(.secondary)
                TextField("Filter by name or PID", text: $search).textFieldStyle(.plain)
            }
            .padding(9)
            Divider()
            Table(filtered.sorted(using: sort), sortOrder: $sort) {
                TableColumn("Process", value: \.name)
                TableColumn("PID", value: \.id) { Text(String($0.id)).monospacedDigit() }
                    .width(min: 64, ideal: 85)
                TableColumn("Agent", value: \.agentName)
                    .width(min: 100, ideal: 135)
                TableColumn("CPU", value: \.cpuOrder) { Text(percent($0.cpu)).monospacedDigit() }
                    .width(min: 65, ideal: 105)
                TableColumn("Resident Memory", value: \.residentMemory) { Text(bytes($0.residentMemory)).monospacedDigit() }
                    .width(min: 120, ideal: 155)
            }
        }
        .tableFooter("CPU is relative to one core. Process names are executable names.")
    }

    private var filtered: [ProcessReading] {
        guard !search.isEmpty else { return rows }
        return rows.filter { $0.name.localizedCaseInsensitiveContains(search) || String($0.id).contains(search) }
    }
}

struct ListenerTable: View {
    @State private var rows: [Listener]?
    @State private var showAll = false
    @State private var sort = [KeyPathComparator(\Listener.name)]
    @State private var loaded = false

    var body: some View {
        Table((rows ?? []).filter { showAll || $0.developer }.sorted(using: sort), sortOrder: $sort) {
            TableColumn("Process", value: \.name)
            TableColumn("PID", value: \.pid) { Text(String($0.pid)).monospacedDigit() }
                .width(min: 60, ideal: 75)
            TableColumn("TCP Listener", value: \.endpoint) { row in
                if let url = row.localURL { Link(row.endpoint, destination: url).monospacedDigit() }
                else { Text(row.endpoint).monospacedDigit() }
            }
            .width(min: 120, ideal: 170)
            TableColumn("Working Folder", value: \.folderName)
        }
        .overlay {
            if !loaded {
                ProgressView().controlSize(.small)
            } else if rows?.contains(where: { showAll || $0.developer }) != true {
                ContentUnavailableView(rows == nil ? "Listeners unavailable" : "No matching listeners",
                                       systemImage: "network")
            }
        }
        .tableFooter("Local links infer HTTP or HTTPS from the port.") {
            Toggle("Show all listeners", isOn: $showAll)
                .toggleStyle(.checkbox)
                .controlSize(.small)
        }
        .task {
            while !Task.isCancelled {
                let result = await Task.detached(priority: .utility) { Developer.listeners() }.value
                if Task.isCancelled { return }
                rows = result
                loaded = true
                do {
                    try await Task.sleep(for: .seconds(5))
                } catch {
                    return
                }
            }
        }
    }
}

struct CheckoutTable: View {
    let primary: Bool
    @State private var rows: [Checkout] = []
    @State private var sort = [KeyPathComparator(\Checkout.displayName)]
    @State private var requestedRefresh = 0
    @State private var loaded = false
    @State private var loading = false
    @State private var failed = false

    var body: some View {
        Table(rows.filter { $0.primary == primary }.sorted(using: sort), sortOrder: $sort) {
            TableColumn(primary ? "Repository" : "Checkout", value: \.displayName) { row in
                Button(row.displayName) { NSWorkspace.shared.open(URL(fileURLWithPath: row.path, isDirectory: true)) }
                    .buttonStyle(.link)
                    .help(row.path)
            }
            TableColumn("Branch", value: \.branch)
            TableColumn("Commit", value: \.commit) { Text($0.commit).monospaced() }
                .width(min: 75, ideal: 95)
            TableColumn("Working Tree", value: \.status)
                .width(min: 100, ideal: 120)
            TableColumn("Upstream", value: \.divergence)
                .width(min: 80, ideal: 100)
        }
        .overlay {
            if loading && !loaded {
                ProgressView("Reading ~/Projects…").controlSize(.small)
            } else if failed {
                ContentUnavailableView("Couldn’t read ~/Projects", systemImage: "folder")
            } else if loaded && !rows.contains(where: { $0.primary == primary }) {
                ContentUnavailableView(primary ? "No repositories found" : "No linked worktrees found", systemImage: "folder")
            }
        }
        .tableFooter("~/Projects · Upstream status uses local refs") {
            Button("Refresh", systemImage: "arrow.clockwise") { requestedRefresh += 1 }
                .controlSize(.small)
                .disabled(loading)
        }
        .task(id: requestedRefresh) {
            loading = true
            let scan = Task.detached(priority: .utility) { Developer.checkouts() }
            let result = await withTaskCancellationHandler {
                await scan.value
            } onCancel: {
                scan.cancel()
            }
            if Task.isCancelled { return }
            loading = false
            failed = result == nil
            rows = result ?? []
            loaded = true
        }
    }
}

private extension AgentReading {
    var cpuOrder: Double { cpu ?? -1 }
}

private extension ProcessReading {
    var cpuOrder: Double { cpu ?? -1 }
    var agentName: String { agent ?? "" }
}

private extension Listener {
    var folderName: String { folder ?? "" }
}

private extension View {
    func tableFooter(_ note: String, @ViewBuilder control: () -> some View = { EmptyView() }) -> some View {
        VStack(spacing: 0) {
            self
                .scrollContentBackground(.hidden)
            Divider()
            HStack {
                Text(note).foregroundStyle(.secondary)
                Spacer()
                control()
            }
            .font(.caption)
            .padding(.horizontal, 12)
            .frame(height: 30)
        }
    }
}
