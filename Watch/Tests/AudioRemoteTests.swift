import XCTest
@testable import RemoteCore

private func snapshot(_ volume: Int = 42, _ output: String = "A", muted: Bool = false) -> AudioState {
    AudioState(outputId: output, name: output, volume: volume, muted: muted,
               ticket: UUID().uuidString.replacingOccurrences(of: "-", with: ""))
}

// Deliberately ignores cancellation. The test controls when old replies arrive.
@MainActor private final class Delayed: AudioTransport {
    var state = snapshot()
    var writes: [AudioWrite] = []
    var reads = 0
    var holdRead = false
    var waiting: CheckedContinuation<AudioState, Error>?

    func read() async throws -> AudioState {
        reads += 1
        if holdRead { return try await wait() }
        return state
    }

    func write(_ command: AudioWrite) async throws -> AudioState {
        writes.append(command)
        return try await wait()
    }

    func wait() async throws -> AudioState {
        XCTAssertNil(waiting, "Overlapping requests")
        return try await withCheckedThrowingContinuation { waiting = $0 }
    }

    func finish(_ result: Result<AudioState, Error>) {
        let resume = waiting
        waiting = nil
        resume?.resume(with: result)
    }
}

final class AudioRemoteTests: XCTestCase {
    @MainActor private func until(_ condition: () -> Bool) async throws {
        let deadline = ContinuousClock.now + .seconds(2)
        while !condition() {
            guard ContinuousClock.now < deadline else { throw RemoteError.offline }
            try await Task.sleep(for: .milliseconds(2))
        }
    }

    func testSharedContract() throws {
        let url = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
            .deletingLastPathComponent().appendingPathComponent("docs/watch-v1.json")
        struct Examples: Decodable { let state: AudioState; let turn, tap: AudioWrite }
        let examples = try JSONDecoder().decode(Examples.self, from: Data(contentsOf: url))
        XCTAssertEqual(try examples.state.validated().volume, 42)
        XCTAssertEqual(examples.turn.ticket, examples.state.ticket)
        XCTAssertEqual(examples.tap.outputId, examples.state.outputId)
        XCTAssertEqual(examples.tap.muted, true)
        XCTAssertNil(examples.turn.muted)
        XCTAssertThrowsError(try snapshot(101).validated())
        XCTAssertThrowsError(try snapshot(0, "").validated())
    }

    func testAddressAndCredential() {
        for bad in ["8.8.8.8", "127.0.0.1", "10.0.0.1/", "192.168.1.1:80", "10.00.0.1", "172.32.0.1",
                    "10.0.0.1@example.com", "10.0.0.256", "192.168.1.1\n"] {
            XCTAssertFalse(Pairing.validAddress(bad))
        }
        for good in ["10.1.1.2", "172.31.1.2", "192.168.1.1"] { XCTAssertTrue(Pairing.validAddress(good)) }
        let a = Pairing(host: "10.0.0.1", fingerprint: "example")
        XCTAssertEqual(a.token.count, 64)
        XCTAssertNotEqual(a.digest, Pairing(host: a.host, fingerprint: a.fingerprint).digest)
    }

    @MainActor func testHalfSpeedFineAccumulatesWithoutPhantomSteps() async throws {
        let pc = Delayed(), remote = AudioRemote()
        remote.connect(pc)
        try await until { remote.confirmed != nil }
        remote.turnCrown(1, speed: 1)
        XCTAssertEqual(remote.volume, 42)
        remote.turnCrown(-1, speed: 1)
        XCTAssertEqual(remote.volume, 42)
        XCTAssertTrue(pc.writes.isEmpty)
        remote.turnCrown(-1, speed: 1)
        XCTAssertEqual(remote.volume, 41)
        try await until { pc.waiting != nil }
        pc.finish(.success(snapshot(41)))
        try await until { remote.confirmed?.volume == 41 }
        remote.turnCrown(1, speed: 2)
        XCTAssertEqual(remote.volume, 43)
        remote.turnCrown(1, speed: 3)
        XCTAssertEqual(remote.volume, 46)
        try await until { pc.waiting != nil }
        pc.finish(.success(snapshot(46)))
        try await until { remote.confirmed?.volume == 46 }
    }

    @MainActor func testFineCrownMovementAndReversal() async throws {
        let pc = Delayed(), remote = AudioRemote()
        remote.connect(pc)
        try await until { remote.confirmed != nil }
        for _ in 0..<8 { remote.turn(0.125, gain: 2) }
        XCTAssertEqual(remote.volume, 44)
        remote.turn(0.4, gain: 2)
        remote.turn(-0.5, gain: 2)
        XCTAssertEqual(remote.volume, 43)
        remote.turn(50, gain: 3)
        XCTAssertEqual(remote.volume, 47)
        try await until { pc.waiting != nil }
        pc.finish(.success(snapshot(47)))
        try await until { remote.confirmed?.volume == 47 }
    }

    @MainActor func testRapidReversalAndMute() async throws {
        let pc = Delayed(), remote = AudioRemote()
        remote.connect(pc)
        try await until { remote.confirmed != nil }
        remote.turn(1)
        XCTAssertEqual(remote.volume, 43)
        try await until { pc.writes.count == 1 }
        for _ in 0..<75 { remote.turn(1) }
        XCTAssertEqual(remote.volume, 100)
        for _ in 0..<83 { remote.turn(-1) }
        remote.turn(.nan)
        remote.toggleMute()
        XCTAssertTrue(remote.muted)
        XCTAssertEqual(remote.volume, 17)
        remote.refresh()
        XCTAssertEqual(pc.writes.count, 1)
        let reply = snapshot(43)
        pc.finish(.success(reply))
        try await until { pc.writes.count == 2 }
        XCTAssertEqual(pc.writes.map(\.volume), [43, 17])
        XCTAssertEqual(pc.writes.last?.ticket, reply.ticket)
        XCTAssertEqual(pc.writes.last?.muted, true)
        pc.finish(.success(snapshot(16, muted: true)))
        try await until { remote.volume == 16 }
        XCTAssertTrue(remote.muted)
    }

    @MainActor func testStaleWriteDropsQueueAndReloads() async throws {
        let pc = Delayed(), remote = AudioRemote()
        remote.connect(pc)
        try await until { remote.confirmed != nil }
        remote.turn(1)
        try await until { pc.waiting != nil }
        remote.turn(3)
        pc.state = snapshot(7, "B")
        pc.finish(.failure(RemoteError.stale))
        try await until { remote.confirmed?.outputId == "B" }
        XCTAssertEqual(remote.volume, 7)
        XCTAssertEqual(pc.writes.map(\.outputId), ["A"])
    }

    @MainActor func testExternalChangeDuringWriteWins() async throws {
        let pc = Delayed(), remote = AudioRemote()
        remote.connect(pc)
        try await until { remote.confirmed != nil }
        remote.turn(1000)
        try await until { pc.waiting != nil }
        XCTAssertEqual(pc.writes.first?.volume, 46)
        remote.turn(2)
        pc.finish(.success(snapshot(5)))
        try await until { remote.volume == 5 }
        try await Task.sleep(for: .milliseconds(110))
        XCTAssertEqual(pc.writes.count, 1)
        XCTAssertEqual(remote.volume, 5)
    }

    @MainActor func testChangingOutputDuringPoll() async throws {
        let pc = Delayed(), remote = AudioRemote()
        remote.connect(pc)
        try await until { remote.confirmed != nil }
        pc.holdRead = true
        remote.refresh()
        try await until { pc.waiting != nil }
        remote.turn(-2)
        pc.finish(.success(snapshot(10, "B")))
        try await until { remote.volume == 10 }
        XCTAssertTrue(pc.writes.isEmpty)
    }

    @MainActor func testLateWriteCannotReplaceNewConnection() async throws {
        let old = Delayed(), next = Delayed(), remote = AudioRemote()
        remote.connect(old)
        try await until { remote.confirmed != nil }
        remote.turn(2)
        try await until { old.waiting != nil }
        remote.turn(1)
        remote.connect(nil)
        next.state = snapshot(8, "B")
        remote.connect(next)
        old.finish(.success(snapshot(44)))
        try await until { remote.volume == 8 }
        XCTAssertTrue(next.writes.isEmpty)
        remote.connect(nil)
        remote.refresh()
        remote.toggleMute()
        XCTAssertNil(remote.confirmed)
        XCTAssertEqual(next.reads, 1)
    }

    @MainActor func testTimeoutRestartAndRevocation() async throws {
        let pc = Delayed(), remote = AudioRemote()
        remote.connect(pc)
        try await until { remote.confirmed != nil }
        remote.toggleMute()
        try await until { pc.waiting != nil }
        remote.turn(-2)
        pc.finish(.failure(URLError(.timedOut)))
        try await until { remote.error == .offline }
        pc.state = snapshot(32, muted: true)
        remote.refresh()
        try await until { remote.volume == 32 }
        XCTAssertEqual(pc.writes.count, 1)
        remote.toggleMute()
        try await until { pc.waiting != nil }
        pc.finish(.failure(RemoteError.revoked))
        try await until { remote.error == .revoked }
        remote.refresh()
        XCTAssertNil(remote.confirmed)
        XCTAssertEqual(pc.reads, 2)
    }

    @MainActor func testSimulatorTransport() async throws {
        let pc = SimulatedPC()
        let first = try await pc.read()
        let next = try await pc.write(.init(outputId: first.outputId, ticket: first.ticket, volume: 20, muted: true))
        XCTAssertEqual(next.volume, 20)
        XCTAssertTrue(next.muted)
        pc.swap()
        do {
            _ = try await pc.write(.init(outputId: next.outputId, ticket: next.ticket, volume: 75, muted: nil))
            XCTFail("Accepted stale write")
        } catch RemoteError.stale {}
        pc.online = false
        do { _ = try await pc.read(); XCTFail("Expected disconnect") } catch RemoteError.offline {}
    }
}
