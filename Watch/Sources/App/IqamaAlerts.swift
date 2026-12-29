import SwiftUI
import UserNotifications

// Local notifications survive suspension. The Windows prayer provider supplies
// the absolute instants, including its time zone and per-prayer offsets.
@MainActor @Observable final class IqamaAlerts: NSObject, UNUserNotificationCenterDelegate {
    private let center = UNUserNotificationCenter.current()
    private let preference = "watchIqamaEnabled"
    private(set) var enabled = UserDefaults.standard.bool(forKey: "watchIqamaEnabled")
    private(set) var detail = ""
    private var plan: IqamaPlan?
    private var job: Task<Void, Never>?

    override init() {
        super.init()
        center.delegate = self
    }

    nonisolated func userNotificationCenter(_ center: UNUserNotificationCenter,
        willPresent notification: UNNotification) async -> UNNotificationPresentationOptions {
        [.banner, .sound]
    }

    func update(_ next: IqamaPlan) {
        plan = next
        if enabled { sync() }
    }

    func disable() {
        enabled = false
        UserDefaults.standard.set(false, forKey: preference)
        job?.cancel()
        center.removeAllPendingNotificationRequests()
        detail = ""
    }

    func toggle() {
        if enabled { disable(); return }
        enabled = true
        UserDefaults.standard.set(true, forKey: preference)
        sync(ask: true)
    }

    private func sync(ask: Bool = false) {
        job?.cancel()
        job = Task {
            do {
                if ask { _ = try await center.requestAuthorization(options: [.alert, .sound]) }
                let status = await center.notificationSettings().authorizationStatus
                try Task.checkCancellation()
                guard status == .authorized || status == .provisional else {
                    disable()
                    detail = "Allow notifications in Watch settings."
                    return
                }
                guard let plan else { detail = "Waiting for PC"; return }
                let upcoming = plan.upcoming(now: Date())
                let pending = await center.pendingNotificationRequests()
                try Task.checkCancellation()
                let ids = Set(upcoming.map(\.id))
                center.removePendingNotificationRequests(withIdentifiers: pending.map(\.identifier).filter { !ids.contains($0) })
                for alert in upcoming {
                    try Task.checkCancellation()
                    let title = "\(alert.name) Iqama"
                    if pending.contains(where: { $0.identifier == alert.id && $0.content.title == title }) { continue }
                    let content = UNMutableNotificationContent()
                    content.title = title
                    content.body = "It’s time for Iqama."
                    // watchOS has no named notification sound initializer.
                    content.sound = .default
                    let date = Date(timeIntervalSince1970: TimeInterval(alert.at))
                    guard date > Date.now else { continue }
                    var calendar = Calendar(identifier: .gregorian)
                    calendar.timeZone = TimeZone(secondsFromGMT: 0)!
                    let parts = calendar.dateComponents([.timeZone, .year, .month, .day, .hour, .minute, .second], from: date)
                    let trigger = UNCalendarNotificationTrigger(dateMatching: parts, repeats: false)
                    try await center.add(UNNotificationRequest(identifier: alert.id, content: content, trigger: trigger))
                    if !enabled { center.removeAllPendingNotificationRequests(); return }
                }
                if !plan.enabled { detail = "Enable the Prayer card and Iqama sound on PC." }
                else if let first = upcoming.first {
                    let time = Date(timeIntervalSince1970: TimeInterval(first.at))
                    detail = "\(first.name) · \(time.formatted(date: .omitted, time: .shortened))"
                } else { detail = "Waiting for PC times" }
            } catch is CancellationError { }
            catch { detail = "Couldn’t schedule alerts. Reopen to retry." }
        }
    }
}
