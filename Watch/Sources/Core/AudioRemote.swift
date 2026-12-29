import Foundation
import Observation

struct AudioState: Codable, Equatable, Sendable {
    let outputId: String
    let name: String
    let volume: Int
    let muted: Bool
    let ticket: String

    func validated() throws -> Self {
        guard !outputId.isEmpty, !name.isEmpty, (0...100).contains(volume),
              ticket.utf8.count == 32, ticket.allSatisfy(\.isHexDigit) else { throw RemoteError.invalid }
        return self
    }
}

struct AudioWrite: Codable, Equatable, Sendable {
    let outputId: String
    let ticket: String
    let volume: Int?
    let muted: Bool?
}

enum RemoteError: LocalizedError, Equatable {
    case unpaired, address, trust, revoked, approval, offline, stale, invalid, storage, noOutput

    var errorDescription: String? {
        switch self {
        case .unpaired: return "Pair your PC to control its audio."
        case .address: return "Enter the private IPv4 address shown on your PC."
        case .trust: return "PC identity check failed. Verify the address and PC fingerprint."
        case .revoked: return "Pairing revoked or missing. Pair again on your PC."
        case .approval: return "Open pairing on your PC, then try again."
        case .offline: return "PC unreachable. Check Wi-Fi and the tray app."
        case .stale: return "PC state changed. Refreshing…"
        case .invalid: return "Unexpected PC response."
        case .storage: return "Keychain unavailable. Unlock your Watch and retry."
        case .noOutput: return "No Windows audio output available."
        }
    }
}

@MainActor
protocol AudioTransport: AnyObject {
    func read() async throws -> AudioState
    func write(_ command: AudioWrite) async throws -> AudioState
}

@MainActor @Observable
final class AudioRemote {
    private(set) var confirmed: AudioState?
    private(set) var error: RemoteError?
    private var pending = Changes()
    private var sending = Changes()
    var volume: Int { pending.volume ?? sending.volume ?? confirmed?.volume ?? 0 }
    var muted: Bool { pending.muted ?? sending.muted ?? confirmed?.muted ?? false }

    // At most one read OR write. A late response cannot overwrite a newer
    // state or drain a previous connection's input into the current output.
    @ObservationIgnored private var transport: AudioTransport?
    @ObservationIgnored private var worker: Task<Void, Never>?
    @ObservationIgnored private var generation = 0
    @ObservationIgnored private var lastRead = ContinuousClock.now
    @ObservationIgnored private var remainder = 0.0
    private struct Changes {
        var volume: Int?
        var muted: Bool?
        var empty: Bool { volume == nil && muted == nil }
    }

    func connect(_ client: AudioTransport?) {
        generation += 1
        worker?.cancel()
        clear()
        error = nil
        transport = client
        refresh()
    }

    // Fine keeps half steps across callbacks. VoiceOver adjustments still
    // change exactly one point, regardless of the saved Crown speed.
    func turnCrown(_ delta: Double, speed: Int) {
        turn(speed == 1 ? delta * 0.5 : delta, gain: speed)
    }

    func turn(_ delta: Double, gain: Int = 1) {
        guard ready, delta.isFinite else { return }
        // Keep small movements, but don't carry a partial detent through a reversal.
        if delta.sign != remainder.sign { remainder = 0 }
        let change = remainder + delta * Double(min(3, max(1, gain)))
        let step = Int(min(4, max(-4, change)))
        let next = min(100, max(0, volume + step))
        remainder = abs(change) >= 4 || (next == 100 && change > 0) || (next == 0 && change < 0)
            ? 0 : change - Double(step)
        guard next != volume else { return }
        pending.volume = next
        refresh()
    }

    func toggleMute() {
        guard ready else { return }
        pending.muted = !muted
        refresh()
    }

    private var ready: Bool {
        guard confirmed != nil else { return false }
        guard lastRead.duration(to: .now) < .seconds(4) else {
            connect(transport)
            return false
        }
        return true
    }

    private func clear() {
        remainder = 0
        confirmed = nil
        pending = Changes()
        sending = Changes()
    }

    func refresh() {
        guard worker == nil, let transport, error != .revoked, error != .trust else { return }
        let epoch = generation
        worker = Task {
            defer {
                worker = nil
                // A cancelled request may still finish after reactivation.
                if epoch != generation { refresh() }
            }
            do {
                if pending.empty {
                    let state = try await transport.read().validated()
                    guard epoch == generation else { return }
                    if let old = confirmed, old.outputId != state.outputId ||
                        old.volume != state.volume || old.muted != state.muted {
                        pending = Changes()
                        remainder = 0
                    }
                    accept(state)
                }
                while let state = confirmed, !pending.empty, epoch == generation {
                    sending = pending
                    pending = Changes()
                    let write = AudioWrite(outputId: state.outputId, ticket: state.ticket,
                                           volume: sending.volume, muted: sending.muted)
                    let reply = try await transport.write(write).validated()
                    guard epoch == generation else { return }
                    guard reply.outputId == write.outputId, reply.ticket != write.ticket
                    else { throw RemoteError.stale }
                    // An external level or mute change during readback takes
                    // priority over the rest of this gesture.
                    if abs(reply.volume - (write.volume ?? state.volume)) > 1 ||
                        reply.muted != (write.muted ?? state.muted) {
                        pending = Changes()
                        remainder = 0
                    }
                    sending = Changes()
                    accept(reply)
                    // Coalesce the rest of a burst, including the final idle value.
                    if !pending.empty { try await Task.sleep(for: .milliseconds(12)) }
                }
            } catch {
                guard epoch == generation else { return }
                clear()
                self.error = error as? RemoteError ?? .offline
                if self.error == .stale {
                    // Never retry the mutation. Only a new read can re-enable input.
                    generation += 1
                }
            }
        }
    }

    private func accept(_ state: AudioState) {
        confirmed = state
        lastRead = .now
        error = nil
    }
}
