import Foundation
import Observation

struct PadEvent: Codable {
    let ticket, action: String
    let x, y: Int
}

struct MotionQueue {
    struct Event: Equatable {
        let action: String
        var x: Int = 0, y: Int = 0
    }
    private var events: [Event] = []
    var empty: Bool { events.isEmpty }

    // Sum adjacent relative deltas. Never merge movement through a click.
    mutating func append(_ event: Event) -> Bool {
        if events.last?.action == event.action && ["move", "scroll"].contains(event.action) {
            events[events.count-1].x += event.x
            events[events.count-1].y += event.y
        } else {
            guard events.count < 32 else { return false }
            events.append(event)
        }
        return true
    }

    mutating func pop() -> Event? {
        guard var first = events.first else { return nil }
        first.x = max(-2048, min(2048, first.x))
        first.y = max(-2048, min(2048, first.y))
        events[0].x -= first.x
        events[0].y -= first.y
        if events[0].x == 0 && events[0].y == 0 { events.removeFirst() }
        return first
    }
}

@MainActor @Observable final class PadClient {
    private(set) var ready = false
    private(set) var dragging = false
    private(set) var problem: String?
    @ObservationIgnored private var link: ControlLink?
    @ObservationIgnored private var ticket: String?
    @ObservationIgnored private var queue = MotionQueue()
    @ObservationIgnored private var worker: Task<Void, Never>?
    @ObservationIgnored private var heartbeat: Task<Void, Never>?
    @ObservationIgnored private var epoch = 0
    @ObservationIgnored private var last = ContinuousClock.now
    @ObservationIgnored private var rx = 0.0
    @ObservationIgnored private var ry = 0.0

    func start(_ client: ControlLink) {
        stop()
        problem = nil
        link = client
        let current = epoch
        worker = Task {
            do {
                let data = try await client.exchange("pad", nil)
                guard current == epoch else { return }
                ticket = try JSONDecoder().decode(Receipt.self, from: data).ticket
                last = .now
                ready = true
                worker = nil
                heartbeat = Task {
                    while epoch == current && !Task.isCancelled {
                        do { try await Task.sleep(for: .milliseconds(350)) } catch { return }
                        guard current == epoch else { return }
                        if last.duration(to: .now) > .milliseconds(950) { interrupt(); return }
                        if worker == nil { send("keep") }
                    }
                }
            } catch { if epoch == current { interrupt(error) } }
        }
    }

    func move(_ x: Double, _ y: Double, gain: Double) {
        guard ready, x.isFinite, y.isFinite, abs(x) < 1024, abs(y) < 1024 else { return }
        rx += x * max(1, min(12, gain))
        ry += y * max(1, min(12, gain))
        let dx = Int(rx), dy = Int(ry)
        rx -= Double(dx)
        ry -= Double(dy)
        if dx != 0 || dy != 0 { send("move", x: dx, y: dy) }
    }

    func send(_ action: String, x: Int = 0, y: Int = 0) {
        guard ready, let link else { return }
        guard last.duration(to: .now) < .milliseconds(950), queue.append(.init(action: action, x: x, y: y))
        else { interrupt(); return }
        if action == "down" || action == "up" { dragging = action == "down" }
        guard worker == nil else { return }
        let current = epoch
        worker = Task {
            do {
                while epoch == current, let token = ticket, let event = queue.pop() {
                    let input = PadEvent(ticket: token, action: event.action, x: event.x, y: event.y)
                    let data = try await link.exchange("pad", JSONEncoder().encode(input))
                    guard epoch == current else { return }
                    ticket = try JSONDecoder().decode(Receipt.self, from: data).ticket
                    guard last.duration(to: .now) < .milliseconds(950) else { interrupt(); return }
                    last = .now
                }
                if epoch == current { worker = nil }
            } catch { if current == epoch { interrupt(error) } }
        }
    }

    private func interrupt(_ error: Error = RemoteError.offline) {
        problem = error.localizedDescription
        stop()
    }

    func stop() {
        epoch += 1
        heartbeat?.cancel()
        worker?.cancel()
        worker = nil
        heartbeat = nil
        ready = false
        dragging = false
        queue = MotionQueue()
        rx = 0
        ry = 0
        if let link, let ticket {
            let close = PadEvent(ticket: ticket, action: "close", x: 0, y: 0)
            Task { _ = try? await link.exchange("pad", JSONEncoder().encode(close)) }
        }
        ticket = nil
        link = nil
    }
}
