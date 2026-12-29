import SwiftUI

@main
struct Companion: App {
    var body: some Scene { WindowGroup { RemoteView() } }
}

let accent = Color(red: 0.29, green: 0.93, blue: 0.79)

@MainActor
private struct RemoteView: View {
    @Environment(\.scenePhase) private var phase
    @State private var remote = AudioRemote()
    @State private var deck = Deck()
    @State private var alerts = IqamaAlerts()
    @State private var switching = false
    @State private var link: ControlLink?
    @State private var page = 0
    @State private var pad = false
    @State private var power = false
    @State private var settings = false
    @State private var offeredSetup = false
    @State private var saved: Pairing?
    @State private var failure: RemoteError?
    @State private var crown = 0.0
    @AppStorage("crownGain") private var crownGain = 2
    @FocusState private var focused: Bool
    #if DEBUG && targetEnvironment(simulator)
    @State private var demo: SimulatedPC? = CommandLine.arguments.contains("--fake-pc") ? SimulatedPC() : nil
    #endif

    private var simulated: Bool {
        #if DEBUG && targetEnvironment(simulator)
        return demo != nil
        #else
        return false
        #endif
    }

    private var active: Bool { phase == .active && !settings }

    private var pages: some View {
        TabView(selection: $page) {
            volume.tag(0)
            ForEach(1...5, id: \.self) { index in
                ControlPage(deck: deck, audio: remote, alerts: alerts, page: index, visible: page == index && active,
                    demo: simulated, openPad: { pad = true }, openPower: { power = true })
                    .tag(index)
            }
        }
        .tabViewStyle(.page(indexDisplayMode: .never))
        .overlay(alignment: .topLeading) {
            HStack(spacing: 4) {
                ForEach(0...5, id: \.self) { i in
                    Capsule().fill(i == page ? accent : Color.gray.opacity(0.6))
                        .frame(width: i == page ? 10 : 4, height: 4)
                }
            }.offset(x: 23, y: -18).allowsHitTesting(false).accessibilityHidden(true)
        }
        .background(.black)
    }

    var body: some View {
        Group {
            if pad, let link {
                TouchSurface(link: link, simulated: simulated) { pad = false }
            } else { pages }
        }
        .sheet(isPresented: $power, onDismiss: { deck.closePower(); deck.refresh() }) {
            PowerSheet(deck: deck, simulated: simulated)
        }
        .onChange(of: deck.panel?.iqama) { _, plan in
            if let plan, !simulated { alerts.update(plan) }
        }
        .onChange(of: deck.accessLost) { _, lost in
            if lost && !simulated { alerts.disable() }
        }
        .onChange(of: deck.busy) { _, busy in
            if switching && !busy {
                switching = false
                if active && page == 0 { remote.connect(link) }
            }
        }
        .onChange(of: page) { _, _ in
            if active { updatePage() }
        }
        .onChange(of: pad) { _, showing in
            if !showing && active { updatePage() }
        }
        .onChange(of: phase) { _, next in
            if next != .active { power = false; pad = false }
        }
        .onChange(of: active, initial: true) { _, enabled in
            if enabled { activate() }
            else { remote.connect(nil); deck.open(nil, "") }
        }
        .task(id: active) {
            guard active else { return }
            while !Task.isCancelled {
                do { try await Task.sleep(for: .milliseconds(1500)) } catch { return }
                if pad { continue }
                if page <= 1 && !switching { remote.refresh() }
                deck.refresh()
            }
        }
        .sheet(isPresented: $settings) { preferences }
    }

    private var volume: some View {
        Group {
            if switching { ProgressView("Switching…") }
            else if let state = remote.confirmed {
                controls(state)
                    .focusable()
                    .focused($focused)
                    .digitalCrownRotation($crown, from: -10000, through: 10000, by: 1,
                                          sensitivity: .high, isContinuous: false, isHapticFeedbackEnabled: true)
                    .onChange(of: crown) { old, new in remote.turn(new - old, gain: crownGain) }
                    .onAppear { focused = true }
            } else if let problem = failure ?? remote.error {
                VStack(spacing: 9) {
                    Image(systemName: "wifi.exclamationmark").foregroundStyle(.orange)
                    Text(problem.localizedDescription).font(.footnote).multilineTextAlignment(.center)
                    Button("PC settings") { settings = true }.tint(accent)
                }
            } else {
                ProgressView("Connecting…")
            }
        }
        .containerBackground(.black, for: .navigation)
    }

    @ViewBuilder private var preferences: some View {
            #if DEBUG && targetEnvironment(simulator)
            if let demo {
                List {
                    Text("Simulated PC").foregroundStyle(accent)
                    CrownSpeed()
                    Button("Swap output") { demo.swap(); settings = false }
                    Button(demo.online ? "Disconnect" : "Reconnect") {
                        demo.online.toggle()
                        settings = false
                    }
                }
            } else {
                PairView(existing: saved)
            }
            #else
            PairView(existing: saved)
            #endif
    }

    private func updatePage() {
        focused = page == 0
        switching = false
        remote.connect(page <= 1 ? link : nil)
        let route = page == 2 ? "display" : page == 4 ? "windows" : "controls"
        deck.open(link, route)
    }

    private func activate() {
        failure = nil
        link = nil
        #if DEBUG && targetEnvironment(simulator)
        if let demo {
            link = demo
            if let arg = CommandLine.arguments.first(where: { $0.hasPrefix("--page=") }),
               let initial = Int(arg.dropFirst(7)), (1...5).contains(initial) { page = initial }
            updatePage()
            if CommandLine.arguments.contains("--pad") { pad = true }
            return
        }
        #endif
        do {
            let previous = saved
            saved = try Keychain.load()
            if let previous, previous.token != saved?.token { alerts.disable() }
            guard let saved else {
                failure = .unpaired
                if !offeredSetup {
                    offeredSetup = true
                    settings = true
                }
                return
            }
            link = try HTTPS(saved)
            updatePage()
        } catch { failure = error as? RemoteError ?? .storage }
    }

    private func controls(_ state: AudioState) -> some View {
        GeometryReader { bounds in
            let height = bounds.size.height - 14
            let canSwitch = deck.panel?.item("cycle") != nil
            let tint = remote.muted ? Color.orange : accent
            VStack(spacing: 0) {
                Button { settings = true } label: {
                    HStack(spacing: 5) {
                        Circle().fill(accent).frame(width: 6, height: 6)
                        Text(simulated ? "Simulated PC" : "Connected")
                        Image(systemName: "chevron.down").font(.system(size: 10, weight: .bold))
                    }
                    .font(.system(size: 13, weight: .medium, design: .rounded))
                    .foregroundStyle(.secondary)
                    .frame(maxWidth: .infinity, minHeight: 24)
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .accessibilityHint("PC settings")
                Text(state.name)
                    .font(.system(.headline, design: .rounded))
                    .lineLimit(1).minimumScaleFactor(0.65).truncationMode(.middle)
                    .padding(.horizontal, 4)
                if canSwitch {
                    Button {
                        deck.perform("cycle")
                        if deck.busy {
                            switching = true
                            remote.connect(nil)
                        }
                    } label: {
                        Label("Switch output", systemImage: "arrow.left.arrow.right")
                            .font(.system(size: 13, weight: .semibold, design: .rounded))
                            .foregroundStyle(accent)
                            .frame(maxWidth: .infinity, minHeight: 28)
                            .contentShape(Rectangle())
                    }.buttonStyle(.plain).disabled(deck.busy)
                }
                Spacer(minLength: 0)
                HStack(alignment: .firstTextBaseline, spacing: 1) {
                    Text("\(remote.volume)").monospacedDigit()
                        .font(.system(size: height * (canSwitch ? 0.265 : 0.34), weight: .semibold, design: .rounded))
                    Text("%").foregroundStyle(tint)
                        .font(.system(size: height * 0.125, weight: .semibold, design: .rounded))
                }
                .lineLimit(1).minimumScaleFactor(0.65)
                .accessibilityElement(children: .ignore)
                .accessibilityLabel("Volume \(remote.volume) percent")
                .accessibilityAdjustableAction { direction in remote.turn(direction == .increment ? 1 : -1) }
                HStack(spacing: 3) {
                    ForEach(0..<25, id: \.self) { index in
                        Capsule()
                            .fill(Double(index) < Double(remote.volume) / 4 ? tint : Color(white: 0.22))
                            .frame(height: index.isMultiple(of: 6) ? 14 : 9)
                    }
                }
                .padding(.horizontal, 12).accessibilityHidden(true)
                Spacer(minLength: 4)
                Button { remote.toggleMute() } label: {
                    Label(remote.muted ? "Unmute" : "Mute", systemImage: remote.muted ? "speaker.slash.fill" : "speaker.wave.2.fill")
                        .font(.system(.headline, design: .rounded))
                        .foregroundStyle(tint)
                        .frame(maxWidth: .infinity, minHeight: max(35, height * 0.20))
                        .background(tint.opacity(0.18), in: Capsule())
                }
                .buttonStyle(.plain)
                .accessibilityValue(remote.muted ? "Muted" : "Sound on")
                .padding(.horizontal, 11)
                .padding(.bottom, 7)
            }
            .frame(width: bounds.size.width, height: height)
        }
        .ignoresSafeArea(.container, edges: .bottom)
        .padding(.top, -7)
    }
}
