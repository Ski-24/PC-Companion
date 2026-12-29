import XCTest
@testable import RemoteCore

final class ControlTests: XCTestCase {
    @MainActor private func until(_ valid: () -> Bool) async throws {
        let deadline = ContinuousClock.now + .seconds(3)
        while !valid() {
            guard .now < deadline else { throw PanelError.unavailable }
            try await Task.sleep(for: .milliseconds(4))
        }
    }

    func testMotionTotalsAndClickOrder() {
        var queue = MotionQueue()
        for _ in 0..<300 { XCTAssertTrue(queue.append(.init(action: "move", x: 10, y: -1))) }
        for name in ["click", "down", "move", "up", "right", "scroll"] {
            XCTAssertTrue(queue.append(.init(action: name)))
        }
        let first = queue.pop(), second = queue.pop()
        XCTAssertEqual((first?.x ?? 0) + (second?.x ?? 0), 3000)
        XCTAssertEqual((first?.y ?? 0) + (second?.y ?? 0), -300)
        XCTAssertEqual((0..<6).map { _ in queue.pop()?.action }, ["click","down","move","up","right","scroll"])
        XCTAssertTrue(queue.empty)
        for _ in 0..<32 { XCTAssertTrue(queue.append(.init(action: "click"))) }
        XCTAssertFalse(queue.append(.init(action: "click")))
    }

    @MainActor func testTrackpadInterruptReleasesAndDropsInput() async throws {
        let client = PadClient(), pc = SimulatedPC()
        client.start(pc)
        try await until { client.ready }
        client.send("down")
        try await until { !pc.events.isEmpty }
        client.move(20, 5, gain: 3)
        client.send("click")
        client.stop()
        try await until { pc.events.last?.action == "close" }
        XCTAssertFalse(client.dragging)
        XCTAssertEqual(pc.events.map(\.action), ["down", "close"])
        client.start(pc)
        try await until { client.ready }
        for _ in 0..<20 { client.move(0.25, 0, gain: 2) }
        client.send("right")
        try await until { pc.events.last?.action == "right" }
        XCTAssertEqual(pc.events.reduce(0) { $0 + $1.x }, 10)
        client.stop()
    }

    @MainActor func testPageChangeAndDisplayCoalescing() async throws {
        let deck = Deck(), pc = SimulatedPC()
        deck.open(pc, "display")
        try await until { deck.panel?.item("brightness") != nil }
        deck.select("brightness")
        for _ in 0..<48 { deck.turn(0.25) }
        deck.turn(-2)
        XCTAssertEqual(deck.preview, 55)
        try await until { !deck.busy }
        XCTAssertEqual(deck.panel?.item("brightness")?.value, 55)
        deck.turn(3)
        deck.open(pc, "windows")
        try await until { deck.panel != nil }
        XCTAssertNil(deck.preview)
        XCTAssertNil(deck.selected)
        XCTAssertNotNil(deck.panel?.item("moveAll"))
        deck.open(pc, "controls")
        try await until { deck.panel != nil }
        deck.perform("cycle")
        deck.perform("cycle")
        try await until { !deck.busy }
        let after = try await pc.read()
        XCTAssertEqual(after.outputId, "b")
    }

    @MainActor func testSwitchingDisplaysRequiresAnotherTap() async throws {
        let deck = Deck(), pc = SimulatedPC()
        deck.open(pc, "display")
        try await until { deck.panel != nil }
        deck.select("brightness")
        pc.displayID = "B"
        deck.refresh()
        deck.turn(3)
        try await until { deck.panel?.item("brightness")?.target == "B" }
        XCTAssertNil(deck.selected)
        XCTAssertNil(deck.preview)
        deck.turn(2)
        XCTAssertFalse(deck.busy)
        XCTAssertEqual(deck.panel?.item("brightness")?.value, 45)
    }

    @MainActor func testPowerLosesFocusAndRequiresNewConfirmation() async throws {
        let deck = Deck(), pc = SimulatedPC()
        deck.open(pc, "controls")
        try await until { deck.panel != nil }
        deck.prepare()
        try await until { deck.arm != nil }
        deck.open(nil, "")
        deck.confirm()
        try await Task.sleep(for: .milliseconds(80))
        XCTAssertEqual(pc.simulatedShutdowns, 0)
        deck.open(pc, "controls")
        try await until { deck.panel != nil }
        deck.prepare()
        try await until { deck.arm != nil }
        deck.confirm()
        deck.confirm()
        try await until { deck.sent }
        XCTAssertEqual(pc.simulatedShutdowns, 1)
    }

    func testIqamaPlanUsesExactPCInstantsAndDropsPastOrDuplicateAlerts() {
        let now = Date(timeIntervalSince1970: 1000)
        let plan = IqamaPlan(enabled: true, times: [
            .init(name: "Past", at: 999), .init(name: "Morning", at: 1001),
            .init(name: "Morning", at: 1001), .init(name: "Later", at: 5250),
            .init(name: "Too far", at: 1_000_000)])
        XCTAssertEqual(plan.upcoming(now: now).map(\.id), ["iqama.1001", "iqama.5250"])
        XCTAssertTrue(IqamaPlan(enabled: false, times: plan.times).upcoming(now: now).isEmpty)
    }

    @MainActor func testMotionPipelineAndLegacyFallback() async throws {
        for depth in [1, 3, 4] {
            let pc = SimulatedPC(), client = PadClient()
            pc.motionWindow = depth
            pc.padDelay = 122
            client.start(pc)
            try await until { client.ready }
            for _ in 0..<20 {
                client.move(2, -1, gain: 2)
                try await Task.sleep(for: .milliseconds(6))
            }
            client.send("click")
            try await until { pc.events.last?.action == "click" }
            XCTAssertEqual(pc.maxConcurrent, depth)
            XCTAssertLessThan(pc.events.count, 12)
            XCTAssertEqual(pc.events.reduce(0) { $0 + $1.x }, 80)
            XCTAssertEqual(pc.events.reduce(0) { $0 + $1.y }, -40)
            XCTAssertEqual(pc.events.filter { $0.action == "click" }.count, 1)
            client.stop()
        }
    }

    @MainActor func testDisplayPickerConfirmsSelectedMonitor() async throws {
        let deck = Deck(), pc = SimulatedPC()
        deck.open(pc, "display")
        try await until { deck.panel != nil }
        deck.perform("display.1")
        try await until { !deck.busy }
        XCTAssertEqual(deck.panel?.item("brightness")?.target, "B")
        XCTAssertEqual(deck.panel?.item("brightness")?.value, 29)
        XCTAssertEqual(deck.panel?.item("display.1")?.on, true)
        XCTAssertNil(deck.selected)
    }

    @MainActor func testVideoStepsLeaveWindowsMasterUntouched() async throws {
        let pc = SimulatedPC(), deck = Deck()
        let before = try await pc.read()
        deck.open(pc, "controls")
        try await until { deck.panel != nil }
        XCTAssertNil(deck.panel?.item("controller"))
        deck.perform("videoUp")
        try await until { !deck.busy }
        XCTAssertEqual(pc.videoLevel, 55)
        deck.perform("videoDown")
        try await until { !deck.busy }
        XCTAssertEqual(pc.videoLevel, 50)
        pc.videoFocused = false
        deck.perform("videoUp")
        try await until { !deck.busy }
        XCTAssertEqual(pc.videoLevel, 50)
        deck.refresh()
        try await until { deck.panel != nil }
        XCTAssertNil(deck.panel?.item("videoUp"))
        let after = try await pc.read()
        XCTAssertEqual(before.volume, after.volume)
        XCTAssertEqual(before.muted, after.muted)
    }

    @MainActor func testRecoverLostDragWithoutReplayingMotionOrClicks() async throws {
        let client = PadClient(), pc = SimulatedPC()
        client.start(pc)
        try await until { client.ready }
        client.send("down")
        try await until { pc.events.last?.action == "down" }
        pc.padFailure = PanelError.stale
        client.move(40, 30, gain: 2)
        client.send("up")
        client.send("right")
        try await until { pc.opened == 2 && client.ready }
        XCTAssertNil(client.problem)
        XCTAssertFalse(client.dragging)
        client.move(2, 3, gain: 2)
        client.send("click")
        try await until { pc.events.last?.action == "click" }
        XCTAssertEqual(pc.events.map(\.action), ["down","close","move","click"])
        XCTAssertEqual(pc.events.reduce(0) { $0 + $1.x }, 4)
        client.stop()
    }

    @MainActor func testSlowIdleRenewalAndNoAutoRetryForRevocation() async throws {
        let client = PadClient(), pc = SimulatedPC()
        client.start(pc)
        try await until { client.ready }
        pc.padDelay = 1020
        try await Task.sleep(for: .milliseconds(1500))
        XCTAssertEqual(pc.opened, 1)
        XCTAssertTrue(client.ready)
        pc.padDelay = 25
        pc.padFailure = RemoteError.revoked
        client.send("right")
        try await until { client.problem != nil }
        XCTAssertFalse(client.ready)
        XCTAssertEqual(client.problem, RemoteError.revoked.localizedDescription)
        XCTAssertEqual(pc.opened, 1)
        client.stop()
    }

    @MainActor func testAutomaticRecoveryStopsOnPageExit() async throws {
        let client = PadClient(), pc = SimulatedPC()
        client.start(pc)
        try await until { client.ready }
        pc.padFailure = RemoteError.offline
        client.send("click")
        try await until { !client.ready }
        client.stop()
        try await Task.sleep(for: .milliseconds(250))
        XCTAssertEqual(pc.opened, 1)
        XCTAssertFalse(client.ready)
        XCTAssertFalse(pc.events.contains { $0.action == "click" })
    }
}
