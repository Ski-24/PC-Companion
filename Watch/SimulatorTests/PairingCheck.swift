#if DEBUG && targetEnvironment(simulator)
import SwiftUI

// Built only by test-https.sh in a separate simulator app. A plain SwiftPM
// XCTest runner has no app entitlement for accessing the watchOS Keychain.
@main
struct PairingCheck: App {
    @State private var result = "Testing simulated PC…"

    var body: some Scene {
        WindowGroup {
            Text(result).task {
                do { result = try await run() }
                catch { result = "FAIL · " + error.localizedDescription }
                let file = URL.documentsDirectory.appending(path: "test-result.txt")
                try? result.write(to: file, atomically: true, encoding: .utf8)
            }
        }
    }

    @MainActor private func run() async throws -> String {
        guard let pin = ProcessInfo.processInfo.environment["EXPECTED_FINGERPRINT"] else {
            return "FAIL · No test identity"
        }
        let host = "127.0.0.1"
        if CommandLine.arguments.contains("--pair") {
            let actual = try await HTTPS.inspect(host)
            guard actual == pin else { return "FAIL · Unexpected PC" }
            let pairing = Pairing(host: host, fingerprint: actual)
            let client = try HTTPS(pairing)
            try await client.requestApproval()
            try await Task.sleep(for: .milliseconds(500))
            let state = try await client.read()
            guard state.volume == 42 else { return "FAIL · Initial state" }
            try Keychain.save(pairing)
            guard try Keychain.load() == pairing else { return "FAIL · Keychain readback" }
            let next = try await client.write(.init(outputId: state.outputId, ticket: state.ticket,
                                                    volume: 39, muted: true))
            guard next.volume == 39 && next.muted else { return "FAIL · First command" }
            return "PASS · Simulated PC · Paired · 39% · Muted"
        }

        // No new enrollment on the second launch.
        guard let saved = try Keychain.load(), saved.host == host, saved.fingerprint == pin else {
            return "FAIL · Missing saved pairing"
        }
        let client = try HTTPS(saved)
        let state = try await client.read()
        guard state.volume == 39 && state.muted else { return "FAIL · State after relaunch" }
        let next = try await client.write(.init(outputId: state.outputId, ticket: state.ticket,
                                                volume: 38, muted: false))
        guard next.volume == 38 && !next.muted else { return "FAIL · New command" }
        return "PASS · Simulated PC · Relaunch · 38% · Sound on"
    }
}
#endif
