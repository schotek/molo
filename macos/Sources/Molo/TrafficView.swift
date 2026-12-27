import SwiftUI
import Charts

private func volume(_ bytes: Double) -> String {
    let units = ["B", "kB", "MB", "GB", "TB"]
    var n = bytes
    var i = 0
    while n >= 1000 && i < units.count - 1 { i += 1; n /= 1000 }
    return n.formatted(.number.precision(.fractionLength(i == 0 || n >= 100 ? 0 : 1))) + " " + units[i]
}

func speed(_ rate: Double?) -> String {
    guard let rate else { return "—" }
    return volume(rate) + "/s"
}

struct TrafficRates: View {
    @ObservedObject var monitor: TrafficMonitor

    var body: some View {
        TimelineView(.periodic(from: .now, by: 1)) { _ in
            let current = monitor.traffic.current
            HStack(spacing: 10) {
                if monitor.connecting {
                    ProgressView().controlSize(.mini)
                    Text("Connecting…")
                }
                Label(speed(current?.down), systemImage: "arrow.down").foregroundStyle(.blue)
                Label(speed(current?.up), systemImage: "arrow.up").foregroundStyle(.teal)
            }
            .font(.caption.weight(.medium)).monospacedDigit().fixedSize()
            .help("Receive and send rates for this shared SSH connection")
        }
    }
}

struct TunnelDashboard: View {
    @ObservedObject var monitor: TrafficMonitor
    let tunnel: Tunnel
    let exited: Bool
    @State private var opened = Date()

    var body: some View {
        GeometryReader { area in
            ScrollView {
                VStack(alignment: .leading, spacing: 16) {
                    HStack {
                        VStack(alignment: .leading, spacing: 5) {
                            Text(tunnel.name).font(.title2.bold()).lineLimit(1)
                            Text(tunnel.forwarding).font(.callout.monospaced()).foregroundStyle(.secondary)
                                .textSelection(.enabled)
                        }
                        Spacer()
                        VStack(alignment: .trailing, spacing: 4) {
                            Text("Total transferred").foregroundStyle(.secondary)
                            if let last = monitor.traffic.samples.last {
                                Text(volume(Double(last.received) + Double(last.sent)))
                                    .font(.title2.bold()).monospacedDigit()
                            } else { Text("—") }
                        }
                    }
                    TimelineView(.periodic(from: .now, by: 1)) { _ in
                        let current = exited ? nil : monitor.traffic.current
                        if !exited && current == nil {
                            if Date().timeIntervalSince(opened) > 5 {
                                Label("Traffic statistics unavailable", systemImage: "exclamationmark.triangle")
                            } else {
                                Text("Waiting for fresh data…")
                            }
                        }
                        let samples = monitor.traffic.samples
                        let height = max(120, (area.size.height - 310) / 2)
                        TrafficChart(title: "Received", icon: "arrow.down.circle.fill", color: .blue,
                                     samples: samples, rate: \.down, current: current?.down,
                                     total: samples.last?.received, height: height)
                        TrafficChart(title: "Sent", icon: "arrow.up.circle.fill", color: .teal,
                                     samples: samples, rate: \.up, current: current?.up,
                                     total: samples.last?.sent, height: height)
                    }
                    Text("Last 60 seconds · Includes SSH overhead").font(.caption).foregroundStyle(.secondary)
                }.padding(20)
            }
        }.background(Color(nsColor: .windowBackgroundColor))
    }
}

private struct TrafficChart: View {
    let title: LocalizedStringKey
    let icon: String
    let color: Color
    let samples: [SSHTraffic.Sample]
    let rate: KeyPath<SSHTraffic.Sample, Double>
    let current: Double?
    let total: Int64?
    let height: CGFloat

    var body: some View {
        let end = samples.last?.time ?? 0
        VStack(alignment: .leading, spacing: 12) {
            HStack(spacing: 10) {
                Label(title, systemImage: icon).foregroundStyle(color).font(.headline)
                Text(speed(current)).font(.title2.weight(.semibold))
                Spacer()
                if let total { Text(volume(Double(total))).foregroundStyle(.secondary) }
            }.monospacedDigit()
            Chart(samples, id: \.time) { sample in
                let x = sample.time - end
                let y = sample[keyPath: rate]
                AreaMark(x: .value("s", x), y: .value("B/s", y))
                    .foregroundStyle(LinearGradient(colors: [color.opacity(0.35), color.opacity(0.03)],
                                                    startPoint: .top, endPoint: .bottom))
                LineMark(x: .value("s", x), y: .value("B/s", y)).foregroundStyle(color)
            }
            .chartXScale(domain: -60.0...0.0)
            .chartYScale(domain: 0...max(1.0, (samples.map { $0[keyPath: rate] }.max() ?? 0) * 1.1))
            .chartXAxis {
                AxisMarks(values: [-60.0, -45.0, -30.0, -15.0, 0.0]) { point in
                    AxisGridLine()
                    AxisValueLabel { Text("\(Int(point.as(Double.self) ?? 0)) s") }
                }
            }
            .chartYAxis {
                AxisMarks(position: .leading, values: .automatic(desiredCount: 4)) { point in
                    AxisGridLine()
                    AxisValueLabel { Text(speed(point.as(Double.self))) }
                }
            }
            .frame(height: height)
        }
        .padding(16)
        .background(Color(nsColor: .controlBackgroundColor), in: RoundedRectangle(cornerRadius: 14))
    }
}
