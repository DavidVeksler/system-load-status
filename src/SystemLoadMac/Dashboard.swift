import SwiftUI

private let cpuColor = Color(red: 0.46, green: 0.65, blue: 1)
private let gpuColor = Color(red: 0.32, green: 0.89, blue: 0.80)
private let panelColor = Color(red: 0.105, green: 0.123, blue: 0.16)
private let backgroundColor = Color(red: 0.066, green: 0.077, blue: 0.105)

struct Dashboard: View {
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
        VStack(spacing: 14) {
            topBar
            HStack(spacing: 14) {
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
            VStack(spacing: 0) {
                HStack {
                    Picker("Detail", selection: $section) {
                        ForEach(Section.allCases, id: \.self) { section in
                            Text(section.rawValue).tag(section)
                        }
                    }
                    .pickerStyle(.segmented)
                    .labelsHidden()
                    .fixedSize()
                    Spacer()
                }
                .padding(12)
                Divider()
                switch section {
                case .agents: AgentTable(rows: monitor.latest?.agents ?? [])
                case .processes: ProcessTable(rows: monitor.latest?.processes ?? [])
                case .servers: ListenerTable()
                case .repositories, .worktrees: CheckoutTable(primary: section == .repositories)
                }
            }
            .panel()
        }
        .padding(.horizontal, 20)
        .padding(.top, 14)
        .padding(.bottom, 18)
        .background(backgroundColor)
        .preferredColorScheme(.dark)
        .frame(minWidth: 880, minHeight: 630)
    }

    private var topBar: some View {
        HStack(alignment: .firstTextBaseline) {
            VStack(alignment: .leading, spacing: 3) {
                Text("System Load")
                    .font(.system(size: 25, weight: .semibold))
                Text("\(Sampler.chip)  ·  \(ProcessInfo.processInfo.processorCount) CPU cores")
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
            }
            Spacer()
            if let sample = monitor.latest {
                Label("Thermal state: \(sample.thermalState)", systemImage: "thermometer.medium")
                    .foregroundStyle(thermalColor(sample.thermalState))
                    .font(.subheadline)
                    .padding(.trailing, 12)
                Text("Updated \(sample.date, format: .dateTime.hour().minute().second())")
                    .font(.caption.monospacedDigit())
                    .foregroundStyle(.secondary)
            }
        }
    }

    private func loadCard<Detail: View>(_ title: String, icon: String, color: Color,
                                        points: [Monitor.Point], tool: MacTool, extraTools: [MacTool] = [],
                                        @ViewBuilder detail: () -> Detail) -> some View {
        let value = points.last?.value
        return VStack(alignment: .leading, spacing: 10) {
            HStack {
                Label(title, systemImage: icon)
                    .font(.headline)
                Spacer()
                Text("5 min history")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                ToolMenu(tools: [tool] + extraTools, section: title)
            }
            HStack(spacing: 16) {
                Text(percent(value))
                    .font(.system(size: 37, weight: .medium, design: .monospaced))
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
                .frame(height: 38, alignment: .top)
        }
        .padding(14)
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
                .font(.system(size: 19, weight: .medium, design: .monospaced))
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
        .padding(12)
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
                context.stroke(line, with: .color(.white.opacity(0.1)), lineWidth: 1)
            }
            guard let end = points.last?.date else { return }
            var line = Path()
            var connected = false
            var latest: CGPoint?
            for point in points {
                guard let value = point.value else {
                    connected = false
                    continue
                }
                let x = size.width * (1 + point.date.timeIntervalSince(end) / 300)
                let y = 2 + (size.height - 4) * (1 - min(1, max(0, value)))
                let location = CGPoint(x: min(size.width - 2, x), y: y)
                latest = location
                if connected {
                    line.addLine(to: location)
                } else {
                    line.move(to: location)
                    connected = true
                }
            }
            context.stroke(line, with: .color(color), style: StrokeStyle(lineWidth: 2, lineCap: .round, lineJoin: .round))
            if let latest, points.last?.value != nil {
                context.fill(Path(ellipseIn: CGRect(x: latest.x - 2, y: latest.y - 2, width: 4, height: 4)),
                             with: .color(color))
            }
        }
    }
}

private extension View {
    func panel() -> some View {
        background(panelColor, in: .rect(cornerRadius: 12))
            .overlay {
                RoundedRectangle(cornerRadius: 12)
                    .strokeBorder(.white.opacity(0.075), lineWidth: 1)
                    .allowsHitTesting(false)
            }
            .clipShape(.rect(cornerRadius: 12))
    }
}

private func thermalColor(_ state: String) -> Color {
    switch state {
    case "Critical": .red
    case "Serious": .orange
    default: .secondary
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
        Capsule().fill(.white.opacity(0.10))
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
