import SwiftUI

private let cpuColor = Color.blue

struct Dashboard: View {
    @Environment(\.colorScheme) private var colorScheme
    // System teal is too pale for large readings against light group boxes.
    private var gpuColor: Color {
        colorScheme == .dark ? .teal : Color(red: 0, green: 0.48, blue: 0.51)
    }

    let monitor: Monitor
    @State private var section = Section.agents

    private enum Section: String, CaseIterable {
        case agents = "Agents"
        case processes = "Processes"
        case servers = "Dev Servers"
        case repositories = "Repositories"
        case worktrees = "Worktrees"
    }

    var body: some View {
        VStack(spacing: 0) {
            readings
                .padding(16)
            Picker("Detail", selection: $section) {
                ForEach(Section.allCases, id: \.self) { section in
                    Text(section.rawValue).tag(section)
                }
            }
            .pickerStyle(.segmented)
            .labelsHidden()
            .fixedSize()
            .padding(.bottom, 12)
            Divider()
            switch section {
            case .agents: AgentTable(rows: monitor.latest?.agents ?? [])
            case .processes: ProcessTable(rows: monitor.latest?.processes ?? [])
            case .servers: ListenerTable()
            case .repositories, .worktrees: CheckoutTable(primary: section == .repositories)
            }
        }
        .frame(minWidth: 880, minHeight: 630)
        .navigationSubtitle("\(Sampler.chip) · \(ProcessInfo.processInfo.processorCount) CPU cores")
    }

    private var readings: some View {
        VStack(spacing: 12) {
            HStack(spacing: 12) {
                loadCard("CPU", icon: "cpu", color: cpuColor, points: monitor.cpuHistory, tool: .activityMonitor) {
                    coreMeters(monitor.latest?.cores ?? [])
                }
                loadCard("Apple GPU", icon: "square.stack.3d.up", color: gpuColor, points: monitor.gpuHistory,
                         tool: .activityMonitor, extraTools: [.systemInformation]) {
                    gpuMeters
                }
            }
            HStack(spacing: 12) {
                memoryCard
                storageCard
                networkCard
                batteryCard
            }
        }
    }

    private func loadCard<Detail: View>(_ title: String, icon: String, color: Color,
                                        points: [Monitor.Point], tool: MacTool, extraTools: [MacTool] = [],
                                        @ViewBuilder detail: () -> Detail) -> some View {
        let value = points.last?.value
        return VStack(alignment: .leading, spacing: 10) {
            HStack {
                Label { Text(title) } icon: { Image(systemName: icon).foregroundStyle(color) }
                    .font(.headline)
                Spacer()
                Text("5 min history")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                ToolMenu(tools: [tool] + extraTools, section: title)
            }
            HStack(spacing: 16) {
                Text(percent(value))
                    .font(.system(size: 36, weight: .medium).monospacedDigit())
                    .foregroundStyle(loadColor(value, fallback: color))
                    .frame(width: 105, alignment: .leading)
                    .accessibilityLabel(title + " utilization")
                    .accessibilityValue(percent(value))
                HistoryGraph(points: points, color: color)
                    .frame(height: 59)
                    .accessibilityHidden(true)
            }
            Divider()
            detail()
                .frame(height: 27, alignment: .top)
        }
        .padding(6)
        .frame(maxWidth: .infinity, alignment: .leading)
        .panel()
        .contentShape(Rectangle())
        .onTapGesture(count: 2) { tool.open() }
    }

    private func coreMeters(_ cores: [Double?]) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Text("Per core").font(.caption).foregroundStyle(.secondary)
            HStack(spacing: 4) {
                ForEach(cores.indices, id: \.self) { index in
                    meter(cores[index], color: loadColor(cores[index], fallback: cpuColor))
                        .help("CPU \(index + 1): \(percent(cores[index]))")
                        .accessibilityLabel("CPU \(index + 1)")
                        .accessibilityValue(percent(cores[index]))
                }
            }
        }
    }

    private var gpuMeters: some View {
        HStack(spacing: 14) {
            gpuEngine("Renderer", value: monitor.latest?.gpuRenderer)
            gpuEngine("Tiler", value: monitor.latest?.gpuTiler)
        }
        .help("Renderer and tiler activity overlap.")
    }

    private func gpuEngine(_ label: String, value: Double?) -> some View {
        let fraction = value.map { $0 / 100 }
        return VStack(alignment: .leading, spacing: 6) {
            HStack {
                Text(label).foregroundStyle(.secondary)
                Spacer()
                Text(percent(fraction)).monospacedDigit()
            }
            .font(.caption)
            meter(fraction, color: loadColor(fraction, fallback: gpuColor))
        }
    }

    private var memoryCard: some View {
        let sample = monitor.latest
        let used = sample?.usedMemory
        let total = sample?.totalMemory
        return metricCard("Unified Memory", icon: "memorychip", value: used.map { gib($0) + " used" },
                          subtitle: total.map { gib($0) + " total" } ?? "Physical memory",
                          hint: sample?.compressedMemory.map { gib($0) + " compressed" },
                          progress: fraction(used, total), tool: .activityMonitor)
    }

    private var storageCard: some View {
        let storage = monitor.latest?.storage
        return metricCard("Storage", icon: "internaldrive", value: storage.map { bytes($0.available) + " free" },
                          subtitle: storage.map { bytes($0.capacity) + " capacity" } ?? "Startup volume",
                          progress: fraction(storage.map { $0.capacity - min($0.capacity, $0.available) }, storage?.capacity), tool: .diskUtility)
    }

    private var networkCard: some View {
        let interfaces = monitor.latest?.network ?? []
        let rates = interfaces.compactMap(\.received)
        let sent = interfaces.compactMap(\.sent)
        let names = interfaces.map(\.id).joined(separator: ", ")
        return metricCard("Network", icon: "network", value: rates.isEmpty ? nil : "↓ " + rate(rates.reduce(0, +)),
                          subtitle: sent.isEmpty ? "Active interfaces" : "↑ " + rate(sent.reduce(0, +)),
                          hint: names.isEmpty ? nil : names, tool: .networkSettings, extraTools: [.activityMonitor])
    }

    private var batteryCard: some View {
        let battery = monitor.latest?.battery
        return metricCard("Battery", icon: "battery.75percent", value: battery.map { percent($0.level) },
                          subtitle: battery.map { $0.charging ? "Charging" : $0.source } ?? "Internal battery",
                          progress: battery?.level, tool: .batterySettings)
    }

    private func metricCard(_ title: String, icon: String, value: String?, subtitle: String,
                            hint: String? = nil, progress: Double? = nil, tool: MacTool,
                            extraTools: [MacTool] = []) -> some View {
        VStack(alignment: .leading, spacing: 5) {
            HStack {
                Label(title, systemImage: icon)
                    .font(.subheadline.weight(.semibold))
                    .foregroundStyle(.secondary)
                Spacer(minLength: 4)
                ToolMenu(tools: [tool] + extraTools, section: title)
            }
            Text(value ?? "—")
                .font(.title2.weight(.medium).monospacedDigit())
                .lineLimit(1)
                .minimumScaleFactor(0.75)
            HStack {
                Text(subtitle)
                Spacer(minLength: 5)
                if let hint { Text(hint).lineLimit(1) }
            }
            .font(.caption)
            .foregroundStyle(.secondary)
            if let progress {
                meter(progress, color: title == "Battery" ? (progress <= 0.15 ? .orange : gpuColor) :
                        loadColor(progress, fallback: cpuColor))
            } else {
                Color.clear.frame(height: 4)
            }
        }
        .padding(5)
        .frame(maxWidth: .infinity, alignment: .leading)
        .panel()
        .contentShape(Rectangle())
        .onTapGesture(count: 2) { tool.open() }
    }
}

private struct HistoryGraph: View {
    let points: [Monitor.Point]
    let color: Color

    var body: some View {
        Canvas { context, size in
            for fraction in [0.0, 0.5, 1.0] {
                let y = 1 + (size.height - 2) * fraction
                let line = Path { path in
                    path.move(to: CGPoint(x: 0, y: y))
                    path.addLine(to: CGPoint(x: size.width, y: y))
                }
                context.stroke(line, with: .color(.primary.opacity(0.10)), lineWidth: 1)
            }
            guard let end = points.last?.date else { return }
            var line = Path()
            var area = Path()
            var start: CGPoint?
            func closeArea() {
                guard let start, let latest = area.currentPoint else { return }
                area.addLine(to: CGPoint(x: latest.x, y: size.height))
                area.addLine(to: CGPoint(x: start.x, y: size.height))
                area.closeSubpath()
            }
            var latest: CGPoint?
            for point in points {
                guard let value = point.value else {
                    closeArea()
                    start = nil
                    continue
                }
                let x = size.width * (1 + point.date.timeIntervalSince(end) / 300)
                let y = 2 + (size.height - 4) * (1 - min(1, max(0, value)))
                let location = CGPoint(x: min(size.width - 2, x), y: y)
                latest = location
                if start != nil {
                    area.addLine(to: location)
                    line.addLine(to: location)
                } else {
                    line.move(to: location)
                    area.move(to: location)
                    start = location
                }
            }
            closeArea()
            context.fill(area, with: .linearGradient(
                Gradient(colors: [color.opacity(0.32), color.opacity(0.06)]),
                startPoint: .zero, endPoint: CGPoint(x: 0, y: size.height)))
            context.stroke(line, with: .color(color), style: StrokeStyle(lineWidth: 1.5, lineCap: .round, lineJoin: .round))
            if let latest, points.last?.value != nil {
                context.fill(Path(ellipseIn: CGRect(x: latest.x - 2, y: latest.y - 2, width: 4, height: 4)),
                             with: .color(color))
            }
        }
    }
}

private extension View {
    func panel() -> some View {
        GroupBox { self }
    }
}

private func loadColor(_ reading: Double?, fallback: Color) -> Color {
    switch reading ?? 0 {
    case 0.98...: .red
    case 0.90...: .orange
    default: fallback
    }
}

private func meter(_ value: Double?, color: Color) -> some View {
    GeometryReader { size in
        Capsule().fill(.primary.opacity(0.10))
            .overlay(alignment: .leading) {
                if let value {
                    Capsule().fill(color).frame(width: size.size.width * min(1, max(0, value)))
                }
            }
    }
    .frame(height: 4)
}

func percent(_ value: Double?) -> String {
    value.map { $0.formatted(.percent.precision(.fractionLength(0))) } ?? "—"
}

func bytes(_ amount: UInt64) -> String {
    amount.formatted(.byteCount(style: .decimal))
}

private func gib(_ amount: UInt64) -> String {
    (Double(amount) / 1_073_741_824).formatted(.number.precision(.fractionLength(0...1))) + " GiB"
}

private func rate(_ amount: Double) -> String {
    bytes(UInt64(max(0, amount))) + "/s"
}

private func fraction(_ amount: UInt64?, _ total: UInt64?) -> Double? {
    guard let amount, let total, total > 0 else { return nil }
    return Double(amount) / Double(total)
}
