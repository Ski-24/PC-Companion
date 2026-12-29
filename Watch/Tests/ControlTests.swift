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
}
