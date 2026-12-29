import SwiftUI

struct CrownSpeed: View {
    @AppStorage("crownGain") private var speed = 2
    var body: some View {
        Button { speed = speed >= 3 ? 1 : speed + 1 } label: {
            VStack(spacing: 2) {
                Text("Crown speed").font(.caption)
                Text(speed == 1 ? "Fine" : speed == 3 ? "Fast" : "Normal")
                    .foregroundStyle(accent).bold()
            }
        }
    }
}

@MainActor struct ControlPage: View {
    let deck: Deck
    let page: Int
    let visible, demo: Bool
    let openPad, openPower, switched: () -> Void
    @State private var crown = 0.0
    @State private var cycling = false
    @FocusState private var focused: Bool
    private var title: String { ["Volume", "Playback", "Display", "Shortcuts", "Windows"][page] }

    var body: some View {
        Group {
            if !visible { Color.black }
            else if let panel = deck.panel {
                if page == 2, deck.selected != nil {
                    display(panel)
                        .focusable().focused($focused)
                        .digitalCrownRotation($crown, from: -10000, through: 10000, by: 1,
                                              sensitivity: .high, isContinuous: false, isHapticFeedbackEnabled: true)
                        .onChange(of: crown) { a, b in deck.turn(b - a) }
                        .onAppear { focused = true }
                } else {
                    ScrollView {
                        VStack(spacing: 6) {
                            HStack {
                                Text(demo ? "Demo · " + title : title)
                                    .font(.headline).foregroundStyle(accent).lineLimit(1).minimumScaleFactor(0.7)
                                if deck.busy { ProgressView().controlSize(.mini) }
                            }
                            if page == 1 { playback(panel).buttonStyle(PadButtonStyle()) }
                            if page == 2 { display(panel) }
                            if page == 3 { shortcuts(panel) }
                            if page == 4 {
                                Text(panel.display ?? "No second display").font(.footnote)
                                if panel.items.isEmpty { Text("No windows to move").font(.caption).foregroundStyle(.secondary) }
                                ForEach(panel.items) { item in action(item) }
                            }
                        }.controlSize(.small).padding(.horizontal, 4).padding(.bottom, 14)
                    }
                }
            } else if let error = deck.error {
                ScrollView {
                    Text(demo ? "Simulated PC" : title).foregroundStyle(accent)
                    Text(error).font(.footnote).multilineTextAlignment(.center)
                    Button("Refresh") { deck.refresh() }.tint(accent)
                }
            } else { ProgressView() }
        }
        .onChange(of: deck.busy) { _, busy in
            if !busy && cycling {
                cycling = false
                if visible && deck.panel != nil { switched() }
            }
        }
        .onChange(of: visible) { _, on in if !on { cycling = false } }
    }

    @ViewBuilder private func playback(_ panel: Panel) -> some View {
        let media = panel.items.filter { ["previous","play","pause","next"].contains($0.id) }
        if !media.isEmpty {
            HStack(spacing: 4) {
                ForEach(media) { item in
                    Button { deck.perform(item.id) } label: {
                        Image(systemName: item.id == "previous" ? "backward.end.fill" :
                            item.id == "next" ? "forward.end.fill" : item.id + ".fill")
                            .frame(maxWidth: .infinity, minHeight: 24)
                    }.accessibilityLabel(item.label)
                }
            }.disabled(deck.busy)
        } else { Text("No active media controls").font(.caption).foregroundStyle(.secondary) }
        if let cycle = panel.item("cycle") {
            Button {
                deck.perform(cycle.id)
                cycling = deck.busy
            } label: { Label(cycle.label, systemImage: "hifispeaker.2").minimumScaleFactor(0.73) }
                .foregroundStyle(accent).disabled(deck.busy)
        } else {
            Text("Set up two outputs in PC Companion.").font(.caption)
        }
        if let pad = panel.item("pad") {
            Button(action: openPad) { Label(pad.label, systemImage: "cursorarrow.motionlines") }
                .disabled(deck.busy)
        }
    }

    @ViewBuilder private func shortcuts(_ panel: Panel) -> some View {
        if let prayer = panel.prayer, let countdown = panel.countdown, !countdown.isEmpty {
            Text(prayer).font(.footnote)
            Text(countdown).font(.title3.monospacedDigit().bold()).foregroundStyle(accent)
        } else { Text(panel.prayer ?? "Prayer unavailable").font(.caption).foregroundStyle(.secondary) }
        ForEach(panel.items.filter { ["controller","couch","morning"].contains($0.id) }) { item in
            action(item)
        }
        if let shutdown = panel.item("shutdown") {
            Divider().padding(.vertical, 10)
            Button(action: openPower) {
                Label(shutdown.label, systemImage: "power").font(.footnote)
            }.tint(.red).disabled(deck.busy)
        }
    }

    private func action(_ item: Choice) -> some View {
        Button { deck.perform(item.id) } label: {
            HStack {
                Text(item.label).font(.footnote).lineLimit(2).minimumScaleFactor(0.72)
                if let on = item.on {
                    Spacer()
                    Text(on ? "On" : "Off").font(.caption.bold()).foregroundStyle(on ? accent : .secondary)
                }
            }.frame(maxWidth: .infinity)
        }.disabled(deck.busy)
    }

    @ViewBuilder private func display(_ panel: Panel) -> some View {
        VStack(spacing: 5) {
            Text(panel.display ?? "Display unavailable").font(.footnote.bold())
                .lineLimit(2).minimumScaleFactor(0.72).multilineTextAlignment(.center)
            if let id = deck.selected, let item = panel.item(id), let value = deck.preview ?? item.value {
                Text(item.label).font(.caption).foregroundStyle(.secondary)
                Text(level(id, value)).font(.system(size: 39, weight: .bold, design: .rounded))
                    .foregroundStyle(accent).monospacedDigit()
                Button("Done") { deck.select(id) }.disabled(deck.busy)
            } else {
                ForEach(panel.items) { item in
                    if let value = item.value {
                        Button { deck.select(item.id) } label: {
                            HStack {
                                Text(item.label)
                                Spacer()
                                Text(level(item.id, value)).bold().foregroundStyle(accent)
                            }.font(.footnote).minimumScaleFactor(0.68)
                        }.disabled(deck.busy)
                    } else { action(item) }
                }
                if panel.items.isEmpty { Text("No available controls").font(.caption) }
            }
        }
    }

    private func level(_ id: String, _ value: Int) -> String {
        id == "sdr" ? String(format: "%.1f", Double(value)/10) : "\(value)%"
    }
}

@MainActor struct PowerSheet: View {
    let deck: Deck
    let simulated: Bool
    @Environment(\.dismiss) private var dismiss
    @Environment(\.scenePhase) private var phase
    @State private var pressing = false

    var body: some View {
        VStack(spacing: 5) {
            Text(simulated ? "Simulation" : "Shut Down PC").font(.headline)
            if deck.sent { Text("Request sent") }
            else if deck.busy { ProgressView() }
            else if deck.arm != nil {
                Text("Close Windows now?").font(.footnote)
                Button("Shut Down PC", role: .destructive) {
                    if phase == .active { deck.confirm() }
                }.tint(.red)
            } else if let error = deck.error {
                Text(error).font(.footnote)
            } else {
                Label("Hold 2 seconds", systemImage: "power")
                    .font(.footnote.bold()).frame(maxWidth: .infinity, minHeight: 48)
                    .background(.red.opacity(pressing ? 0.7 : 0.28), in: Capsule())
                    .contentShape(Capsule())
                    .onLongPressGesture(minimumDuration: 2, maximumDistance: 12) {
                        if phase == .active { deck.prepare() }
                    } onPressingChanged: { pressing = $0 }
            }
            Button(deck.sent ? "Done" : "Cancel") { deck.closePower(); dismiss() }
        }
        .onChange(of: phase) { _, next in
            if next != .active { deck.closePower(); dismiss() }
        }
        .onDisappear { deck.closePower() }
    }
}
