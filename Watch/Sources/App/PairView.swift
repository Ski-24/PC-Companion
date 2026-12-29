import SwiftUI

@MainActor
struct PairView: View {
    @Environment(\.dismiss) private var dismiss
    @Environment(\.scenePhase) private var phase
    private let existing: Pairing?
    @State private var address: String
    @State private var candidate: Pairing?
    @State private var job: Task<Void, Never>?
    @State private var error: RemoteError?

    init(existing: Pairing?) {
        self.existing = existing
        _address = State(initialValue: existing?.host ?? "")
    }

    var body: some View {
        ScrollView {
            VStack(spacing: 9) {
                if let candidate {
                    if job == nil {
                        Text("Verify PC").font(.headline)
                        Text("Compare all six groups with your PC before continuing.").font(.footnote)
                        VStack {
                            ForEach(0..<3, id: \.self) { row in
                                let group = candidate.fingerprint.dropFirst(row * 8)
                                Text("\(group.prefix(4))  \(group.dropFirst(4).prefix(4))")
                            }
                        }.font(.system(.body, design: .monospaced).bold())
                        Button("Matches") { start { try await pair(candidate) } }.tint(.mint)
                    } else {
                        Text("Approve on PC").font(.headline)
                        Text(String(candidate.digest.prefix(8))).font(.system(.title3, design: .monospaced).bold())
                        Text("Approve only if this Watch code matches.").font(.footnote)
                        ProgressView()
                    }
                    Button("Cancel") { cancel() }
                } else {
                    Text("PC Companion").font(.headline)
                    if let existing {
                        Text("Watch · \(existing.digest.prefix(8))").font(.footnote)
                    } else {
                        Text("Open Apple Watch from the Windows tray menu.").font(.footnote)
                    }
                    if existing != nil { CrownSpeed() }
                    TextField("PC address", text: $address).disabled(job != nil)
                    if job != nil {
                        ProgressView()
                    } else {
                        if let error { Text(error.localizedDescription).foregroundStyle(.orange).font(.footnote) }
                        if var pc = existing {
                            Button("Save address") {
                                pc.host = address
                                start {
                                    _ = try await HTTPS(pc).read()
                                    try Task.checkCancellation()
                                    try Keychain.save(pc)
                                    dismiss()
                                }
                            }.tint(.mint)
                        }
                        Button(existing == nil ? "Pair" : "Pair again") {
                            start {
                                let fingerprint = try await HTTPS.inspect(address)
                                candidate = Pairing(host: address, fingerprint: fingerprint)
                            }
                        }
                    }
                }
            }.multilineTextAlignment(.center)
        }
        .onDisappear { cancel() }
        .onChange(of: phase) { _, value in if value != .active { cancel() } }
    }

    private func start(_ operation: @escaping @MainActor () async throws -> Void) {
        guard job == nil else { return }
        error = nil
        job = Task {
            do { try await operation() }
            catch {
                guard !Task.isCancelled else { return }
                self.error = error as? RemoteError ?? .offline
                candidate = nil
            }
            if !Task.isCancelled { job = nil }
        }
    }

    private func cancel() {
        job?.cancel()
        job = nil
        candidate = nil
    }

    private func pair(_ pc: Pairing) async throws {
        let client = try HTTPS(pc)
        try await client.requestApproval()
        for _ in 0..<120 {
            try await Task.sleep(for: .seconds(1))
            do { _ = try await client.read() }
            catch RemoteError.approval { continue }
            catch RemoteError.noOutput { /* Authentication succeeded. */ }
            try Task.checkCancellation()
            try Keychain.save(pc)
            dismiss()
            return
        }
        throw RemoteError.approval
    }
}
