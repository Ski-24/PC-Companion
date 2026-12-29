import XCTest
@testable import RemoteCore

final class InteropTests: XCTestCase {
    @MainActor func testPinnedHTTPSWithKestrel() async throws {
        guard let expected = ProcessInfo.processInfo.environment["WATCH_TEST_FINGERPRINT"] else {
            throw XCTSkip("Run Watch/test-https.sh with the .NET 8 SDK for loopback interop")
        }
        let address = "127.0.0.1"
        let observed = try await HTTPS.inspect(address)
        XCTAssertEqual(observed, expected)
        let wrong = Pairing(host: address, fingerprint: String(repeating: "0", count: 64))
        do {
            _ = try await HTTPS(wrong).read()
            XCTFail("Wrong certificate accepted")
        } catch RemoteError.trust {}

        let client = try HTTPS(Pairing(host: address, fingerprint: expected))
        do {
            _ = try await client.read()
            XCTFail("Unapproved Watch accepted")
        } catch RemoteError.revoked {}
        try await client.requestApproval()
        try await Task.sleep(for: .milliseconds(400))
        let state = try await client.read()
        XCTAssertEqual(state.volume, 42)
        let turn = AudioWrite(outputId: state.outputId, ticket: state.ticket, volume: 39, muted: nil)
        let next = try await client.write(turn)
        XCTAssertEqual(next.volume, 39)
        let muted = try await client.write(.init(outputId: next.outputId, ticket: next.ticket, volume: nil, muted: true))
        XCTAssertTrue(muted.muted)
        do {
            _ = try await client.write(turn)
            XCTFail("Old turn accepted")
        } catch RemoteError.stale {}
        let final = try await client.read()
        XCTAssertTrue(final.muted)
        XCTAssertEqual(final.volume, 39)
        let panel = try await client.panel("display")
        XCTAssertEqual(panel.iqama?.times.first?.name, "Fajr")
        XCTAssertEqual(panel.item("display.1")?.target, "other")
        let brightness = try XCTUnwrap(panel.item("brightness"))
        let edited = try await client.change(Selection(ticket: panel.ticket, id: brightness.id,
                                                        target: brightness.target, value: 25))
        XCTAssertEqual(edited.item("brightness")?.value, 25)
        let controls = try await client.panel("controls")
        let cycle = try XCTUnwrap(controls.item("cycle"))
        let updated = try await client.change(Selection(ticket: controls.ticket, id: cycle.id,
                                                         target: cycle.target, value: nil))
        let switched = try await client.read()
        XCTAssertNotEqual(final.outputId, switched.outputId)
        XCTAssertEqual(switched.volume, 9)
        let armed = try await client.power("prepare", ticket: updated.ticket)
        let token = try XCTUnwrap(armed)
        _ = try await client.power("cancel", ticket: token)
        do { _ = try await client.power("confirm", ticket: token); XCTFail("Canceled request accepted") }
        catch PanelError.stale {}
        let start = try await client.exchange("pad", nil)
        let receipt = try JSONDecoder().decode(Receipt.self, from: start)
        let move = PadEvent(ticket: receipt.ticket, action: "move", x: 4, y: -2)
        let reply = try await client.exchange("pad", JSONEncoder().encode(move))
        XCTAssertNotEqual(try JSONDecoder().decode(Receipt.self, from: reply).ticket, receipt.ticket)
    }
}
