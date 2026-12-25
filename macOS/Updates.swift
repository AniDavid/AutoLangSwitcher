// Check for updates: asks GitHub for the newest Mac download. Nothing about the user is sent.
// The DMG is added to a release by hand, sometimes later than the Windows installer, so the releases' files are
// looked at instead of the latest release's version.

import Cocoa

extension AppDelegate {
    static let updateKey = "checkForUpdates"
    static let releasesAPI = "https://api.github.com/repos/AniDavid/AutoLangSwitcher/releases?per_page=20"

    var appVersion: String { Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0" }

    // First check a minute after start (the network may not be up yet at login), then once a day.
    func startUpdateChecks() {
        DispatchQueue.main.asyncAfter(deadline: .now() + 60) { [weak self] in self?.dailyUpdateCheck() }
    }

    func dailyUpdateCheck() {
        if UserDefaults.standard.object(forKey: Self.updateKey) as? Bool ?? true, newVersion == nil { checkForUpdates(manual: false) }
        DispatchQueue.main.asyncAfter(deadline: .now() + 24 * 60 * 60) { [weak self] in self?.dailyUpdateCheck() }
    }

    @objc func updatesBoxClicked(_ sender: NSButton) {
        UserDefaults.standard.set(sender.state == .on, forKey: Self.updateKey)
    }

    // Menu item: checks now, or downloads the newer version once it is known.
    @objc func updateItemClicked() {
        if let new = newVersion { NSWorkspace.shared.open(new.url) } else { checkForUpdates(manual: true) }
    }

    func checkForUpdates(manual: Bool) {
        guard let url = URL(string: Self.releasesAPI) else { return }
        let request = URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 30)
        URLSession.shared.dataTask(with: request) { data, response, error in
            let status = (response as? HTTPURLResponse)?.statusCode ?? 0
            let json = status == 200 ? data.flatMap { String(data: $0, encoding: .utf8) } : nil
            let why = error?.localizedDescription ?? "GitHub answered \(status)"
            DispatchQueue.main.async { self.updateAnswer(json, why, manual) }
        }.resume()
    }

    func updateAnswer(_ json: String?, _ why: String, _ manual: Bool) {
        guard let json = json else {
            log("update check failed: \(why)")
            if manual { updateAlert("Could not check for updates", why) }
            return
        }
        guard let latest = Self.newestDMG(json), Self.isNewer(latest.version, appVersion) else {
            log("update check: \(appVersion) is the latest version")
            if manual { updateAlert("You have the latest version", "AutoLangSwitcher \(appVersion)") }
            return
        }
        newVersion = latest
        log("update check: version \(latest.version) is available")
        showUpdateBadge()
        if manual, updateAlert("Version \(latest.version) is available", "You have \(appVersion). Open the downloaded file and drag " +
                               "AutoLangSwitcher onto the Applications folder, replacing the old copy.", button: "Download") {
            NSWorkspace.shared.open(latest.url)
        }
    }

    // Returns true if `button` was clicked; without one, there is only OK.
    @discardableResult
    func updateAlert(_ title: String, _ text: String, button: String? = nil) -> Bool {
        let alert = NSAlert()
        alert.messageText = title
        alert.informativeText = text
        if let b = button {
            alert.addButton(withTitle: b)
            alert.addButton(withTitle: "Later")
        }
        NSApp.activate(ignoringOtherApps: true)
        return alert.runModal() == .alertFirstButtonReturn && button != nil
    }

    // A red dot on the menu bar icon and next to the menu item. It stays until the new version is installed.
    func showUpdateBadge() {
        guard let new = newVersion else { return }
        updateItem?.title = "Download Version \(new.version)…"
        updateItem?.image = NSImage(size: NSSize(width: 9, height: 9), flipped: false) { rect in
            NSColor.systemRed.set()
            NSBezierPath(ovalIn: rect).fill()
            return true
        }
        if let button = statusItem.button { Self.addUpdateDot(to: button) }
        updateTooltip()
    }

    // Its own view over the icon, so macOS still tints the icon for light and dark menu bars.
    static func addUpdateDot(to button: NSView) {
        let dot = NSView()
        dot.wantsLayer = true
        dot.layer?.backgroundColor = NSColor.systemRed.cgColor
        dot.layer?.cornerRadius = 3.5
        dot.translatesAutoresizingMaskIntoConstraints = false
        button.addSubview(dot)
        NSLayoutConstraint.activate([dot.widthAnchor.constraint(equalToConstant: 7), dot.heightAnchor.constraint(equalToConstant: 7),
                                     dot.centerXAnchor.constraint(equalTo: button.centerXAnchor, constant: 7),
                                     dot.centerYAnchor.constraint(equalTo: button.centerYAnchor, constant: -5)])
    }

    func updateTooltip() {
        statusItem.button?.toolTip = (capsOn ? "CAPS LOCK ON - AutoLangSwitcher" : "AutoLangSwitcher")
            + (newVersion.map { " (version \($0.version) available)" } ?? "")
    }

    // The highest version among the releases' DMGs, whichever release they are on.
    static func newestDMG(_ json: String) -> (version: String, url: URL)? {
        let pattern = "https://github\\.com/AniDavid/AutoLangSwitcher/releases/download/[\\w.-]+/AutoLangSwitcher-(\\d+\\.\\d+\\.\\d+)\\.dmg"
        guard let regex = try? NSRegularExpression(pattern: pattern) else { return nil }
        var best: (version: String, url: URL)?
        for m in regex.matches(in: json, range: NSRange(json.startIndex..., in: json)) {
            guard let whole = Range(m.range, in: json), let part = Range(m.range(at: 1), in: json),
                  let url = URL(string: String(json[whole])) else { continue }
            let version = String(json[part])
            if best == nil || isNewer(version, best!.version) { best = (version, url) }
        }
        return best
    }

    static func isNewer(_ a: String, _ b: String) -> Bool { a.compare(b, options: .numeric) == .orderedDescending }

    static func updateSelfTest() -> Int32 {
        var fails: Int32 = 0
        func check(_ ok: Bool, _ what: String) {
            print((ok ? "ok    " : "FAIL  ") + what)
            if !ok { fails += 1 }
        }
        let base = "https://github.com/AniDavid/AutoLangSwitcher/releases/download/"
        let json = "[{\"tag_name\":\"v1.10.1\",\"assets\":[{\"browser_download_url\":\"\(base)v1.10.1/AutoLangSwitcher.msi\"}]}," +
            "{\"assets\":[{\"browser_download_url\":\"\(base)v1.9.0/AutoLangSwitcher-1.9.0.dmg\"}," +
            "{\"browser_download_url\":\"\(base)v1.9.0/AutoLangSwitcher-1.10.0.dmg\"}]}]"
        let found = newestDMG(json)
        check(found?.version == "1.10.0" && found?.url.absoluteString == base + "v1.9.0/AutoLangSwitcher-1.10.0.dmg",
              "update check: the newest DMG, not a newer release without one")
        check(newestDMG("[{\"browser_download_url\":\"https://example.com/AutoLangSwitcher-9.9.9.dmg\"}]") == nil,
              "update check: only downloads from the project's own releases")
        check(isNewer("1.10.0", "1.9.0") && !isNewer("1.6.3", "1.6.3") && !isNewer("1.6.2", "1.6.3"), "update check: version order")
        return fails
    }
}
