import Foundation
import Security

enum Keychain {
    private static var item: [String: Any] {
        [kSecClass as String: kSecClassGenericPassword,
         kSecAttrService as String: "PCCompanion.Watch",
         kSecAttrAccount as String: "pairedPC"]
    }

    static func load() throws -> Pairing? {
        var query = item
        query[kSecReturnData as String] = true
        var result: CFTypeRef?
        let status = SecItemCopyMatching(query as CFDictionary, &result)
        if status == errSecItemNotFound { return nil }
        guard status == errSecSuccess, let data = result as? Data,
              let pc = try? JSONDecoder().decode(Pairing.self, from: data)
        else { throw RemoteError.storage }
        return pc
    }

    static func save(_ pc: Pairing) throws {
        let fields = [kSecValueData as String: try JSONEncoder().encode(pc),
                      kSecAttrAccessible as String: kSecAttrAccessibleWhenUnlockedThisDeviceOnly] as [String: Any]
        var status = SecItemUpdate(item as CFDictionary, fields as CFDictionary)
        if status == errSecItemNotFound {
            status = SecItemAdd(item.merging(fields) { _, new in new } as CFDictionary, nil)
        }
        guard status == errSecSuccess else { throw RemoteError.storage }
    }
}
