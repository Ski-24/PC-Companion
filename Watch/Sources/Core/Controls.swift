import Foundation
import Observation

struct Choice: Codable, Identifiable, Equatable, Sendable {
    let id, label: String
    var on: Bool?
    var value, min, max: Int?
    var target: String?
}

struct Panel: Codable, Sendable {
    var items: [Choice]
    var display, prayer, countdown: String?
    var ticket: String
    var iqama: IqamaPlan?
    func item(_ id: String) -> Choice? { items.first { $0.id == id } }
}

struct IqamaPlan: Codable, Equatable, Sendable {
    struct Alert: Codable, Equatable, Sendable {
        let name: String
        let at: Int64
        var id: String { "iqama.\(at)" }
    }
    let enabled: Bool
    let times: [Alert]

    func upcoming(now: Date) -> [Alert] {
        guard enabled else { return [] }
        var seen = Set<Int64>()
        let start = Int64(now.timeIntervalSince1970)
        return Array(times.sorted { $0.at < $1.at }.filter {
            $0.at > start && $0.at <= start + 50 * 3600 && !$0.name.isEmpty &&
                $0.name.count <= 80 && seen.insert($0.at).inserted
        }.prefix(16))
    }
}

struct Selection: Codable {
    let ticket, id: String
    let target: String?
    let value: Int?
}

struct Receipt: Codable {
    let ticket: String
    var motionWindow: Int?
}
struct PowerRequest: Codable { let action, ticket: String }

enum PanelError: LocalizedError {
    case upgrade, permission, stale, unavailable
    var errorDescription: String? {
        switch self {
        case .upgrade: return "Update PC Companion on Windows to use these pages."
        case .permission: return "On your PC, select this Watch and allow controls and trackpad."
        case .stale: return "PC state changed. Try again."
        case .unavailable: return "Control unavailable. Check your PC."
        }
    }
}

@MainActor protocol ControlLink: AudioTransport {
    func exchange(_ route: String, _ body: Data?) async throws -> Data
}

extension ControlLink {
    func panel(_ page: String) async throws -> Panel {
        try JSONDecoder().decode(Panel.self, from: await exchange(page, nil))
    }
    func change(_ selection: Selection) async throws -> Panel {
        let data = try await exchange("control", JSONEncoder().encode(selection))
        return try JSONDecoder().decode(Panel.self, from: data)
    }
    func power(_ action: String, ticket: String) async throws -> String? {
        let data = try await exchange("power", JSONEncoder().encode(PowerRequest(action: action, ticket: ticket)))
        if action != "prepare" { return nil }
        return try JSONDecoder().decode(Receipt.self, from: data).ticket
    }
}

// A page has one worker. Buttons never queue. Only absolute edits to the same
// selected slider may replace pending edits, and only on the original display.
@MainActor @Observable final class Deck {
    private(set) var panel: Panel?
    private(set) var error: String?
    private(set) var busy = false
    private(set) var selected: String?
    private(set) var preview: Int?
    private(set) var arm: String?
    private(set) var sent = false
    private(set) var accessLost = false
    @ObservationIgnored private var link: ControlLink?
    @ObservationIgnored private var route = ""
    @ObservationIgnored private var work: Task<Void,Never>?
    @ObservationIgnored private var expiry: Task<Void,Never>?
    @ObservationIgnored private var epoch = 0
    @ObservationIgnored private var queued: Int?
    @ObservationIgnored private var editing = false
    @ObservationIgnored private var fraction = 0.0
    @ObservationIgnored private var received = ContinuousClock.now

    func open(_ link: ControlLink?, _ route: String) {
        closePower()
        self.link = link
        self.route = route
        panel = nil
        error = nil
        selected = nil
        sent = false
        refresh()
    }

    private func resetInput() {
        queued = nil
        preview = nil
        editing = false
        fraction = 0
    }

    func refresh() {
        guard work == nil, let link, !route.isEmpty, !sent, arm == nil else { return }
        let current = epoch, page = route
        work = Task {
            do {
                let next = try await link.panel(page)
                guard current == epoch else { return }
                if let selected, panel?.item(selected) != next.item(selected) { resetInput() }
                accept(next)
                work = nil
                if queued != nil { flush() }
            } catch { fail(error, current) }
        }
    }

    private func accept(_ next: Panel) {
        if let id = selected, next.item(id)?.value == nil ||
            panel?.item(id)?.target != next.item(id)?.target {
            // A new monitor may offer the same slider. Require a fresh tap.
            selected = nil
            resetInput()
        }
        accessLost = false
        panel = next
        error = nil
        received = .now
    }

    func select(_ id: String) {
        guard !busy, panel?.item(id)?.value != nil else { return }
        resetInput()
        selected = selected == id ? nil : id
    }

    func turn(_ delta: Double) {
        guard let selected, let item = panel?.item(selected), let value = preview ?? item.value,
              let low = item.min, let high = item.max, low <= high, delta.isFinite,
              !busy || editing, received.duration(to: .now) < .seconds(5) else { return }
        if fraction.sign != delta.sign { fraction = 0 }
        let accumulated = min(5, max(-5, fraction + delta))
        let step = Int(accumulated)
        fraction = accumulated - Double(step)
        let next = min(high, max(low, value + step))
        guard next != value else { return }
        preview = next
        queued = next
        flush()
    }

    private func flush() {
        guard work == nil, let selected, let value = queued else { return }
        queued = nil
        perform(selected, value)
    }

    func perform(_ id: String, _ value: Int? = nil) {
        guard let link, let panel, let item = panel.item(id), !busy, arm == nil,
              id != "shutdown", id != "pad", (value == nil) == (item.value == nil) else { return }
        guard received.duration(to: .now) < .seconds(5) else { resetInput(); refresh(); return }
        epoch += 1
        work?.cancel()
        let current = epoch
        busy = true
        editing = value != nil
        let edit = Selection(ticket: panel.ticket, id: id, target: item.target, value: value)
        work = Task {
            do {
                let next = try await link.change(edit)
                guard current == epoch else { return }
                if let value, next.item(id)?.target != item.target || next.item(id)?.value != value {
                    resetInput()
                }
                accept(next)
                work = nil
                busy = false
                if queued != nil { flush() }
                else { preview = nil; editing = false }
            } catch { fail(error, current) }
        }
    }

    private func fail(_ problem: Error, _ current: Int) {
        guard current == epoch else { return }
        resetInput()
        selected = nil
        busy = false
        work = nil
        panel = nil
        arm = nil
        if (problem as? RemoteError) == .revoked || (problem as? PanelError) == .permission {
            accessLost = true
        }
        error = problem.localizedDescription
    }

    func prepare() {
        guard !busy, arm == nil, let link, let panel, panel.item("shutdown") != nil else { return }
        epoch += 1
        work?.cancel()
        let current = epoch
        busy = true
        work = Task {
            do {
                let token = try await link.power("prepare", ticket: panel.ticket)
                guard epoch == current, !Task.isCancelled else { return }
                arm = token
                busy = false
                work = nil
                expiry = Task {
                    do { try await Task.sleep(for: .seconds(5)) } catch { return }
                    if epoch == current { closePower(); refresh() }
                }
            } catch { fail(error, current) }
        }
    }

    func confirm() {
        guard let link, let token = arm, !busy else { return }
        expiry?.cancel()
        arm = nil
        busy = true
        panel = nil
        let current = epoch
        work = Task {
            do {
                try Task.checkCancellation()
                _ = try await link.power("confirm", ticket: token)
                guard current == epoch else { return }
                busy = false
                sent = true
                work = nil
            } catch { fail(error, current) }
        }
    }

    func closePower() {
        epoch += 1
        work?.cancel()
        expiry?.cancel()
        work = nil
        resetInput()
        sent = false
        busy = false
        if let token = arm, let link {
            Task { _ = try? await link.power("cancel", ticket: token) }
        }
        arm = nil
    }
}
