import SwiftUI

@MainActor struct TouchSurface: View {
    let link: ControlLink
    let simulated: Bool
    let dismiss: () -> Void
    @Environment(\.scenePhase) private var phase
    @State private var pad = PadClient()
    @State private var last = CGSize.zero
    @State private var moved = false
    @State private var scroll = 0.0
    @State private var scrollRemainder = 0.0
    @AppStorage("pointerGain") private var speed = 4
    @FocusState private var focused: Bool

    var body: some View {
        VStack(spacing: 5) {
            HStack {
                Button("\(speed)×") { speed = speed >= 8 ? 2 : speed + 2 }
                    .accessibilityLabel("Pointer speed, \(speed) times")
                Button("Done") { pad.stop(); dismiss() }
            }.buttonStyle(PadButtonStyle()).padding(.horizontal, 12)
            if pad.ready {
                RoundedRectangle(cornerRadius: 18).fill(accent.opacity(pad.dragging ? 0.28 : 0.09))
                    .overlay {
                        VStack(spacing: 3) {
                            Image(systemName: pad.dragging ? "hand.draw.fill" : "cursorarrow")
                            Text(simulated ? "Simulated PC" : pad.dragging ? "Drag" : "Tap or slide")
                                .font(.caption)
                        }.foregroundStyle(accent).allowsHitTesting(false)
                    }
                    .contentShape(Rectangle())
                    .gesture(DragGesture(minimumDistance: 0, coordinateSpace: .local)
                        .onChanged { point in
                            let now = point.translation
                            guard moved || abs(now.width) + abs(now.height) >= 3 else { return }
                            moved = true
                            pad.move(now.width - last.width, now.height - last.height, gain: Double(speed))
                            last = now
                        }
                        .onEnded { point in
                            if moved {
                                pad.move(point.translation.width - last.width,
                                         point.translation.height - last.height, gain: Double(speed))
                            }
                            if pad.dragging { pad.send("up") }
                            else if !moved { pad.send("click") }
                            last = .zero
                            moved = false
                        })
                    .focusable().focused($focused)
                    .digitalCrownRotation($scroll, from: -10000, through: 10000, by: 1,
                                          sensitivity: .medium, isContinuous: false, isHapticFeedbackEnabled: false)
                    .onChange(of: scroll) { a,b in
                        guard pad.ready else { return }
                        let accumulated = min(10, max(-10, scrollRemainder + (b - a)))
                        let ticks = Int(accumulated)
                        scrollRemainder = accumulated - Double(ticks)
                        if ticks != 0 { pad.send("scroll", y: ticks * 120) }
                    }
                    .onAppear { scrollRemainder = 0; focused = true }
                HStack {
                    Button(pad.dragging ? "Release" : "Drag") { pad.send(pad.dragging ? "up" : "down") }
                        .foregroundStyle(pad.dragging ? .orange : accent)
                    Button("Right") { pad.send("right") }.disabled(pad.dragging)
                }.buttonStyle(PadButtonStyle()).padding(.horizontal, 10)
            } else if let issue = pad.problem {
                Text(issue).font(.caption)
                Button("Reconnect") { moved = false; last = .zero; pad.start(link) }
            } else { ProgressView() }
        }
        .padding(.bottom, 8)
        .ignoresSafeArea(.container, edges: .bottom)
        .onAppear { pad.start(link) }
        .onDisappear { pad.stop() }
        .onChange(of: pad.ready) { _, ready in
            if !ready { moved = false; last = .zero; scrollRemainder = 0 }
        }
        .onChange(of: phase) { _, next in if next != .active { pad.stop(); dismiss() } }
    }
}

struct PadButtonStyle: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .font(.system(size: 15, weight: .semibold, design: .rounded))
            .lineLimit(1).minimumScaleFactor(0.75)
            .padding(.horizontal, 6)
            .frame(maxWidth: .infinity, minHeight: 36)
            .background(Color.white.opacity(configuration.isPressed ? 0.32 : 0.15), in: Capsule())
            .contentShape(Capsule())
    }
}
