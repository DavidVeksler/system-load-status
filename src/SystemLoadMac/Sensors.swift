import Darwin
import Foundation
import IOKit
import IOKit.ps

struct Sample: Codable, Sendable {
    let date: Date
    let cpu: Double?
    let cores: [Double?]
    let gpu: Double?
    let gpuRenderer: Double?
    let gpuTiler: Double?
    let usedMemory: UInt64?
    let totalMemory: UInt64
    let compressedMemory: UInt64?
    let thermalState: String
    let storage: Storage?
    let battery: Battery?
    let network: [NetworkRate]
    let processes: [ProcessReading]
    let agents: [AgentReading]
}

struct Storage: Codable, Sendable {
    let available: UInt64
    let capacity: UInt64
}

struct Battery: Codable, Sendable {
    let level: Double
    let source: String
    let charging: Bool
}

struct NetworkRate: Identifiable, Codable, Sendable {
    let id: String
    let received: Double?
    let sent: Double?
}

struct ProcessReading: Identifiable, Codable, Sendable {
    let id: Int32
    let name: String
    let cpu: Double?
    let residentMemory: UInt64
    let agent: String?
}

struct AgentReading: Identifiable, Codable, Sendable {
    let id: String
    let pid: Int32
    let name: String
    let count: Int
    let cpu: Double?
    let residentMemory: UInt64
}

struct ProcessIdentity: Hashable {
    let pid: Int32
    let seconds: UInt64
    let microseconds: UInt64

    func isNoLater(than other: Self) -> Bool {
        (seconds, microseconds) <= (other.seconds, other.microseconds)
    }
}

struct TaskReading {
    let identity: ProcessIdentity
    let parent: Int32
    let name: String
    let cpuTime: UInt64
    let residentMemory: UInt64
    var product: String?
}

private struct AgentRoot {
    let identity: ProcessIdentity
    let name: String
}

actor Sampler {
    static let chip = sysctlString("machdep.cpu.brand_string") ?? "Apple silicon"

    // libproc task totals are mach ticks on Apple silicon.
    private static let tickSeconds: Double = {
        var timebase = mach_timebase_info_data_t()
        mach_timebase_info(&timebase)
        return Double(timebase.numer) / Double(timebase.denom) / 1_000_000_000
    }()

    private var previousCPU: [[UInt32]]?
    private var previousTasks: [ProcessIdentity: UInt64] = [:]
    private var previousAgents: [ProcessIdentity: AgentRoot] = [:]
    private var previousNetwork: [String: (received: UInt32, sent: UInt32)] = [:]
    private var previousTime: TimeInterval?

    func read() -> Sample {
        let now = ProcessInfo.processInfo.systemUptime
        let interval = previousTime.map { now - $0 }
        // Resume and app suspension shouldn't spread a short burst across a long gap.
        let elapsed = interval.flatMap { $0 > 0 && $0 < 15 ? $0 : nil }
        previousTime = now
        let (cpu, cores) = readCPU(compare: elapsed != nil)
        let (processes, agents) = readProcesses(elapsed: elapsed)
        let gpu = readGPU()
        let memory = readMemory()
        return Sample(
            date: Date(), cpu: cpu, cores: cores,
            gpu: gpu?["Device Utilization %"]?.doubleValue,
            gpuRenderer: gpu?["Renderer Utilization %"]?.doubleValue,
            gpuTiler: gpu?["Tiler Utilization %"]?.doubleValue,
            usedMemory: memory?.used, totalMemory: ProcessInfo.processInfo.physicalMemory,
            compressedMemory: memory?.compressed, thermalState: thermalState(),
            storage: readStorage(), battery: readBattery(), network: readNetwork(elapsed: elapsed),
            processes: processes, agents: agents
        )
    }

    private func readCPU(compare: Bool) -> (Double?, [Double?]) {
        var coreCount: natural_t = 0
        var buffer: processor_info_array_t?
        var count: mach_msg_type_number_t = 0
        let host = mach_host_self()
        defer { mach_port_deallocate(mach_task_self_, host) }
        guard host_processor_info(host, PROCESSOR_CPU_LOAD_INFO, &coreCount, &buffer, &count)
                == KERN_SUCCESS, let buffer else {
            previousCPU = nil
            return (nil, [])
        }
        defer {
            vm_deallocate(mach_task_self_, vm_address_t(UInt(bitPattern: buffer)),
                          vm_size_t(Int(count) * MemoryLayout<integer_t>.stride))
        }
        let width = Int(CPU_STATE_MAX)
        guard Int(coreCount) <= Int(count) / width else {
            previousCPU = nil
            return (nil, [])
        }
        let current = (0..<Int(coreCount)).map { core in
            (0..<width).map { UInt32(bitPattern: buffer[core * width + $0]) }
        }
        let before = previousCPU
        previousCPU = current
        guard compare, let before, before.count == current.count else {
            return (nil, current.map { _ in nil })
        }
        var busy: UInt64 = 0
        var total: UInt64 = 0
        let cores = zip(current, before).map { current, before -> Double? in
            let deltas = zip(current, before).map { UInt64($0 &- $1) }
            let coreTotal = deltas.reduce(0, +)
            let coreBusy = coreTotal - deltas[Int(CPU_STATE_IDLE)]
            busy += coreBusy
            total += coreTotal
            return coreTotal == 0 ? nil : Double(coreBusy) / Double(coreTotal)
        }
        return (total == 0 ? nil : Double(busy) / Double(total), cores)
    }

    private func readProcesses(elapsed: TimeInterval?) -> ([ProcessReading], [AgentReading]) {
        let tasks = readTasks()
        var detectedAgents: [ProcessIdentity: AgentRoot] = [:]
        var totals: [ProcessIdentity: AgentReading] = [:]
        let rows = tasks.values.map { task -> ProcessReading in
            let identity = task.identity
            let cpu: Double?
            if let elapsed, let previous = previousTasks[identity], task.cpuTime >= previous {
                cpu = Double(task.cpuTime - previous) * Self.tickSeconds / elapsed
            } else {
                cpu = nil
            }
            let agent = agentRoot(for: task, in: tasks)
            if let agent {
                detectedAgents[identity] = agent
                let id = agent.identity
                let old = totals[id]
                let cpuTotal = old?.cpu == nil && cpu == nil ? nil : (old?.cpu ?? 0) + (cpu ?? 0)
                totals[id] = AgentReading(
                    id: "\(id.pid):\(id.seconds).\(id.microseconds)", pid: id.pid, name: agent.name, count: (old?.count ?? 0) + 1, cpu: cpuTotal,
                    residentMemory: (old?.residentMemory ?? 0) + task.residentMemory
                )
            }
            return ProcessReading(id: identity.pid, name: task.name, cpu: cpu,
                                  residentMemory: task.residentMemory, agent: agent?.name)
        }
        previousTasks = Dictionary(uniqueKeysWithValues: tasks.values.map { ($0.identity, $0.cpuTime) })
        // A failed process enumeration should not erase attribution for surviving descendants.
        if !tasks.isEmpty { previousAgents = detectedAgents }
        return (
            rows.sorted { ($0.cpu ?? -1, $0.residentMemory, $0.id) > ($1.cpu ?? -1, $1.residentMemory, $1.id) },
            totals.values.sorted { ($0.cpu ?? -1, $0.residentMemory, $0.id) > ($1.cpu ?? -1, $1.residentMemory, $1.id) }
        )
    }

    private func agentRoot(for task: TaskReading, in tasks: [Int32: TaskReading]) -> AgentRoot? {
        var cursor = task
        var root: AgentRoot?
        var visited: Set<Int32> = []
        while visited.insert(cursor.identity.pid).inserted {
            if let product = cursor.product {
                if let root, root.name != product,
                   !(root.name == "Codex" && product == "ChatGPT / Codex") { return root }
                root = AgentRoot(identity: cursor.identity, name: product)
            }
            if let previous = previousAgents[cursor.identity], root == nil || root?.name == previous.name,
               tasks[previous.identity.pid]?.identity != previous.identity {
                return previous
            }
            guard cursor.parent > 1, let parent = tasks[cursor.parent],
                  parent.identity.isNoLater(than: cursor.identity) else { break }
            cursor = parent
        }
        return root
    }

    private func readNetwork(elapsed: TimeInterval?) -> [NetworkRate] {
        var addresses: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&addresses) == 0, let addresses else {
            previousNetwork = [:]
            return []
        }
        defer { freeifaddrs(addresses) }
        var counters: [String: (received: UInt32, sent: UInt32)] = [:]
        var rates: [NetworkRate] = []
        let entries = sequence(first: addresses, next: { $0.pointee.ifa_next })
        let addressed = Set(entries.compactMap { entry -> String? in
            guard let family = entry.pointee.ifa_addr?.pointee.sa_family,
                  family == AF_INET || family == AF_INET6 else { return nil }
            return String(cString: entry.pointee.ifa_name)
        })
        for entry in entries {
            let item = entry.pointee
            guard let address = item.ifa_addr, address.pointee.sa_family == AF_LINK,
                  item.ifa_flags & UInt32(IFF_RUNNING | IFF_UP) == UInt32(IFF_RUNNING | IFF_UP),
                  let data = item.ifa_data?.assumingMemoryBound(to: if_data.self).pointee else { continue }
            let name = String(cString: item.ifa_name)
            guard name.starts(with: "en"), addressed.contains(name) else { continue }
            counters[name] = (data.ifi_ibytes, data.ifi_obytes)
            if let elapsed, let old = previousNetwork[name] {
                rates.append(NetworkRate(id: name, received: Double(data.ifi_ibytes &- old.received) / elapsed,
                                        sent: Double(data.ifi_obytes &- old.sent) / elapsed))
            } else {
                rates.append(NetworkRate(id: name, received: nil, sent: nil))
            }
        }
        previousNetwork = counters
        return rates.sorted { $0.id.localizedStandardCompare($1.id) == .orderedAscending }
    }
}

private func readTasks() -> [Int32: TaskReading] {
    let estimate = proc_listallpids(nil, 0)
    guard estimate > 0 else { return [:] }
    var pids = [Int32](repeating: 0, count: Int(estimate) + 128)
    let count = pids.withUnsafeMutableBytes { proc_listallpids($0.baseAddress, Int32($0.count)) }
    guard count > 0 else { return [:] }
    var tasks: [Int32: TaskReading] = [:]
    var path = [CChar](repeating: 0, count: 4 * Int(MAXPATHLEN))
    for pid in pids.prefix(Int(count)) where pid > 0 {
        var info = proc_taskallinfo()
        let size = Int32(MemoryLayout<proc_taskallinfo>.size)
        guard proc_pidinfo(pid, PROC_PIDTASKALLINFO, 0, &info, size) == size else { continue }
        let identity = ProcessIdentity(pid: pid, seconds: info.pbsd.pbi_start_tvsec,
                                       microseconds: info.pbsd.pbi_start_tvusec)
        let executable: String
        if proc_pidpath(pid, &path, UInt32(path.count)) > 0 {
            executable = String(decoding: path.prefix { $0 != 0 }.map(UInt8.init(bitPattern:)), as: UTF8.self)
        } else {
            executable = withUnsafeBytes(of: &info.pbsd.pbi_name) {
                String(decoding: $0.prefix { $0 != 0 }, as: UTF8.self)
            }
        }
        let name = String(executable.split(separator: "/").last ?? "PID \(pid)")
        tasks[pid] = TaskReading(
            identity: identity, parent: Int32(bitPattern: info.pbsd.pbi_ppid), name: name,
            cpuTime: info.ptinfo.pti_total_user + info.ptinfo.pti_total_system,
            residentMemory: info.ptinfo.pti_resident_size, product: agentProduct(name)
        )
    }
    let integratedParents = Set(tasks.values.filter { $0.product == "Codex" }.map(\.parent))
    for pid in integratedParents where tasks[pid]?.name == "ChatGPT" {
        tasks[pid]?.product = "ChatGPT / Codex"
    }
    return tasks
}

private func agentProduct(_ name: String) -> String? {
    if name == "Claude" { return "Claude" }
    return switch name.lowercased() {
    case "codex", "codex app", "codex (aperitif)", "codex (aperitif renderer)": "Codex"
    case "claude", "claude-code": "Claude Code"
    case "cursor", "cursor-agent": "Cursor"
    case "copilot", "github-copilot", "copilot-language-server": "GitHub Copilot"
    case "gemini": "Gemini"
    case "windsurf": "Windsurf"
    case "opencode": "OpenCode"
    default: nil
    }
}

private func readGPU() -> [String: NSNumber]? {
    var iterator: io_iterator_t = 0
    guard IOServiceGetMatchingServices(kIOMainPortDefault, IOServiceMatching("IOAccelerator"), &iterator)
            == KERN_SUCCESS else { return nil }
    defer { IOObjectRelease(iterator) }
    while case let service = IOIteratorNext(iterator), service != 0 {
        defer { IOObjectRelease(service) }
        if let stats = IORegistryEntryCreateCFProperty(service, "PerformanceStatistics" as CFString,
                                                       kCFAllocatorDefault, 0)?.takeRetainedValue()
            as? [String: Any], stats["Device Utilization %"] is NSNumber {
            return stats.compactMapValues { $0 as? NSNumber }
        }
    }
    return nil
}

private func readMemory() -> (used: UInt64, compressed: UInt64)? {
    var stats = vm_statistics64()
    var count = mach_msg_type_number_t(MemoryLayout<vm_statistics64>.stride / MemoryLayout<integer_t>.stride)
    let host = mach_host_self()
    defer { mach_port_deallocate(mach_task_self_, host) }
    let result = withUnsafeMutablePointer(to: &stats) {
        $0.withMemoryRebound(to: integer_t.self, capacity: Int(count)) {
            host_statistics64(host, HOST_VM_INFO64, $0, &count)
        }
    }
    guard result == KERN_SUCCESS else { return nil }
    let appPages = UInt64(stats.internal_page_count) - min(UInt64(stats.internal_page_count), UInt64(stats.purgeable_count))
    let compressed = UInt64(stats.compressor_page_count)
    let pageSize = UInt64(getpagesize())
    return ((appPages + UInt64(stats.wire_count) + compressed) * pageSize, compressed * pageSize)
}

private func readStorage() -> Storage? {
    var stats = statfs()
    guard statfs("/System/Volumes/Data", &stats) == 0 || statfs("/", &stats) == 0,
          stats.f_blocks > 0 else { return nil }
    return Storage(available: UInt64(stats.f_bavail) * UInt64(stats.f_bsize),
                   capacity: UInt64(stats.f_blocks) * UInt64(stats.f_bsize))
}

private func readBattery() -> Battery? {
    guard let info = IOPSCopyPowerSourcesInfo()?.takeRetainedValue(),
          let sources = IOPSCopyPowerSourcesList(info)?.takeRetainedValue() as? [CFTypeRef] else { return nil }
    for source in sources {
        guard let state = IOPSGetPowerSourceDescription(info, source)?.takeUnretainedValue() as? [String: Any],
              state[kIOPSTypeKey] as? String == kIOPSInternalBatteryType,
              let capacity = state[kIOPSCurrentCapacityKey] as? Double,
              let maxCapacity = state[kIOPSMaxCapacityKey] as? Double, maxCapacity > 0 else { continue }
        let onAC = state[kIOPSPowerSourceStateKey] as? String == kIOPSACPowerValue
        return Battery(level: capacity / maxCapacity, source: onAC ? "Power adapter" : "Battery power",
                       charging: state[kIOPSIsChargingKey] as? Bool ?? false)
    }
    return nil
}

private func thermalState() -> String {
    switch ProcessInfo.processInfo.thermalState {
    case .nominal: "Normal"
    case .fair: "Fair"
    case .serious: "Serious"
    case .critical: "Critical"
    @unknown default: "Unavailable"
    }
}

private func sysctlString(_ key: String) -> String? {
    var size = 0
    guard sysctlbyname(key, nil, &size, nil, 0) == 0, size > 0 else { return nil }
    var bytes = [UInt8](repeating: 0, count: size)
    guard sysctlbyname(key, &bytes, &size, nil, 0) == 0 else { return nil }
    return String(decoding: bytes.prefix { $0 != 0 }, as: UTF8.self)
}
