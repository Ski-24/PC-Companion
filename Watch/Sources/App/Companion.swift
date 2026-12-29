import SwiftUI

@main
struct Companion: App {
    var body: some Scene { WindowGroup { RemoteView() } }
}

private let accent = Color(red: 0.29, green: 0.93, blue: 0.79)

@MainActor
private struct RemoteView: View {
    @Environment(\.scenePhase) private var phase
    @State private var remote = AudioRemote()
    @State private var settings = false
    @State private var offeredSetup = false
    @State private var saved: Pairing?
    @State private var failure: RemoteError?
    @State private var crown = 0.0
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

    var body: some View {
        Group {
            if let state = remote.confirmed {
                controls(state)
                    .focusable()
                    .focused($focused)
                    .digitalCrownRotation($crown, from: -10000, through: 10000, by: 1,
                                          sensitivity: .low, isContinuous: false, isHapticFeedbackEnabled: true)
                    .onChange(of: crown) { old, new in remote.turn(new - old) }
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
        .sheet(isPresented: $settings) {
            #if DEBUG && targetEnvironment(simulator)
            if let demo {
                List {
                    Text("Simulated PC").foregroundStyle(accent)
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
        .onChange(of: active, initial: true) { _, enabled in
            if enabled { activate() } else { remote.connect(nil) }
        }
        .task(id: active) {
            guard active else { return }
            while !Task.isCancelled {
                do { try await Task.sleep(for: .milliseconds(1500)) } catch { return }
                remote.refresh()
            }
        }
    }

    private func activate() {
        failure = nil
        #if DEBUG && targetEnvironment(simulator)
        if let demo {
            remote.connect(demo)
            return
        }
        #endif
        do {
            saved = try Keychain.load()
            guard let saved else {
                failure = .unpaired
                if !offeredSetup {
                    offeredSetup = true
                    settings = true
                }
                return
            }
            remote.connect(try HTTPS(saved))
        } catch { failure = error as? RemoteError ?? .storage }
    }

    private func controls(_ state: AudioState) -> some View {
        GeometryReader { bounds in
            let height = bounds.size.height - 17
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
                    .frame(maxWidth: .infinity, minHeight: 29)
                    .contentShape(Rectangle())
                }
                .buttonStyle(.plain)
                .accessibilityHint("PC settings")
                Text(state.name)
                    .font(.system(.headline, design: .rounded))
                    .lineLimit(1).minimumScaleFactor(0.65).truncationMode(.middle)
                    .padding(.horizontal, 4)
                Spacer(minLength: 1)
                HStack(alignment: .firstTextBaseline, spacing: 1) {
                    Text("\(remote.volume)").monospacedDigit()
                        .font(.system(size: height * 0.34, weight: .semibold, design: .rounded))
                    Text("%").foregroundStyle(tint)
                        .font(.system(size: height * 0.15, weight: .semibold, design: .rounded))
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
                Spacer(minLength: 7)
                Button { remote.toggleMute() } label: {
                    Label(remote.muted ? "Unmute" : "Mute", systemImage: remote.muted ? "speaker.slash.fill" : "speaker.wave.2.fill")
                        .font(.system(.headline, design: .rounded))
                        .foregroundStyle(tint)
                        .frame(maxWidth: .infinity, minHeight: max(40, height * 0.218))
                        .background(tint.opacity(0.18), in: Capsule())
                }
                .buttonStyle(.plain)
                .accessibilityValue(remote.muted ? "Muted" : "Sound on")
                .padding(.horizontal, 11)
            }
            .frame(width: bounds.size.width, height: height)
        }
        .ignoresSafeArea(.container, edges: .bottom)
        .padding(.top, -7)
    }
}
