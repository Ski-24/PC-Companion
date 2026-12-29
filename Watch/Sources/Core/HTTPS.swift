import CryptoKit
import Foundation
import Security

struct Pairing: Codable, Equatable {
    var host: String
    let fingerprint: String
    let token: String

    init(host: String, fingerprint: String) {
        self.host = host
        self.fingerprint = fingerprint
        token = SymmetricKey(size: .bits256).withUnsafeBytes { Data($0).hex }
    }

    var digest: String { Data(SHA256.hash(data: Data(token.utf8))).hex }

    static func validAddress(_ host: String) -> Bool {
        let bytes = host.split(separator: ".", omittingEmptySubsequences: false).compactMap { UInt8($0) }
        guard bytes.count == 4, bytes.map(String.init).joined(separator: ".") == host else { return false }
        return bytes[0] == 10 || (bytes[0] == 172 && (16...31).contains(bytes[1])) ||
               (bytes[0] == 192 && bytes[1] == 168)
    }
}

private extension Data {
    var hex: String { map { String(format: "%02X", $0) }.joined() }
}

private final class PCTrust: NSObject, URLSessionTaskDelegate, @unchecked Sendable {
    let host: String
    let pin: String?
    private let lock = NSLock()
    private var observed: String?
    var rejectedFingerprint: String? { lock.withLock { observed } }

    init(host: String, pin: String?) {
        self.host = host
        self.pin = pin
    }

    func urlSession(_ session: URLSession, didReceive challenge: URLAuthenticationChallenge,
                    completionHandler finish: @escaping (URLSession.AuthChallengeDisposition, URLCredential?) -> Void) {
        let space = challenge.protectionSpace
        guard space.authenticationMethod == NSURLAuthenticationMethodServerTrust,
              space.host == host, space.port == 47832,
              let trust = space.serverTrust,
              let chain = SecTrustCopyCertificateChain(trust) as? [SecCertificate],
              let leaf = chain.first, let key = SecCertificateCopyKey(leaf),
              let publicKey = SecKeyCopyExternalRepresentation(key, nil) as Data? else {
            finish(.cancelAuthenticationChallenge, nil)
            return
        }
        let fingerprint = Data(SHA256.hash(data: publicKey)).hex
        // Always abort the probe. Accept a renewed leaf only for the exact
        // RSA public key verified by the user and the fixed TLS service name.
        // The IP is a locator and can change with DHCP.
        guard pin == fingerprint,
              SecTrustSetPolicies(trust, SecPolicyCreateSSL(true, "pc-companion.local" as CFString)) == errSecSuccess,
              SecTrustSetAnchorCertificates(trust, [leaf] as CFArray) == errSecSuccess,
              SecTrustSetAnchorCertificatesOnly(trust, true) == errSecSuccess,
              SecTrustSetNetworkFetchAllowed(trust, false) == errSecSuccess,
              SecTrustEvaluateWithError(trust, nil) else {
            lock.withLock { observed = fingerprint }
            finish(.cancelAuthenticationChallenge, nil)
            return
        }
        finish(.useCredential, URLCredential(trust: trust))
    }

    func urlSession(_ session: URLSession, task: URLSessionTask,
                    willPerformHTTPRedirection response: HTTPURLResponse,
                    newRequest request: URLRequest, completionHandler: @escaping (URLRequest?) -> Void) {
        completionHandler(nil)
    }
}

@MainActor final class HTTPS: ControlLink {
    private let base: URL
    private let pairing: Pairing?
    private let trust: PCTrust
    private let session: URLSession

    convenience init(_ pc: Pairing) throws { try self.init(host: pc.host, pairing: pc) }

    private init(host: String, pairing: Pairing?) throws {
        var allowed = Pairing.validAddress(host)
        #if SWIFT_PACKAGE || (DEBUG && targetEnvironment(simulator) && PAIRING_CHECK)
        allowed = allowed || host == "127.0.0.1"
        #endif
        guard allowed, let url = URL(string: "https://\(host):47832/v1/") else { throw RemoteError.address }
        base = url
        self.pairing = pairing
        trust = PCTrust(host: host, pin: pairing?.fingerprint)
        let configuration = URLSessionConfiguration.ephemeral
        configuration.urlCache = nil
        configuration.httpCookieStorage = nil
        configuration.urlCredentialStorage = nil
        configuration.timeoutIntervalForRequest = 3
        configuration.timeoutIntervalForResource = 4
        configuration.waitsForConnectivity = false
        configuration.tlsMinimumSupportedProtocolVersion = .TLSv12
        session = URLSession(configuration: configuration, delegate: trust, delegateQueue: nil)
    }

    deinit { session.invalidateAndCancel() }

    static func inspect(_ host: String) async throws -> String {
        let probe = try HTTPS(host: host, pairing: nil)
        _ = try? await probe.session.data(from: probe.base)
        try Task.checkCancellation()
        guard let leaf = probe.trust.rejectedFingerprint else { throw RemoteError.offline }
        return leaf
    }

    func requestApproval() async throws {
        guard let pairing else { throw RemoteError.invalid }
        let (_, status) = try await request("pair", body: JSONEncoder().encode(["digest": pairing.digest]))
        guard status == 202 else { throw RemoteError.approval }
    }

    func read() async throws -> AudioState { try await audio(nil) }
    func write(_ command: AudioWrite) async throws -> AudioState {
        try await audio(JSONEncoder().encode(command))
    }

    private func audio(_ body: Data?) async throws -> AudioState {
        let (data, status) = try await request("audio", body: body)
        switch status {
        case 200:
            guard let result = try? JSONDecoder().decode(AudioState.self, from: data)
            else { throw RemoteError.invalid }
            return try result.validated()
        case 202: throw RemoteError.approval
        case 401: throw RemoteError.revoked
        case 403: throw RemoteError.offline
        case 409: throw RemoteError.stale
        case 503: throw RemoteError.noOutput
        default: throw RemoteError.invalid
        }
    }

    func exchange(_ route: String, _ body: Data?) async throws -> Data {
        let (data, status) = try await request(route, body: body)
        switch status {
        case 200, 204: return data
        case 401: throw RemoteError.revoked
        case 403: throw PanelError.permission
        case 404: throw PanelError.upgrade
        case 409: throw PanelError.stale
        default: throw PanelError.unavailable
        }
    }

    private func request(_ route: String, body: Data?) async throws -> (Data, Int) {
        guard let pairing else { throw RemoteError.invalid }
        var req = URLRequest(url: base.appendingPathComponent(route))
        if route != "pair" { req.setValue("Bearer " + pairing.token, forHTTPHeaderField: "Authorization") }
        if let body {
            req.httpMethod = "POST"
            req.setValue("application/json", forHTTPHeaderField: "Content-Type")
            req.httpBody = body
        }
        do {
            let (data, response) = try await session.data(for: req)
            guard data.count <= (route == "audio" ? 8192 : 65536), let http = response as? HTTPURLResponse else { throw RemoteError.invalid }
            return (data, http.statusCode)
        } catch let error as RemoteError { throw error }
        catch {
            if trust.rejectedFingerprint != nil { throw RemoteError.trust }
            throw RemoteError.offline
        }
    }
}
