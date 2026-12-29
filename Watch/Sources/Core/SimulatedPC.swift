#if SWIFT_PACKAGE || (DEBUG && targetEnvironment(simulator))
import Foundation

/// Only linked into tests and Debug simulator builds, selected by --fake-pc.
@MainActor final class SimulatedPC: AudioTransport {
    var online = true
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
