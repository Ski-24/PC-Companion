#if SWIFT_PACKAGE || (DEBUG && targetEnvironment(simulator))
import Foundation

/// Only linked into tests and Debug simulator builds, selected by --fake-pc.
@MainActor final class SimulatedPC: ControlLink {
    var online = true
    private var state: [String: Bool] = [:]
    private var brightness = 45
    var displayID = "A"
    private var balance = 36
    private var dim = 0
    private var page = "controls"
    private var panelTicket = ""
    private var challenge: String?
    private var padTicket = ""
    var motionWindow = 4
    var videoFocused = true
    private(set) var videoLevel = 50
    var padDelay = 35
    var padFailure: Error?
    private(set) var opened = 0
    private var requests = 0
    private(set) var maxConcurrent = 0
    private let nextIqama = Int64(Date().timeIntervalSince1970) + 720
    private(set) var events: [PadEvent] = []
    private(set) var simulatedShutdowns = 0

    func exchange(_ route: String, _ body: Data?) async throws -> Data {
        requests += 1
        maxConcurrent = max(maxConcurrent, requests)
        defer { requests -= 1 }
        try await Task.sleep(for: .milliseconds(route == "pad" ? padDelay : 35))
        guard online else { throw RemoteError.offline }
        let decoder = JSONDecoder(), encoder = JSONEncoder()
        if route == "pad" {
            if let failure = padFailure { padFailure = nil; throw failure }
            if let body {
                let event = try decoder.decode(PadEvent.self, from: body)
                guard event.ticket == padTicket else { throw PanelError.stale }
                if event.action != "keep" { events.append(event) }
                if event.sequence == nil { padTicket = UUID().uuidString }
            } else { opened += 1; padTicket = UUID().uuidString }
            return try encoder.encode(Receipt(ticket: padTicket, motionWindow: motionWindow))
        }
        if route == "power", let body {
            let req = try decoder.decode(PowerRequest.self, from: body)
            if req.action == "prepare", req.ticket == panelTicket {
                challenge = UUID().uuidString
                return try encoder.encode(Receipt(ticket: challenge!))
            }
            guard req.ticket == challenge else { throw PanelError.stale }
            challenge = nil
            if req.action == "confirm" { simulatedShutdowns += 1 }
            return Data()
        }
        if route == "control", let body {
            let command = try decoder.decode(Selection.self, from: body)
            guard command.ticket == panelTicket else { throw PanelError.stale }
            switch command.id {
            case "videoUp", "videoDown":
                guard videoFocused else { throw PanelError.stale }
                videoLevel = min(100, max(0, videoLevel + (command.id == "videoUp" ? 5 : -5)))
            case "cycle": swap()
            case "display.0", "display.1":
                guard let target = command.target else { throw PanelError.stale }
                displayID = target
                brightness = target == "B" ? 29 : 45
            case "brightness": brightness = command.value ?? brightness
            case "sdr": balance = command.value ?? balance
            case "dim": dim = command.value ?? dim
            case "pause", "play": state["play", default: false].toggle()
            case "moveAll", "returnAll": state["moved", default: false].toggle()
            default: state[command.id, default: false].toggle()
            }
        } else { page = route }
        panelTicket = UUID().uuidString
        var items: [Choice] = []
        func toggle(_ id: String, _ label: String) -> Choice {
            Choice(id: id, label: label, on: state[id] == true)
        }
        if page == "display" {
            items = [Choice(id: "display.0", label: "Desk display", on: displayID == "A", target: "A"),
                     Choice(id: "display.1", label: "Second display", on: displayID == "B", target: "B"),
                     toggle("hdr", "HDR")]
            if state["hdr"] == true {
                items += [toggle("autoHdr", "Global Auto HDR"),
                          Choice(id:"sdr", label:"SDR balance", value: balance, min:30, max:60, target:displayID)]
            } else {
                items.append(Choice(id:"brightness", label:"Brightness", value: brightness, min:0, max:100, target:displayID))
                if brightness == 0 { items.append(Choice(id:"dim", label:"Dim", value:dim, min:0, max:100, target:displayID)) }
            }
        } else if page == "windows" {
            items = [state["moved"] == true ? Choice(id:"returnAll",label:"Bring back") : Choice(id:"moveAll", label:"Move all")]
        } else {
            items = [Choice(id:"cycle",label:"Switch output"), Choice(id:"previous",label:"Previous"),
                     state["play"] == true ? Choice(id:"pause",label:"Pause") : Choice(id:"play",label:"Play"),
                     Choice(id:"next",label:"Next"),
                     Choice(id:"seekBack",label:"Back 10 seconds"), Choice(id:"seekForward",label:"Forward 10 seconds"),
                     Choice(id:"pad",label:"Trackpad"), Choice(id:"shutdown",label:"Shut Down PC")]
            if videoFocused {
                items += [Choice(id:"videoUp", label:"YouTube volume up"), Choice(id:"videoDown", label:"YouTube volume down")]
            }
        }
        return try encoder.encode(Panel(items:items, display:displayID == "A" ? "Desk display" : "Second display", prayer:"Simulated prayer",
                                        countdown:"12 min", ticket:panelTicket,
                                        iqama: IqamaPlan(enabled: true, times: [.init(name: "Demo", at: nextIqama)])))
    }

    private var alternate = false
    private var level = 42
    private var silence = false
    private var ticket = ""

    func swap() {
        alternate.toggle()
        level = alternate ? 18 : 42
        silence = false
        ticket = ""
    }

    private func snapshot() -> AudioState {
        ticket = UUID().uuidString.replacingOccurrences(of: "-", with: "")
        return AudioState(outputId: alternate ? "b" : "a",
                          name: alternate ? "Headphones" : "Desk speakers",
                          volume: level, muted: silence, ticket: ticket)
    }

    func read() async throws -> AudioState {
        try await Task.sleep(for: .milliseconds(60))
        guard online else { throw RemoteError.offline }
        return snapshot()
    }

    func write(_ command: AudioWrite) async throws -> AudioState {
        try await Task.sleep(for: .milliseconds(100))
        guard online else { throw RemoteError.offline }
        guard command.outputId == (alternate ? "b" : "a"), command.ticket == ticket,
              !ticket.isEmpty else { throw RemoteError.stale }
        level = command.volume ?? level
        silence = command.muted ?? silence
        return snapshot()
    }
}
#endif
