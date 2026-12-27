import SwiftUI

struct MonitoringSettings: View {
    @AppStorage("showAvailability") private var availability = false
    @AppStorage("showStats") private var stats = true

    var body: some View {
        Form {
            Section {
                Toggle("Show server statistics", isOn: $stats)
                Text("Read CPU, memory, swap and disk usage once a second over the active Linux terminal’s SSH connection.")
                    .foregroundStyle(.secondary).font(.callout)
            }
            Section {
                Toggle("Show which hosts are available", isOn: $availability)
                Text("While the window is active, Molo checks each SSH port once a minute without logging in. Servers may log the connection. Hosts behind a proxy are skipped.")
                    .foregroundStyle(.secondary).font(.callout)
            }
        }
        .formStyle(.grouped).frame(width: 480, height: 300)
    }
}

struct AvailabilityDot: View {
    let state: Reachability?

    var body: some View {
        let label = state?.description ?? String(localized: "Checking availability…")
        Image(systemName: state == .up ? "checkmark.circle.fill" : state == .down ? "xmark.circle.fill" : "circle")
            .font(.caption)
            .foregroundStyle(state == .up ? Color.green : state == .down ? .red : .secondary)
            .accessibilityLabel(label).help(label)
    }
}

struct ServerStatsBar: View {
    let host: Host
    @State private var stats: ServerStats?
    @State private var details = false
    @State private var stale = false
    @Environment(\.scenePhase) private var phase

    var body: some View {
        VStack(spacing: 0) {
            if let stats {
                Button { details.toggle() } label: {
                    ViewThatFits(in: .horizontal) {
                        row(stats, bars: true, disks: 3)
                        row(stats, bars: true, disks: 2)
                        row(stats, bars: true, disks: 1)
                        row(stats, bars: false, disks: 1)
                        row(stats, bars: false, disks: 0)
                    }
                    .font(.callout.monospacedDigit())
                    .opacity(stale ? 0.45 : 1)
                    .padding(.horizontal, 10).padding(.vertical, 5)
                    .frame(maxWidth: .infinity, alignment: .leading).contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .help("Server statistics")
                .popover(isPresented: $details, arrowEdge: .bottom) {
                    StatsDetails(stats: stats, stale: stale)
                }
                .task(id: stats.updated) {
                    stale = false
                    do { try await Task.sleep(for: .seconds(5)); stale = true }
                    catch {}
                }
                Divider()
            }
        }
        .background(Color.clear)
        .task(id: phase) {
            guard phase == .active else { return }
            try? await SSHMonitor.observe(host) { stats = $0 }
        }
    }

    private func row(_ value: ServerStats, bars: Bool, disks: Int) -> some View {
        HStack(spacing: bars ? 18 : 8) {
            meter("CPU", value.cpu, bars: bars)
            meter("RAM", value.memory.fraction, bars: bars)
            if value.swap.total > 0 && disks > 0 { meter("Swap", value.swap.fraction, bars: bars) }
            ForEach(Array(value.disks.prefix(disks).enumerated()), id: \.offset) { _, disk in
                meter(disk.mount, disk.fraction, bars: bars)
            }
            if value.disks.count > disks {
                Text("+\(value.disks.count - disks)")
                    .foregroundStyle(value.disks.dropFirst(disks).contains { $0.fraction >= 0.9 } ? Color.red : .secondary)
            }
        }
    }

    private func meter(_ name: String, _ fraction: Double?, bars: Bool) -> some View {
        HStack(spacing: 5) {
            Text(name).fontWeight(.medium).lineLimit(1).fixedSize(horizontal: true, vertical: false)
            if bars {
                // ViewThatFits measures the minimum bar, then the bars share
                // the remaining width after full labels and values are laid out.
                ProgressView(value: fraction ?? 0)
                    .frame(minWidth: 42, idealWidth: 42, maxWidth: .infinity)
                    .tint((fraction ?? 0) >= 0.9 ? Color.red : .accentColor)
            } else {
                Spacer(minLength: 0)
            }
            Text(fraction.map { $0.formatted(.percent.precision(.fractionLength(0))) } ?? "–")
                .fixedSize(horizontal: true, vertical: false)
        }
    }
}

private struct StatsDetails: View {
    let stats: ServerStats
    let stale: Bool

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 12) {
                Text("Server statistics").font(.headline)
                if stale { Text("Waiting for fresh data…").foregroundStyle(.orange) }
                if !stats.model.isEmpty { Text(stats.model).font(.callout) }
                if stats.cores > 0 { LabeledContent("Cores", value: String(stats.cores)) }
                if !stats.load.isEmpty { LabeledContent("Load (1, 5, 15 min)", value: stats.load) }
                if let cpu = stats.cpu {
                    LabeledContent("CPU", value: cpu.formatted(.percent.precision(.fractionLength(1))))
                }
                Divider()
                capacity(String(localized: "Memory"), stats.memory)
                if stats.swap.total > 0 { capacity("Swap", stats.swap) }
                else { Text("No swap configured").foregroundStyle(.secondary) }
                ForEach(Array(stats.disks.enumerated()), id: \.offset) { _, disk in
                    capacity(disk.mount, disk.usage, fraction: disk.fraction)
                }
            }.padding(16)
        }.frame(width: 350, height: min(440, 265 + 52 * CGFloat(stats.disks.count)))
    }

    private func capacity(_ name: String, _ usage: ServerStats.Usage, fraction: Double? = nil) -> some View {
        let ratio = fraction ?? usage.fraction
        return VStack(alignment: .leading, spacing: 4) {
            HStack {
                Text(name).lineLimit(1).truncationMode(.middle).help(name)
                Spacer()
                Text("\(size(usage.used)) / \(size(usage.total))").monospacedDigit().foregroundStyle(.secondary)
            }
            ProgressView(value: ratio).tint(ratio >= 0.9 ? Color.red : .accentColor)
        }
    }

    private func size(_ bytes: Double) -> String {
        ByteCountFormatter.string(fromByteCount: Int64(min(bytes, 9.22e18)), countStyle: .binary)
    }
}
