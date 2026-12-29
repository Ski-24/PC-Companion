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
    let audio: AudioRemote
    let alerts: IqamaAlerts
    let page: Int
    let visible, demo: Bool
    let openPad, openPower: () -> Void
    @State private var crown = 0.0
    @State private var choosing = false
    @FocusState private var focused: Bool
    private var title: String { ["Volume", "Playback", "Display", "Shortcuts", "Windows", "Power"][page] }

    var body: some View {
        Group {
            if !visible { Color.black }
            else if let panel = deck.panel {
                if page == 1 { playback(panel) }
                else if page == 5 { powerPage(panel) }
                else if page == 2, deck.selected != nil {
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
                            if page == 2 { display(panel) }
                            if page == 3 { shortcuts(panel) }
                            if page == 4 {
                                Text(panel.display ?? "No second display").font(.footnote)
                                if panel.items.isEmpty { Text("No windows to move").font(.caption).foregroundStyle(.secondary) }
                                ForEach(panel.items) { item in action(item) }
                            }
                        }.buttonStyle(PadButtonStyle()).controlSize(.small).padding(.horizontal, 4).padding(.bottom, 14)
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
        .onChange(of: visible) { _, shown in if !shown { choosing = false } }
    }

    private func playback(_ panel: Panel) -> some View {
        GeometryReader { geo in
            let size = min(47, max(30, (geo.size.height - 72) / 3))
            let play = panel.item("play") ?? panel.item("pause")
            let back = panel.item("seekBack") ?? panel.item("previous")
            let forward = panel.item("seekForward") ?? panel.item("next")
            VStack(spacing: 3) {
                HStack(spacing: 5) {
                    Text(demo ? "Demo · Playback" : "Playback").foregroundStyle(accent)
                    if audio.confirmed != nil {
                        Text("\(audio.volume)%").monospacedDigit()
                        if audio.muted { Image(systemName: "speaker.slash.fill").foregroundStyle(.orange) }
                    }
                }.font(.footnote.bold()).lineLimit(1).minimumScaleFactor(0.72)
                VStack(spacing: 0) {
                    direction("plus", "Volume up", size, audio.confirmed != nil) { audio.turn(2) }
                    HStack(spacing: 10) {
                        media(back, back?.id == "seekBack" ? "gobackward.10" : "backward.end.fill", size)
                        media(play, play?.id == "pause" ? "pause.fill" : "play.fill", size, center: true)
                        media(forward, forward?.id == "seekForward" ? "goforward.10" : "forward.end.fill", size)
                    }
                    direction("minus", "Volume down", size, audio.confirmed != nil) { audio.turn(-2) }
                }
                HStack(spacing: 4) {
                    if back?.id == "seekBack", let previous = panel.item("previous") {
                        media(previous, "backward.end.fill", 30)
                    }
                    if panel.item("pad") != nil {
                        Button("Trackpad", action: openPad).buttonStyle(PadButtonStyle())
                    }
                    if forward?.id == "seekForward", let next = panel.item("next") {
                        media(next, "forward.end.fill", 30)
                    }
                }.padding(.horizontal, 14)
            }.frame(maxWidth: .infinity, maxHeight: .infinity)
        }.padding(.bottom, 8).ignoresSafeArea(.container, edges: .bottom).padding(.top, -7)
    }

    private func media(_ item: Choice?, _ symbol: String, _ size: CGFloat, center: Bool = false) -> some View {
        direction(symbol, item?.label ?? "Unavailable", size, item != nil && !deck.busy, center) {
            if let item { deck.perform(item.id) }
        }
    }

    private func direction(_ icon: String, _ label: String, _ size: CGFloat, _ enabled: Bool,
                           _ center: Bool = false, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: icon).font(.system(size: size * 0.45, weight: .semibold))
                .foregroundStyle(center ? Color.black : Color.white)
                .frame(width: size, height: size)
                .background(center ? accent : Color(white: 0.16), in: Circle())
                .contentShape(Rectangle())
        }.buttonStyle(.plain).accessibilityLabel(label).disabled(!enabled).opacity(enabled ? 1 : 0.32)
    }

    private func powerPage(_ panel: Panel) -> some View {
        VStack(spacing: 10) {
            Image(systemName: "power").font(.largeTitle).foregroundStyle(.red)
            Text(demo ? "Demo · Power" : "Power").font(.headline)
            if let shutdown = panel.item("shutdown") {
                Button(shutdown.label, role: .destructive, action: openPower)
                    .tint(.red).disabled(deck.busy)
            } else {
                Text("Allow Shut Down PC in the tray’s Apple Watch settings.")
                    .font(.footnote).multilineTextAlignment(.center)
            }
        }
    }

    @ViewBuilder private func shortcuts(_ panel: Panel) -> some View {
        if let prayer = panel.prayer, let countdown = panel.countdown, !countdown.isEmpty {
            Text(prayer).font(.footnote)
            Text(countdown).font(.title3.monospacedDigit().bold()).foregroundStyle(accent)
        } else { Text(panel.prayer ?? "Prayer unavailable").font(.caption).foregroundStyle(.secondary) }
        if panel.iqama != nil {
            Button { if !demo { alerts.toggle() } } label: {
                HStack {
                    Image(systemName: alerts.enabled ? "bell.fill" : "bell")
                    Text("Iqama alerts")
                    Spacer()
                    Text(alerts.enabled && !demo ? "On" : "Off").foregroundStyle(accent)
                }.font(.footnote).minimumScaleFactor(0.72)
            }
            if !alerts.detail.isEmpty && !demo { Text(alerts.detail).font(.caption2) }
        }
        if let controller = panel.item("controller") { action(controller) }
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
        let displays = panel.items.filter { $0.id.hasPrefix("display.") }
        let controls = panel.items.filter { !$0.id.hasPrefix("display.") }
        let canChoose = displays.count > 1 || displays.first?.on == false
        VStack(spacing: 5) {
            if canChoose && deck.selected == nil {
                Button { choosing.toggle() } label: {
                    HStack {
                        Text(choosing ? "Choose display" : panel.display ?? "Choose display")
                            .lineLimit(2).minimumScaleFactor(0.7)
                        Image(systemName: choosing ? "chevron.up" : "chevron.down")
                    }.font(.footnote.bold()).foregroundStyle(accent)
                }.disabled(deck.busy)
            } else {
                Text(panel.display ?? "Display unavailable").font(.footnote.bold())
                    .lineLimit(2).minimumScaleFactor(0.72).multilineTextAlignment(.center)
            }
            if choosing && canChoose {
                ForEach(displays) { screen in
                    Button {
                        if screen.on != true { deck.perform(screen.id) }
                        choosing = false
                    } label: {
                        HStack {
                            if screen.on == true { Image(systemName: "checkmark").foregroundStyle(accent) }
                            Text(screen.label).lineLimit(2).minimumScaleFactor(0.7)
                        }.font(.footnote)
                    }.disabled(deck.busy)
                }
            } else if let id = deck.selected, let item = panel.item(id), let value = deck.preview ?? item.value {
                Text(item.label).font(.caption).foregroundStyle(.secondary)
                Text(level(id, value)).font(.system(size: 39, weight: .bold, design: .rounded))
                    .foregroundStyle(accent).monospacedDigit()
                Button("Done") { deck.select(id) }.disabled(deck.busy)
            } else {
                ForEach(controls) { item in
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
                if controls.isEmpty { Text("No available controls").font(.caption) }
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
