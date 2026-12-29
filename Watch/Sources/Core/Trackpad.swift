import Foundation
import Observation

struct PadEvent: Codable {
    let ticket, action: String
    let x, y: Int
    var sequence: Int?
}

struct MotionQueue {
    struct Event: Equatable {
        let action: String
        var x: Int = 0, y: Int = 0
    }
    private var events: [Event] = []
    var startsWithMove: Bool { events.first?.action == "move" }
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
    @ObservationIgnored private var cadence: Task<Void, Never>?
    @ObservationIgnored private var nextMove = ContinuousClock.now
    @ObservationIgnored private var pacing: Duration = .milliseconds(16)
    @ObservationIgnored private var renewing = false
    @ObservationIgnored private var epoch = 0
    @ObservationIgnored private var last = ContinuousClock.now
    @ObservationIgnored private var motion: [Int: Task<Void, Never>] = [:]
    @ObservationIgnored private var window = 1
    @ObservationIgnored private var next = 1
    @ObservationIgnored private var rx = 0.0
    @ObservationIgnored private var ry = 0.0

    func start(_ client: ControlLink) {
        stop()
        problem = nil
        open(client, attempt: 0)
    }

    private func open(_ client: ControlLink, attempt: Int) {
        link = client
        let current = epoch
        worker = Task {
            do {
                if attempt > 0 { try await Task.sleep(for: .milliseconds(attempt == 1 ? 120 : 550)) }
                try Task.checkCancellation()
                let data = try await client.exchange("pad", nil)
                guard current == epoch else { return }
                accept(try JSONDecoder().decode(Receipt.self, from: data))
                last = .now
                nextMove = .now
                pacing = .milliseconds(16)
                ready = true
                worker = nil
                heartbeat = Task {
                    while epoch == current && !Task.isCancelled {
                        do { try await Task.sleep(for: .milliseconds(350)) } catch { return }
                        guard current == epoch else { return }
                        let idle = renewing && queue.empty && !dragging
                        if last.duration(to: .now) > .milliseconds(idle ? 2300 : 950) { interrupt(); return }
                        if worker == nil && motion.isEmpty && queue.empty && last.duration(to: .now) > .milliseconds(250) { send("keep") }
                    }
                }
            } catch { if epoch == current { interrupt(error, attempt: attempt) } }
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
        guard ready else { return }
        guard last.duration(to: .now) < .milliseconds(950), queue.append(.init(action: action, x: x, y: y))
        else { interrupt(); return }
        if action == "down" || action == "up" { dragging = action == "down" }
        pump()
    }

    private func accept(_ receipt: Receipt) {
        ticket = receipt.ticket
        next = 1
        window = min(3, max(1, receipt.motionWindow ?? 1))
    }

    private func pump() {
        guard ready, worker == nil, let link, let token = ticket else { return }
        let current = epoch
        // New PCs accept a bounded number of independent moves. Older ones
        // continue to use one rotating receipt per event.
        while window > 1 && queue.startsWithMove {
            if let oldest = motion.keys.min(), next - oldest >= window { return }
            // Coalesce touch samples between sends instead of filling all
            // three slots at once, then waiting for a burst of responses.
            if cadence != nil { return }
            if nextMove > .now {
                let due = nextMove
                cadence = Task {
                    do { try await Task.sleep(until: due, clock: .continuous) } catch { return }
                    guard current == epoch else { return }
                    cadence = nil
                    pump()
                }
                return
            }
            guard let e = queue.pop() else { break }
            nextMove = .now + pacing
            let seq = next
            next += 1
            let event = PadEvent(ticket: token, action: e.action, x: e.x, y: e.y, sequence: seq)
            motion[seq] = Task {
                do {
                    let sent = ContinuousClock.now
                    let receipt = try await exchange(event, link)
                    guard current == epoch else { return }
                    // Aim for one display frame on fast links. Space reports
                    // farther apart on slower routes to avoid filling all slots.
                    let measured = min(Duration.milliseconds(24), max(.milliseconds(16), sent.duration(to: .now) / window))
                    pacing = (pacing * 2 + measured) / 3
                    guard receipt.ticket == token else { throw PanelError.stale }
                    motion[seq] = nil
                    last = .now
                    pump()
                } catch { if current == epoch { interrupt(error) } }
            }
        }
        // Never let a button, wheel or keep-alive pass an unconfirmed move.
        guard motion.isEmpty, let e = queue.pop() else { return }
        let event = PadEvent(ticket: token, action: e.action, x: e.x, y: e.y)
        renewing = e.action == "keep" && !dragging
        worker = Task {
            do {
                let receipt = try await exchange(event, link)
                guard current == epoch else { return }
                guard receipt.ticket != token else { throw PanelError.stale }
                renewing = false
                accept(receipt)
                last = .now
                worker = nil
                pump()
            } catch { if current == epoch { interrupt(error) } }
        }
    }

    private func exchange(_ event: PadEvent, _ link: ControlLink) async throws -> Receipt {
        try Task.checkCancellation()
        let start = ContinuousClock.now
        let data = try await link.exchange("pad", JSONEncoder().encode(event))
        let idle = event.action == "keep" && renewing && queue.empty && !dragging
        guard start.duration(to: .now) < .milliseconds(idle ? 1900 : 950) else { throw RemoteError.offline }
        return try JSONDecoder().decode(Receipt.self, from: data)
    }

    private func interrupt(_ error: Error = RemoteError.offline, attempt: Int = 0) {
        let client = link
        stop()
        // Retry only the session handshake. A lost reply never replays an
        // input, and permission, identity and pairing failures stay visible.
        let transient = (error as? RemoteError) == .offline || (error as? PanelError) == .stale
        if transient, attempt < 2, let client { open(client, attempt: attempt + 1) }
        else { problem = error.localizedDescription }
    }

    func stop() {
        epoch += 1
        heartbeat?.cancel()
        worker?.cancel()
        cadence?.cancel()
        cadence = nil
        renewing = false
        for task in motion.values { task.cancel() }
        motion.removeAll()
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
