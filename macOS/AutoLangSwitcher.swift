// AutoLangSwitcher for macOS - remembers the keyboard input source you last used in each
// application and restores it when that application becomes active again.
//
// Build: ./build.sh  (needs Apple's Command Line Tools: xcode-select --install)
// Data:  stored in the app's preferences (defaults domain com.autolangswitcher.app).
//        Until the first change, the old com.keyboardmemory.app preferences are read instead.
// Smart Keyboard Auto Switch is in SmartSwitch.swift. The program starts at Main (bottom).

import Cocoa
import Carbon

// MARK: - Input sources (Text Input Sources API)

enum InputSources {
    static func currentID() -> String? {
        guard let src = TISCopyCurrentKeyboardInputSource()?.takeRetainedValue() else { return nil }
        return property(src, kTISPropertyInputSourceID)
    }

    static func property(_ src: TISInputSource, _ key: CFString) -> String? {
        guard let p = TISGetInputSourceProperty(src, key) else { return nil }
        return Unmanaged<CFString>.fromOpaque(p).takeUnretainedValue() as String
    }

    static func find(_ id: String) -> TISInputSource? {
        let filter = [kTISPropertyInputSourceID as String: id] as CFDictionary
        guard let list = TISCreateInputSourceList(filter, false)?.takeRetainedValue() as? [TISInputSource] else {
            return nil
        }
        return list.first
    }

    @discardableResult
    static func select(_ id: String) -> Bool {
        guard let src = find(id) else { return false }
        return TISSelectInputSource(src) == noErr
    }

    static func name(_ id: String?) -> String {
        guard let id = id else { return "unknown" }
        if let src = find(id), let n = property(src, kTISPropertyLocalizedName) { return n }
        return id
    }
}

// MARK: - Menu bar icon

// Keyboard with a "restore" arrow badge - the same design as the Windows tray icon, drawn as a
// one-colour template image so macOS tints it for light and dark menu bars.
enum MenuBarIcon {
    // caps: Caps Lock is on - orange (not a template, so macOS keeps the colour) with an "A" instead of the keys.
    static func make(caps: Bool = false) -> NSImage {
        // Flipped (y points down) so the coordinates match the Windows drawing on a 64x64 grid.
        let img = NSImage(size: NSSize(width: 18, height: 18), flipped: true) { _ in
            guard let ctx = NSGraphicsContext.current else { return false }
            let scale = NSAffineTransform()
            scale.scale(by: 18.0 / 64.0)
            scale.concat()
            (caps ? NSColor.systemOrange : NSColor.black).set()

            // Keyboard body
            NSBezierPath(roundedRect: NSRect(x: 2, y: 12, width: 56, height: 38), xRadius: 9, yRadius: 9).fill()

            // Cut out the keys, the space bar and a ring around the badge
            let c = NSPoint(x: 48, y: 48)
            let r: CGFloat = 14
            ctx.compositingOperation = .destinationOut
            if caps {
                // A bold capital "A" (outline plus its triangular hole), so the state doesn't depend on colour.
                let letter = NSBezierPath()
                letter.windingRule = .evenOdd
                let outline: [NSPoint] = [NSPoint(x: 19, y: 15), NSPoint(x: 29, y: 15), NSPoint(x: 40, y: 47),
                                          NSPoint(x: 32, y: 47), NSPoint(x: 29.5, y: 40), NSPoint(x: 18.5, y: 40),
                                          NSPoint(x: 16, y: 47), NSPoint(x: 8, y: 47)]
                let hole: [NSPoint] = [NSPoint(x: 24, y: 24), NSPoint(x: 27.2, y: 34), NSPoint(x: 20.8, y: 34)]
                for shape in [outline, hole] {
                    letter.move(to: shape[0])
                    shape.dropFirst().forEach { letter.line(to: $0) }
                    letter.close()
                }
                letter.fill()
            } else {
                for row in 0..<2 {
                    for col in 0..<4 {
                        let key = NSRect(x: 8 + CGFloat(col) * 11, y: 18 + CGFloat(row) * 10, width: 7, height: 6)
                        NSBezierPath(roundedRect: key, xRadius: 1.5, yRadius: 1.5).fill()
                    }
                }
                NSBezierPath(roundedRect: NSRect(x: 14, y: 39, width: 24, height: 6), xRadius: 1.5, yRadius: 1.5).fill()
            }
            NSBezierPath(ovalIn: NSRect(x: c.x - r, y: c.y - r, width: 2 * r, height: 2 * r)).fill()

            // Badge disc
            ctx.compositingOperation = .sourceOver
            NSBezierPath(ovalIn: NSRect(x: c.x - r + 2.5, y: c.y - r + 2.5, width: 2 * r - 5, height: 2 * r - 5)).fill()

            // Cut a clockwise arrow into the disc: arc from 300 to 180 degrees, head at the end.
            // With y pointing down, increasing angles (clockwise: false) run clockwise on screen.
            ctx.compositingOperation = .destinationOut
            let ar: CGFloat = 6.5
            let arc = NSBezierPath()
            arc.appendArc(withCenter: c, radius: ar, startAngle: 300, endAngle: 180, clockwise: false)
            arc.lineWidth = 3.2
            arc.lineCapStyle = .round
            arc.stroke()
            let a = CGFloat.pi   // the arc's end angle, 180 degrees
            let (cs, sn) = (cos(a), sin(a))
            let end = NSPoint(x: c.x + ar * cs, y: c.y + ar * sn)
            let head = NSBezierPath()
            head.move(to: NSPoint(x: end.x - sn * 5.5, y: end.y + cs * 5.5))   // tip, along the clockwise tangent
            head.line(to: NSPoint(x: end.x + cs * 4.2, y: end.y + sn * 4.2))
            head.line(to: NSPoint(x: end.x - cs * 4.2, y: end.y - sn * 4.2))
            head.close()
            head.fill()
            return true
        }
        img.isTemplate = !caps
        img.accessibilityDescription = caps ? "AutoLangSwitcher, Caps Lock on" : "AutoLangSwitcher"
        return img
    }
}

// MARK: - App

final class AppDelegate: NSObject, NSApplicationDelegate {
    // Names used when the app was called Keyboard Memory.
    static let legacyBundleID = "com.keyboardmemory.app"
    static let legacyAgentLabel = "com.keyboardmemory.agent"
    static let agentLabel = "com.autolangswitcher.agent"
    static let loginDefaultKey = "startAtLoginPending"   // true: a new install, Start at Login still has to be turned on
    static let timeFormat: DateFormatter = {
        let f = DateFormatter()
        f.dateFormat = "HH:mm:ss.SSS"
        return f
    }()

    let defaultsKey = "layouts"
    var map: [String: String] = [:]      // app bundle id -> input source id
    var locks: [String: String] = [:]    // app bundle id -> input source it is locked to (LanguageRules.swift)
    var starts: [String: String] = [:]   // app bundle id -> input source it starts in
    var launched = Set<String>()         // apps opened that haven't come to the front yet
    var currentApp: String?              // what the input source is remembered by: the app, or in a browser the website
    // Websites in browsers (Browsers.swift)
    var sitesOn = true                   // General tab; off: a browser is one app, as before
    var browser: String?                 // the browser in front, if one is
    var browserPid: pid_t = 0
    var browserTitle: String?            // when it changes (another tab or page), the website is read again
    var browserSite: String?             // the website shown, or the browser if none
    var browserPrivate = false           // a private window: nothing is remembered from it
    var sitesSeen = Set<String>()        // websites shown since a browser was opened, for their Start in rule
    var addedSites = Set<String>()       // typed on the Sites tab, with no language or rule yet
    var askedForAccess = false
    var paused = false
    var capsOn = false
    var capsBadgeOn = true               // General tab: the orange A at the text cursor (CapsBadge.swift)
    var capsBadge: NSPanel?
    var capsBadgeTimer: Timer?
    var capsBadgeSeen: String?           // app and how its text cursor was found, logged when it changes
    let normalIcon = MenuBarIcon.make()
    let capsIcon = MenuBarIcon.make(caps: true)
    var logLines: [String] = []

    // An automatic switch being checked by verifySwitch (same idea as the Windows version).
    var expected: String?        // input source the switch asked for
    var retries = 0              // re-requests already made for this switch
    var failedSource: String?    // source left behind by a failed switch; not the user's choice

    var statusItem: NSStatusItem!
    var pauseItem: NSMenuItem!

    // Settings window parts, built in the extension below
    var settingsWindow: NSWindow?
    var whatsNewWindow: NSWindow?
    var settingsTabs: NSTabView?
    var appsTable: NSTableView?
    var appRows: [(app: String, source: String)] = []
    var sitesTable: NSTableView?         // the Sites tab: the same table, for websites
    var siteRows: [(app: String, source: String)] = []
    var sitesHint: NSTextField?
    var siteField: NSTextField?
    var siteAddButton: NSButton?
    var sitesBox: NSButton?
    var menuTable: NSTableView?          // the table whose right-click menu is open
    var pauseBox: NSButton?
    var loginBox: NSButton?
    var savedListView: NSTextView?
    var logView: NSTextView?
    var smartBox: NSButton?
    var smartRadios: [NSButton] = []   // only suggest, fix automatically
    var smartKeyPopup: NSPopUpButton?
    var keepView: NSTextView?
    var keepShown = Set<String>()   // the words keepView was filled with
    var myWordsView: NSTextView?
    var myShown = Set<String>()     // the same for myWordsView
    var offView: NSTextView?
    var appKeysView: AppKeysView?

    var newVersion: (version: String, url: URL)?   // a newer release, once found (Updates.swift)
    var updateItem: NSMenuItem?
    lazy var helpLangs = Self.helpLanguages()      // the choice on the Help tab (HelpLanguage.swift)
    weak var helpText: NSTextView?
    let appKeysMenu = NSMenu()                     // filled each time it opens

    lazy var smart = SmartSwitch(app: self)
    lazy var appKeys = AppKeys(app: self)
    lazy var niqqud = NiqqudChart(app: self)
    lazy var clickMenu = ClickMenu(app: self)

    func launchAgentURL(_ label: String) -> URL {
        FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/LaunchAgents/\(label).plist")
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        // Only one copy at a time: the one just opened wins, so opening a new version (say from the DMG) replaces an
        // older copy that is still running, instead of quietly quitting and leaving the old one in the menu bar. Copies
        // opened at the same moment (Start at Login and the Dock) must not close each other: only older ones are closed.
        if let id = Bundle.main.bundleIdentifier {
            let me = ProcessInfo.processInfo.processIdentifier
            NSRunningApplication.runningApplications(withBundleIdentifier: id)
                .filter { $0.processIdentifier != me && Self.isOlder($0.processIdentifier, than: me) }.forEach { $0.terminate() }
        }
        // An older Keyboard Memory would fight over the input source; close it.
        NSRunningApplication.runningApplications(withBundleIdentifier: Self.legacyBundleID).forEach { $0.terminate() }

        // Until this app saves its own list, read the one Keyboard Memory left behind (never changed).
        let savedMap = UserDefaults.standard.dictionary(forKey: defaultsKey) as? [String: String]
            ?? UserDefaults(suiteName: Self.legacyBundleID)?.dictionary(forKey: defaultsKey) as? [String: String]
        map = savedMap ?? [:]
        migrateLaunchAgent()
        pointLaunchAgentHere()
        startAtLoginByDefault(newInstall: savedMap == nil)
        setupMenu()
        AXUIElementSetMessagingTimeout(AXUIElementCreateSystemWide(), 1)   // an app that hangs must not hold this one up (6 s else)
        NSApp.servicesProvider = self   // Fix Keyboard Language in the Services menu (SelectionFix.swift)
        NSUpdateDynamicServices()
        smart.load()
        appKeys.load()
        niqqud.load()
        clickMenu.load()
        startUpdateChecks()
        loadRules()
        sitesOn = UserDefaults.standard.object(forKey: Self.sitesKey) as? Bool ?? true
        capsBadgeOn = UserDefaults.standard.object(forKey: Self.capsBadgeKey) as? Bool ?? true
        log("started, \(map.count) app(s) loaded")
        showWhatsNewOnce(newInstall: savedMap == nil)

        NSWorkspace.shared.notificationCenter.addObserver(
            self, selector: #selector(appLaunched(_:)),
            name: NSWorkspace.didLaunchApplicationNotification, object: nil)

        NSWorkspace.shared.notificationCenter.addObserver(
            self, selector: #selector(appActivated(_:)),
            name: NSWorkspace.didActivateApplicationNotification, object: nil)

        DistributedNotificationCenter.default().addObserver(
            self, selector: #selector(inputSourceChanged),
            name: NSNotification.Name(kTISNotifySelectedKeyboardInputSourceChanged as String),
            object: nil, suspensionBehavior: .deliverImmediately)

        if let front = NSWorkspace.shared.frontmostApplication { handleActivation(front) }
    }

    // Was process `a` started before process `b`? NSRunningApplication's own date is missing for one started at login.
    static func isOlder(_ a: pid_t, than b: pid_t) -> Bool {
        func started(_ pid: pid_t) -> (Int, Int32) {
            var info = kinfo_proc(), size = MemoryLayout<kinfo_proc>.stride
            var name: [Int32] = [CTL_KERN, KERN_PROC, KERN_PROC_PID, pid]
            guard sysctl(&name, 4, &info, &size, nil, 0) == 0, size > 0 else { return (0, 0) }
            let t = info.kp_proc.p_un.__p_starttime
            return (Int(t.tv_sec), Int32(t.tv_usec))
        }
        let (x, y) = (started(a), started(b))
        return x == y ? a < b : x < y
    }

    // An edited list on the Words or Smart switch off tab is saved when its box is left; closing the window or quitting
    // doesn't leave it by itself.
    @objc func settingsClosing(_ note: Notification) { settingsWindow?.makeFirstResponder(nil) }
    func applicationWillTerminate(_ notification: Notification) { settingsWindow?.makeFirstResponder(nil) }

    // MARK: Core logic

    @objc func appActivated(_ note: Notification) {
        guard let app = note.userInfo?[NSWorkspace.applicationUserInfoKey] as? NSRunningApplication else { return }
        handleActivation(app)
    }

    func handleActivation(_ app: NSRunningApplication) {
        NSObject.cancelPreviousPerformRequests(withTarget: self, selector: #selector(verifySwitch), object: nil)
        smart.switched(to: app.processIdentifier)
        expected = nil
        failedSource = nil
        guard let id = app.bundleIdentifier ?? app.executableURL?.lastPathComponent else { return }
        // Our own Settings window: don't record source changes made while it is in front.
        if id == Bundle.main.bundleIdentifier {
            currentApp = nil
            return
        }
        let justLaunched = launched.remove(id) != nil
        browser = nil
        browserPrivate = false
        if sitesOn && !paused && Browsers.ids.contains(id) {
            browser = id
            browserPid = app.processIdentifier
            browserTitle = Browsers.title(browserPid)
            if !AXIsProcessTrusted() && !askedForAccess {
                askedForAccess = true   // once: macOS shows its own request
                let options = [kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String: true] as CFDictionary
                _ = AXIsProcessTrustedWithOptions(options)
                log("websites in browsers need the Accessibility permission (System Settings > Privacy & Security > Accessibility)")
            }
            lookAtBrowser()
            if browserPrivate { log("focus \(id): private window, nothing is remembered from it") }
            switchTo(browserSite ?? id, launched: justLaunched)
            return
        }
        switchTo(id, launched: justLaunched)
    }

    // Reads the website in the browser in front, and whether its window is private.
    func lookAtBrowser() {
        guard let b = browser else { return }
        let seen = Browsers.look(browserPid)
        browserPrivate = seen.isPrivate
        browserSite = b
        if let host = seen.host {
            let key = Browsers.prefix + host
            // In a private window a website not seen before gets the browser's language, and its name isn't kept.
            if !browserPrivate || map[key] != nil || locks[key] != nil || starts[key] != nil { browserSite = key }
        }
    }

    // While a browser is in front: another tab or page may be another website, and the address field has the
    // browser's own input source. Called by a timer.
    @objc func checkBrowser() {
        guard let b = browser, sitesOn, !paused, expected == nil,
              NSWorkspace.shared.frontmostApplication?.processIdentifier == browserPid else { return }
        let title = Browsers.title(browserPid)
        if title != browserTitle {
            browserTitle = title
            lookAtBrowser()
        }
        let key = Browsers.inAddressField(browserPid) ? b : browserSite ?? b
        if key != currentApp { switchTo(key, launched: false) }
    }

    // Gives the app (or website) id its input source.
    func switchTo(_ id: String, launched appLaunched: Bool) {
        NSObject.cancelPreviousPerformRequests(withTarget: self, selector: #selector(verifySwitch), object: nil)
        expected = nil
        failedSource = nil
        currentApp = id
        if paused { return }

        let cur = InputSources.currentID()
        // A website's Start in applies the first time it is shown after a browser was opened.
        let justLaunched = Browsers.isSite(id) ? sitesSeen.insert(id).inserted : appLaunched
        var found = Self.wanted(lock: locks[id], start: starts[id], launched: justLaunched, remembered: map[id])
        if found == nil, Browsers.isSite(id), let b = browser {
            found = Self.wanted(lock: locks[b], start: nil, launched: false, remembered: map[b])   // a new website: the browser's
        }
        guard let wanted = found else {
            if let cur = cur { record(id, cur) }   // first time we see this app: remember what it starts with
            return
        }
        let why = justLaunched && starts[id] == wanted ? " (start input source)" : locks[id] == wanted ? " (locked)" : ""
        if InputSources.find(wanted) == nil {
            log("focus \(id): saved input source \(InputSources.name(wanted)) is not enabled, skipping")
            return
        }
        log("auto switch \(id): \(InputSources.name(cur)) -> \(InputSources.name(wanted))\(why)")
        if wanted != cur { InputSources.select(wanted) }
        // Check shortly that the switch stuck; source changes are not recorded until then.
        expected = wanted
        retries = 0
        perform(#selector(verifySwitch), with: nil, afterDelay: 0.6)
    }

    @objc func verifySwitch() {
        guard let want = expected, let app = currentApp else { return }
        let cur = InputSources.currentID()
        if cur == want {
            expected = nil
            return
        }
        if retries < 2 {
            retries += 1
            InputSources.select(want)
            log("auto switch retry \(retries) \(app): \(InputSources.name(cur)) -> \(InputSources.name(want))")
            perform(#selector(verifySwitch), with: nil, afterDelay: 0.5)
            return
        }
        // Keep the remembered source instead of mistaking the unchanged one for the user's choice.
        log("auto switch FAILED \(app): still \(InputSources.name(cur)), keeping \(InputSources.name(want))")
        failedSource = cur
        expected = nil
    }

    // The user switched input source (menu, Ctrl+Space, Globe key...), or we did.
    @objc func inputSourceChanged() {
        guard !paused, expected == nil, !browserPrivate, let app = currentApp,
              let cur = InputSources.currentID(), cur != failedSource else { return }
        record(app, cur)
    }

    func record(_ app: String, _ source: String) {
        if isLocked(app) || browserPrivate { return }   // a switch inside a locked app or a private window isn't remembered
        let old = map[app]
        guard old != source else { return }
        map[app] = source
        save()
        // Automatic switches set the remembered source, so any other change came from the user.
        if let old = old {
            log("manual switch \(app): \(InputSources.name(old)) -> \(InputSources.name(source))")
        } else {
            log("remember new app \(app): \(InputSources.name(source))")
        }
    }

    func save() {
        UserDefaults.standard.set(map, forKey: defaultsKey)
    }

    // MARK: Debug log (shown on the Log tab)

    func log(_ msg: String) {
        logLines.append(Self.timeFormat.string(from: Date()) + "  " + msg)
        if logLines.count > 500 { logLines.removeFirst(logLines.count - 500) }
    }

    // MARK: Menu bar

    @objc func checkCapsLock() {
        let on = CGEventSource.flagsState(.combinedSessionState).contains(.maskAlphaShift)
        guard on != capsOn, let button = statusItem.button else { return }
        capsOn = on
        button.image = on ? capsIcon : normalIcon
        updateTooltip()
        updateCapsBadge()
    }

    func setupMenu() {
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        if let button = statusItem.button {
            button.image = normalIcon
            button.toolTip = "AutoLangSwitcher"
        }
        // Caps Lock indicator. Polling the modifier state needs no special permission (a key monitor would).
        Timer.scheduledTimer(timeInterval: 0.3, target: self, selector: #selector(checkCapsLock),
                             userInfo: nil, repeats: true)
        Timer.scheduledTimer(timeInterval: 0.3, target: self, selector: #selector(checkBrowser),
                             userInfo: nil, repeats: true)

        let menu = NSMenu()
        let settings = NSMenuItem(title: "Settings…", action: #selector(showSettings), keyEquivalent: ",")
        settings.target = self
        menu.addItem(settings)
        let help = NSMenuItem(title: "Help", action: #selector(showHelp), keyEquivalent: "")
        help.target = self
        menu.addItem(help)

        pauseItem = NSMenuItem(title: "Pause", action: #selector(togglePause), keyEquivalent: "")
        pauseItem.target = self
        menu.addItem(pauseItem)
        let keysItem = NSMenuItem(title: "App keys", action: nil, keyEquivalent: "")
        appKeysMenu.delegate = self   // menuNeedsUpdate (LanguageRules.swift)
        keysItem.submenu = appKeysMenu
        menu.addItem(keysItem)
        menu.addItem(.separator())

        let update = NSMenuItem(title: "Check for Updates…", action: #selector(updateItemClicked), keyEquivalent: "")
        update.target = self
        menu.addItem(update)
        updateItem = update

        let about = NSMenuItem(title: "About AutoLangSwitcher", action: #selector(showAbout), keyEquivalent: "")
        about.target = self
        menu.addItem(about)
        menu.addItem(NSMenuItem(title: "Quit AutoLangSwitcher",
                                action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q"))
        statusItem.menu = menu
    }

    func displayName(_ bundleID: String) -> String {
        if Browsers.isSite(bundleID) { return Browsers.host(ofKey: bundleID) }
        if let url = NSWorkspace.shared.urlForApplication(withBundleIdentifier: bundleID) {
            return FileManager.default.displayName(atPath: url.path)
                .replacingOccurrences(of: ".app", with: "")
        }
        return bundleID
    }

    // Standard macOS About panel; the version comes from Info.plist (set in build.sh).
    // Edit the credit lines here (the Windows version has the same text in AutoLangSwitcherContext.cs).
    @objc func showAbout() {
        let credits = """
            Remembers the keyboard language you use in each program and switches back to it when you return.

            Created by AniDavid
            Built with the help of Claude (Anthropic)

            Download page:
            """ + " "
        let attributes: [NSAttributedString.Key: Any] = [
            .font: NSFont.systemFont(ofSize: NSFont.smallSystemFontSize),
            .foregroundColor: NSColor.labelColor,
        ]
        let text = NSMutableAttributedString(string: credits, attributes: attributes)
        var linked = attributes
        linked[.link] = URL(string: "https://anidavid.github.io/AutoLangSwitcher/")
        text.append(NSAttributedString(string: "anidavid.github.io/AutoLangSwitcher", attributes: linked))
        NSApp.activate(ignoringOtherApps: true)   // menu bar apps are in the background; bring the panel forward
        NSApp.orderFrontStandardAboutPanel(options: [
            .credits: text,
        ])
    }

    func setPaused(_ value: Bool) {
        let resumed = paused && !value
        paused = value
        pauseItem.state = value ? .on : .off
        pauseBox?.state = value ? .on : .off
        // Look at the app in front as if it just came there (the website in a browser too).
        if resumed, let front = NSWorkspace.shared.frontmostApplication { handleActivation(front) }
    }

    @objc func togglePause() {
        setPaused(!paused)
    }

    func forgetAll(sites: Bool) {
        let alert = NSAlert()
        alert.messageText = "Forget the remembered input source for all \(sites ? "websites" : "apps")?"
        alert.addButton(withTitle: "Forget All")
        alert.addButton(withTitle: "Cancel")
        NSApp.activate(ignoringOtherApps: true)
        if alert.runModal() == .alertFirstButtonReturn {
            map = map.filter { Browsers.isSite($0.key) != sites }
            save()
        }
    }

    // MARK: Start at login
    // A LaunchAgent in ~/Library/LaunchAgents starts the app at login.

    var loginEnabled: Bool {
        let fm = FileManager.default
        return fm.fileExists(atPath: launchAgentURL(Self.agentLabel).path)
            || fm.fileExists(atPath: launchAgentURL(Self.legacyAgentLabel).path)
    }

    func writeLaunchAgent() {
        guard let exe = Bundle.main.executablePath else { return }
        let url = launchAgentURL(Self.agentLabel)
        try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        let plist: NSDictionary = [
            "Label": Self.agentLabel,
            "ProgramArguments": [exe],
            "RunAtLoad": true,
            "ProcessType": "Interactive",
        ]
        plist.write(to: url, atomically: true)
    }

    // Keyboard Memory's LaunchAgent points at the old app. Replace it, removing the old one
    // only once the new one exists.
    func migrateLaunchAgent() {
        let fm = FileManager.default
        let legacy = launchAgentURL(Self.legacyAgentLabel)
        guard fm.fileExists(atPath: legacy.path) else { return }
        if !fm.fileExists(atPath: launchAgentURL(Self.agentLabel).path) { writeLaunchAgent() }
        if fm.fileExists(atPath: launchAgentURL(Self.agentLabel).path) { try? fm.removeItem(at: legacy) }
    }

    // Start at Login opens the copy in use, so an older copy somewhere else (an earlier build.sh one in ~/Applications)
    // doesn't come back at the next login.
    func pointLaunchAgentHere() {
        guard Self.isInstalled(Bundle.main.bundlePath),
              let agent = NSDictionary(contentsOf: launchAgentURL(Self.agentLabel)),
              let args = agent["ProgramArguments"] as? [String], args.first != Bundle.main.executablePath else { return }
        writeLaunchAgent()
        log("Start at Login now opens \(Bundle.main.bundlePath) (was \(args.first ?? "?"))")
    }

    // A new install starts at login unless the user turns that off. Done once, so unticking the box sticks, and an
    // app that was already in use keeps the choice its user made.
    func startAtLoginByDefault(newInstall: Bool) {
        let defaults = UserDefaults.standard
        if defaults.object(forKey: Self.loginDefaultKey) == nil { defaults.set(newInstall, forKey: Self.loginDefaultKey) }
        // Opened straight from the DMG: wait until it runs from where it is installed.
        guard defaults.bool(forKey: Self.loginDefaultKey), Self.isInstalled(Bundle.main.bundlePath) else { return }
        if loginEnabled || setLogin(true) { defaults.set(false, forKey: Self.loginDefaultKey) }
    }

    // False on a mounted disk image, and in the temporary place macOS runs a just downloaded app from:
    // a LaunchAgent pointing there would stop working.
    static func isInstalled(_ path: String) -> Bool {
        !path.hasPrefix("/Volumes/") && !path.contains("/AppTranslocation/")
    }

    // Returns the state read back from disk after the change.
    func setLogin(_ enable: Bool) -> Bool {
        if enable {
            writeLaunchAgent()
        } else {
            try? FileManager.default.removeItem(at: launchAgentURL(Self.agentLabel))
            try? FileManager.default.removeItem(at: launchAgentURL(Self.legacyAgentLabel))
        }
        let on = loginEnabled
        log("start at login: " + (on ? "on" : "off"))
        return on
    }
}

// MARK: - Settings window
// Same tabs as the Windows version (SettingsWindow.cs).

extension AppDelegate: NSTableViewDataSource, NSTableViewDelegate, NSTabViewDelegate, NSTextViewDelegate {

    @objc func showSettings() {
        if settingsWindow == nil { buildSettingsWindow() }
        refreshSelectedTab()
        NSApp.activate(ignoringOtherApps: true)   // menu bar apps are in the background
        settingsWindow?.makeKeyAndOrderFront(nil)
    }

    // Menu bar menu > Help: the Settings window, on the Help tab.
    @objc func showHelp() { showSettingsTab("Help") }

    func showSettingsTab(_ name: String) {
        if settingsWindow == nil { buildSettingsWindow() }
        settingsTabs?.selectTabViewItem(withIdentifier: name)
        showSettings()
    }

    func buildSettingsWindow() {
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 700, height: 440),
                              styleMask: [.titled, .closable, .miniaturizable, .resizable],
                              backing: .buffered, defer: false)
        window.title = "AutoLangSwitcher Settings"
        window.minSize = NSSize(width: 420, height: 320)
        window.isReleasedWhenClosed = false   // reused each time Settings is opened
        window.center()

        let tabs = NSTabView()
        tabs.addTabViewItem(tabItem("Apps", appsTab(sites: false)))
        tabs.addTabViewItem(tabItem("Sites", appsTab(sites: true)))
        tabs.addTabViewItem(tabItem("General", generalTab()))
        tabs.addTabViewItem(tabItem("Smart switch off", offAppsTab()))
        tabs.addTabViewItem(tabItem("Words", wordsTab()))
        let keysView = AppKeysView(appKeys)
        appKeysView = keysView
        tabs.addTabViewItem(tabItem("App keys", keysView))
        tabs.addTabViewItem(tabItem("Saved list", savedListTab()))
        tabs.addTabViewItem(tabItem("Log", logTab()))
        tabs.addTabViewItem(tabItem("What's new", whatsNewTab()))
        tabs.addTabViewItem(tabItem("Help", helpTab()))
        tabs.delegate = self   // set after adding, so building the tabs doesn't trigger a refresh

        let content = NSView()
        tabs.translatesAutoresizingMaskIntoConstraints = false
        content.addSubview(tabs)
        NSLayoutConstraint.activate([
            tabs.topAnchor.constraint(equalTo: content.topAnchor, constant: 12),
            tabs.leadingAnchor.constraint(equalTo: content.leadingAnchor, constant: 12),
            tabs.trailingAnchor.constraint(equalTo: content.trailingAnchor, constant: -12),
            tabs.bottomAnchor.constraint(equalTo: content.bottomAnchor, constant: -12),
        ])
        window.contentView = content
        settingsTabs = tabs
        settingsWindow = window
        NotificationCenter.default.addObserver(self, selector: #selector(settingsClosing(_:)), name: NSWindow.willCloseNotification, object: window)
    }

    // Reload the visible tab each time it is shown, so it is never out of date.
    func tabView(_ tabView: NSTabView, didSelect tabViewItem: NSTabViewItem?) {
        refreshSelectedTab()
    }

    func refreshSelectedTab() {
        pauseBox?.state = paused ? .on : .off
        switch settingsTabs?.selectedTabViewItem?.identifier as? String {
        case "Apps", "Sites": fillApps()
        case "General":
            loginBox?.state = loginEnabled ? .on : .off
        // Not while the box is being edited.
        case "Words":   // a fix undone since, or the Control + right-click menu, adds words
            if settingsWindow?.firstResponder !== keepView { showKeepWords() }
            if settingsWindow?.firstResponder !== myWordsView { showMyWords() }
        case "Smart switch off": if settingsWindow?.firstResponder !== offView { offView?.string = smart.offAppsText }
        case "App keys": appKeysView?.refresh()
        case "Saved list": fillSavedList()
        case "Log": fillLog()
        default: break
        }
    }

    // MARK: Layout helpers

    func tabItem(_ label: String, _ view: NSView) -> NSTabViewItem {
        let item = NSTabViewItem(identifier: label)
        item.label = label
        view.autoresizingMask = [.width, .height]   // follow the tab view when the window is resized
        item.view = view
        return item
    }

    // A tab page: the main view fills it, with an optional row of buttons along the bottom.
    func page(_ main: NSView, _ buttons: [NSView]) -> NSView {
        let v = NSView(frame: NSRect(x: 0, y: 0, width: 520, height: 360))
        main.translatesAutoresizingMaskIntoConstraints = false
        v.addSubview(main)
        var c = [
            main.topAnchor.constraint(equalTo: v.topAnchor, constant: 12),
            main.leadingAnchor.constraint(equalTo: v.leadingAnchor, constant: 12),
            main.trailingAnchor.constraint(equalTo: v.trailingAnchor, constant: -12),
        ]
        if buttons.isEmpty {
            c.append(main.bottomAnchor.constraint(equalTo: v.bottomAnchor, constant: -12))
        } else {
            let bar = NSStackView(views: buttons)
            bar.orientation = .horizontal
            bar.translatesAutoresizingMaskIntoConstraints = false
            v.addSubview(bar)
            c += [
                bar.topAnchor.constraint(equalTo: main.bottomAnchor, constant: 8),
                bar.leadingAnchor.constraint(equalTo: v.leadingAnchor, constant: 12),
                bar.trailingAnchor.constraint(lessThanOrEqualTo: v.trailingAnchor, constant: -12),
                bar.bottomAnchor.constraint(equalTo: v.bottomAnchor, constant: -12),
            ]
        }
        NSLayoutConstraint.activate(c)
        return v
    }

    func makeTextView() -> (NSScrollView, NSTextView) {
        let scroll = NSTextView.scrollableTextView()
        let text = scroll.documentView as! NSTextView
        text.isEditable = false
        text.font = NSFont.monospacedSystemFont(ofSize: 11, weight: .regular)
        return (scroll, text)
    }

    // MARK: Apps tab

    // The Apps tab (programs) or the Sites tab (websites in browsers): the same table of input sources and rules.
    func appsTab(sites: Bool) -> NSView {
        let table = NSTableView()
        var columns = [("app", sites ? "Website" : "Program", CGFloat(130)), ("source", "Input source", CGFloat(90)),
                       ("start", "Start in", CGFloat(120)), ("lock", "Locked to", CGFloat(120))]
        if !sites { columns.append(("smart", "Smart", CGFloat(60))) }   // smart switch is set per app, not per website
        for (id, title, width) in columns {
            let col = NSTableColumn(identifier: NSUserInterfaceItemIdentifier(id))
            col.title = title
            if id == "smart" { col.headerToolTip = "Smart Keyboard Auto Switch on in this app" }
            // The rule columns' headers in the colours of their set cells (rulePopup in LanguageRules.swift).
            if id == "start" || id == "lock" {
                col.headerCell.attributedStringValue = NSAttributedString(string: title, attributes: [
                    .foregroundColor: id == "lock" ? NSColor.systemOrange : NSColor.systemBlue,
                    .font: NSFont.systemFont(ofSize: NSFont.smallSystemFontSize)])
            }
            col.width = width
            table.addTableColumn(col)
        }
        table.allowsMultipleSelection = true
        table.usesAlternatingRowBackgroundColors = true
        table.rowHeight = 22   // room for the popups
        table.gridStyleMask = [.solidHorizontalGridLineMask, .solidVerticalGridLineMask]
        table.dataSource = self
        table.delegate = self
        let scroll = NSScrollView()
        scroll.documentView = table
        scroll.hasVerticalScroller = true
        scroll.borderType = .bezelBorder
        if sites { sitesTable = table } else { appsTable = table }
        // Right-click (or Control-click, or double-click) an app for its menu; it applies to all selected apps.
        let menu = NSMenu()
        menu.delegate = self   // filled in menuNeedsUpdate (LanguageRules.swift)
        table.menu = menu
        table.target = self
        table.doubleAction = #selector(appDoubleClicked(_:))

        let removeAll = NSButton(title: "Remove all", target: self, action: sites ? #selector(removeAllSites) : #selector(removeAllApps))
        let hint = NSTextField(wrappingLabelWithString: "Click a Start in or Locked to cell to choose an input source. " +
                               "Right-click to forget an app, or to change several selected apps at once.")
        hint.textColor = .secondaryLabelColor
        hint.font = NSFont.systemFont(ofSize: NSFont.smallSystemFontSize)
        hint.preferredMaxLayoutWidth = sites ? 220 : 440
        if !sites { return page(scroll, [removeAll, hint]) }
        // Add a website before visiting it, to give it a Start in or Locked to input source.
        let field = NSTextField(string: "")
        field.placeholderString = "web.whatsapp.com"
        field.widthAnchor.constraint(equalToConstant: 150).isActive = true
        field.target = self
        field.action = #selector(addSite)   // Return
        let add = NSButton(title: "Add", target: self, action: #selector(addSite))
        siteField = field
        siteAddButton = add
        sitesHint = hint
        return page(scroll, [removeAll, field, add, hint])
    }

    @objc func addSite() {
        guard let host = Browsers.hostOf(siteField?.stringValue ?? "") else {
            NSSound.beep()
            return
        }
        addedSites.insert(Browsers.prefix + host)
        siteField?.stringValue = ""
        fillApps()
    }

    @objc func removeAllSites() {
        forgetAll(sites: true)
        fillApps()
    }

    // The rows of the Apps or the Sites table.
    func rows(_ table: NSTableView?) -> [(app: String, source: String)] {
        table != nil && table === sitesTable ? siteRows : appRows
    }

    func fillApps() {
        // Remembered apps, plus locked ones that never got a remembered input source.
        let all = Set(map.keys).union(locks.keys).union(starts.keys).union(addedSites).map { (app: $0, source: map[$0] ?? "") }
            .sorted { displayName($0.app).lowercased() < displayName($1.app).lowercased() }
        appRows = all.filter { !Browsers.isSite($0.app) }
        siteRows = all.filter { Browsers.isSite($0.app) }
        appsTable?.reloadData()
        sitesTable?.reloadData()
        sitesHint?.stringValue = sitesOn ? "Websites you used in a browser. Type one to add it, then choose its input source."
                                         : "Off: each browser has one input source. Turn it on on the General tab."
        siteField?.isEnabled = sitesOn
        siteAddButton?.isEnabled = sitesOn
    }

    func numberOfRows(in tableView: NSTableView) -> Int {
        rows(tableView).count
    }

    func tableView(_ tableView: NSTableView, viewFor tableColumn: NSTableColumn?, row: Int) -> NSView? {
        let r = rows(tableView)[row]
        let column = tableColumn?.identifier.rawValue
        // Start in / Locked to: a popup of the enabled input sources; Smart switch: a tick box. Changes apply right away.
        if column == "start" || column == "lock" {
            let cell = rulePopup(app: r.app, lock: column == "lock", row: row)
            // Websites' rules do nothing while the feature is off: greyed out.
            if tableView === sitesTable && !sitesOn { (cell.subviews.first as? NSControl)?.isEnabled = false }
            return cell
        }
        if column == "smart" {
            let box = NSButton(checkboxWithTitle: "", target: self, action: #selector(smartBoxClicked(_:)))
            box.state = smart.isOff(r.app) ? .off : .on
            box.tag = row
            return box
        }
        let isApp = column == "app"
        let text = isApp ? displayName(r.app) : r.source.isEmpty ? "" : InputSources.name(r.source)
        let field = NSTextField(labelWithString: text)
        field.lineBreakMode = .byTruncatingTail
        if isApp { field.toolTip = r.app }
        // Centred in the row, like the popups next to it.
        let cell = NSView()
        field.translatesAutoresizingMaskIntoConstraints = false
        cell.addSubview(field)
        NSLayoutConstraint.activate([field.leadingAnchor.constraint(equalTo: cell.leadingAnchor, constant: 2),
                                     field.trailingAnchor.constraint(lessThanOrEqualTo: cell.trailingAnchor),
                                     field.centerYAnchor.constraint(equalTo: cell.centerYAnchor)])
        return cell
    }

    @objc func smartOffForSelected() { setSelectedAppsOff(true) }
    @objc func smartOnForSelected() { setSelectedAppsOff(false) }

    func setSelectedAppsOff(_ off: Bool) {
        smart.setAppsOff(selectedApps(), off)
        fillApps()
    }

    @objc func removeSelectedApps() {
        let apps = selectedApps()
        apps.forEach { map.removeValue(forKey: $0); addedSites.remove($0) }
        if apps.contains(where: { locks[$0] != nil }) { setRule(apps, lock: true, nil) }
        if apps.contains(where: { starts[$0] != nil }) { setRule(apps, lock: false, nil) }
        save()
        fillApps()
    }

    @objc func removeAllApps() {
        forgetAll(sites: false)
        fillApps()
    }

    // MARK: General tab

    func generalTab() -> NSView {
        let pause = NSButton(checkboxWithTitle: "Pause (stop switching input sources for now)",
                             target: self, action: #selector(pauseBoxClicked(_:)))
        let login = NSButton(checkboxWithTitle: "Start at Login", target: self, action: #selector(loginBoxClicked(_:)))
        pauseBox = pause
        loginBox = login
        let smartOn = NSButton(checkboxWithTitle: "Smart Keyboard Auto Switch: fix words typed in the wrong input source",
                               target: self, action: #selector(smartChanged(_:)))
        let note = NSTextField(wrappingLabelWithString: "Reads your typing to check each finished word. Nothing is saved or sent, except the word lists on the Words tab. " +
                               "Needs the Accessibility permission.")
        note.font = NSFont.systemFont(ofSize: NSFont.smallSystemFontSize)
        note.textColor = .secondaryLabelColor
        note.preferredMaxLayoutWidth = 440
        // Radio buttons with the same action in the same view work as one group.
        let suggest = NSButton(radioButtonWithTitle: "Only suggest (press the fix key to fix the word)",
                               target: self, action: #selector(smartChanged(_:)))
        let auto = NSButton(radioButtonWithTitle: "Fix automatically", target: self, action: #selector(smartChanged(_:)))
        smartOn.state = smart.on ? .on : .off
        (smart.auto ? auto : suggest).state = .on
        smartBox = smartOn
        smartRadios = [suggest, auto]
        let keyPopup = NSPopUpButton(frame: .zero, pullsDown: false)
        keyPopup.addItems(withTitles: SmartSwitch.fixKeys.map { $0.name })
        keyPopup.selectItem(at: smart.fixKey)
        keyPopup.target = self
        keyPopup.action = #selector(smartChanged(_:))
        smartKeyPopup = keyPopup
        let keyRow = NSStackView(views: [NSTextField(labelWithString: "Fix key:"), keyPopup,
                                         NSTextField(labelWithString: "(also undoes a fix, or changes the last word)")])
        let smartGroup = NSStackView(views: [note, suggest, auto, keyRow])
        smartGroup.orientation = .vertical
        smartGroup.alignment = .leading
        smartGroup.spacing = 6
        smartGroup.edgeInsets = NSEdgeInsets(top: 0, left: 20, bottom: 0, right: 0)
        updateSmartControls()
        let sites = NSButton(checkboxWithTitle: "Remember the input source per website in browsers (the Sites tab)",
                             target: self, action: #selector(sitesBoxClicked(_:)))
        sites.state = sitesOn ? .on : .off
        sitesBox = sites
        let menu = NSButton(checkboxWithTitle: "Show this app's menu on Control + right-click", target: self, action: #selector(clickMenuBoxClicked(_:)))
        menu.state = clickMenu.on ? .on : .off
        let caps = NSButton(checkboxWithTitle: "Show an orange A next to the text cursor while Caps Lock is on",
                            target: self, action: #selector(capsBadgeBoxClicked(_:)))
        caps.state = capsBadgeOn ? .on : .off
        let updates = NSButton(checkboxWithTitle: "Check for updates once a day", target: self, action: #selector(updatesBoxClicked(_:)))
        updates.state = UserDefaults.standard.object(forKey: Self.updateKey) as? Bool ?? true ? .on : .off
        let stack = NSStackView(views: [pause, login, updates, caps, sites, menu, smartOn, smartGroup])
        let withChart = Set(SmartSwitch.keyboardLayouts().filter { !NiqqudChart.marks($0).isEmpty }.map(NiqqudChart.chartLang))
        var row = 4   // after the Caps Lock one
        for (i, chart) in NiqqudChart.charts.enumerated() where withChart.contains(chart.lang) {
            let box = NSButton(checkboxWithTitle: chart.text, target: self, action: #selector(chartBoxClicked(_:)))
            box.tag = i
            box.state = niqqud.on.contains(chart.lang) ? .on : .off
            stack.insertArrangedSubview(box, at: row)
            row += 1
        }
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.spacing = 10
        let v = NSView(frame: NSRect(x: 0, y: 0, width: 520, height: 360))
        stack.translatesAutoresizingMaskIntoConstraints = false
        v.addSubview(stack)
        NSLayoutConstraint.activate([
            stack.topAnchor.constraint(equalTo: v.topAnchor, constant: 16),
            stack.leadingAnchor.constraint(equalTo: v.leadingAnchor, constant: 16),
        ])
        return v
    }

    static let sitesKey = "sitesInBrowsers"

    @objc func sitesBoxClicked(_ sender: NSButton) {
        sitesOn = sender.state == .on
        UserDefaults.standard.set(sitesOn, forKey: Self.sitesKey)
        log("websites in browsers: \(sitesOn ? "on" : "off")")
        browserTitle = nil   // read the website again
        if !sitesOn {
            browser = nil
            browserPrivate = false
        } else if let front = NSWorkspace.shared.frontmostApplication {
            handleActivation(front)
        }
    }

    @objc func pauseBoxClicked(_ sender: NSButton) {
        setPaused(sender.state == .on)   // also updates the menu bar item
    }

    @objc func smartChanged(_ sender: Any) {
        smart.set(on: smartBox?.state == .on, auto: smartRadios.last?.state == .on,
                  key: max(smartKeyPopup?.indexOfSelectedItem ?? 0, 0))
        updateSmartControls()
    }

    func updateSmartControls() {
        smartRadios.forEach { $0.isEnabled = smart.on }
        smartKeyPopup?.isEnabled = smart.on
        keepView?.isEditable = smart.on
        myWordsView?.isEditable = smart.on
    }

    func showKeepWords() {
        keepView?.string = smart.keepWordsText
        keepShown = smart.keepWords
    }

    @objc func saveKeepWords() {
        // Words added by an undo since the box was filled aren't in it: keep them.
        smart.setKeepWords(keepView?.string ?? "", keeping: smart.keepWords.subtracting(keepShown))
        showKeepWords()
        smart.setMyWords(myWordsView?.string ?? "", keeping: SmartSwitch.myWords.subtracting(myShown))
        showMyWords()
    }

    func showMyWords() {
        myWordsView?.string = smart.myWordsText
        myShown = SmartSwitch.myWords
    }

    func textDidEndEditing(_ note: Notification) {
        if note.object as? NSTextView === offView { saveOffApps() } else { saveKeepWords() }
    }

    // MARK: Words tab: My words (real words the dictionary lacks) above the never-change list (as typed)

    func wordsTab() -> NSView {
        func wordList(_ label: String) -> (NSTextField, NSScrollView, NSTextView) {
            let title = NSTextField(wrappingLabelWithString: label)
            title.preferredMaxLayoutWidth = 480
            let (scroll, text) = makeTextView()
            text.isEditable = true
            text.delegate = self
            scroll.borderType = .bezelBorder
            scroll.translatesAutoresizingMaskIntoConstraints = false
            NSLayoutConstraint.activate([scroll.widthAnchor.constraint(equalToConstant: 480),
                                         scroll.heightAnchor.constraint(equalToConstant: 100)])
            return (title, scroll, text)
        }
        let (myTitle, myScroll, myText) = wordList("My words: slang, names and other real words the dictionary doesn't know, in any of your languages. " +
                                                   "Write each word in its own language's letters; one list serves all your keyboards. " +
                                                   "They are left alone, and fixed when typed on the wrong keyboard. One per line.")
        myWordsView = myText
        showMyWords()
        let (keepTitle, keepScroll, keepText) = wordList("Never change these words, written as they come out when typed. " +
                                                         "A word goes here when you undo its fix.")
        keepView = keepText
        showKeepWords()
        let save = NSButton(title: "Save lists", target: self, action: #selector(saveKeepWords))
        let stack = NSStackView(views: [myTitle, myScroll, keepTitle, keepScroll, save])
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.spacing = 6
        stack.setCustomSpacing(16, after: myScroll)
        updateSmartControls()
        let v = NSView(frame: NSRect(x: 0, y: 0, width: 520, height: 360))
        stack.translatesAutoresizingMaskIntoConstraints = false
        v.addSubview(stack)
        NSLayoutConstraint.activate([
            stack.topAnchor.constraint(equalTo: v.topAnchor, constant: 16),
            stack.leadingAnchor.constraint(equalTo: v.leadingAnchor, constant: 16),
        ])
        return v
    }

    func offAppsTab() -> NSView {
        let (scroll, text) = makeTextView()
        text.isEditable = true
        text.delegate = self
        offView = text
        let label = NSTextField(wrappingLabelWithString: "Smart Keyboard Auto Switch stays off in these apps (bundle ids, one per line; " +
                                "\"com.jetbrains.*\" matches a family). Code editors and terminals are here to start with: " +
                                "keys there can be commands, and auto-complete changes the text.")
        label.preferredMaxLayoutWidth = 480
        let column = NSStackView(views: [label, scroll])
        column.orientation = .vertical
        column.alignment = .leading
        column.spacing = 8
        scroll.translatesAutoresizingMaskIntoConstraints = false
        NSLayoutConstraint.activate([scroll.widthAnchor.constraint(equalTo: column.widthAnchor)])
        let save = NSButton(title: "Save", target: self, action: #selector(saveOffApps))
        return page(column, [save])
    }

    @objc func saveOffApps() {
        smart.setOffApps(offView?.string ?? "")
        offView?.string = smart.offAppsText
    }

    @objc func loginBoxClicked(_ sender: NSButton) {
        UserDefaults.standard.set(false, forKey: Self.loginDefaultKey)   // the user's own choice from now on
        sender.state = setLogin(sender.state == .on) ? .on : .off   // show what is really on disk
    }

    // MARK: Saved list tab (Windows shows its settings file here; macOS keeps the list in preferences)

    func savedListTab() -> NSView {
        let (scroll, text) = makeTextView()
        savedListView = text
        let refresh = NSButton(title: "Refresh", target: self, action: #selector(fillSavedList))
        return page(scroll, [refresh])
    }

    @objc func fillSavedList() {
        let domain = Bundle.main.bundleIdentifier ?? "com.autolangswitcher.app"
        var s = "Stored in macOS preferences: ~/Library/Preferences/\(domain).plist\n"
        s += "Format: app id = input source id ; name\n\n"
        if map.isEmpty { s += "(no apps remembered yet)\n" }
        for (app, source) in map.sorted(by: { $0.key < $1.key }) {
            s += "\(app) = \(source) ; \(InputSources.name(source))\n"
        }
        savedListView?.string = s
    }

    // MARK: Log tab

    func logTab() -> NSView {
        let (scroll, text) = makeTextView()
        logView = text
        let refresh = NSButton(title: "Refresh", target: self, action: #selector(fillLog))
        let copy = NSButton(title: "Copy all", target: self, action: #selector(copyLog))
        let clear = NSButton(title: "Clear", target: self, action: #selector(clearLog))
        let legend = NSTextField(labelWithString: "Blue: you switched   Green: app switched   Purple: smart switch   Gray: focus   Red: problem")
        legend.font = NSFont.systemFont(ofSize: NSFont.smallSystemFontSize)
        legend.textColor = .secondaryLabelColor
        return page(scroll, [refresh, copy, clear, legend])
    }

    @objc func fillLog() {
        guard let text = logView else { return }
        let font = NSFont.monospacedSystemFont(ofSize: 11, weight: .regular)
        let out = NSMutableAttributedString()
        for line in logLines {
            out.append(NSAttributedString(string: line + "\n",
                                          attributes: [.font: font, .foregroundColor: logColor(line)]))
        }
        text.textStorage?.setAttributedString(out)
        text.scrollToEndOfDocument(nil)
    }

    // Colors follow the wording used by log() calls above.
    func logColor(_ line: String) -> NSColor {
        if line.contains("FAILED") || line.contains("not enabled") { return .systemRed }
        if line.contains("  manual switch ") || line.contains("  remember ") { return .systemBlue }
        if line.contains("  auto switch ") { return .systemGreen }
        if line.contains("  smart switch ") { return .systemPurple }
        if line.contains("  focus ") { return .secondaryLabelColor }
        return .labelColor
    }

    @objc func copyLog() {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(Browsers.hideSites(logLines.joined(separator: "\n")), forType: .string)
    }

    @objc func clearLog() {
        logLines.removeAll()
        fillLog()
    }

    // MARK: Help tab (helpTab is in HelpLanguage.swift)

    func whatsNewTab() -> NSView {
        richTab(Self.richPage(Self.whatsNewHTML))
    }

    func richTab(_ content: NSAttributedString?, _ buttons: [NSView] = []) -> NSView {
        let (scroll, text) = makeTextView()
        text.drawsBackground = true
        text.backgroundColor = .white   // the page has its own colors, also in dark mode
        text.textContainerInset = NSSize(width: 8, height: 8)
        if let content = content { text.textStorage?.setAttributedString(content) }
        return page(scroll, buttons)
    }

    // The Help page as rich text. {IMG:name} becomes the picture help-name.png from the app's Resources
    // (made with --screenshots, copied in by build.sh), or nothing if it isn't there.
    static func helpPage(fixKey: String, lang: String = "en") -> NSAttributedString? {
        var html = helpHTML
        if let texts = helpTexts(lang) {
            // The translations have the first fix key's name.
            let first = SmartSwitch.fixKeys[0].name
            html = translateHelp(html.replacingOccurrences(of: "{FIXKEY}", with: first), texts, rtl: NSLocale.characterDirection(forLanguage: lang) == .rightToLeft).html
                .replacingOccurrences(of: "<kbd>\(first)</kbd>", with: "<kbd>\(fixKey)</kbd>")
        }
        html = html.replacingOccurrences(of: "{FIXKEY}", with: fixKey)
        for name in shotNames {
            let img = Bundle.main.url(forResource: "help-\(name)", withExtension: "png") != nil
                ? "<p><img src='help-\(name).png'></p>" : ""
            html = html.replacingOccurrences(of: "{IMG:\(name)}", with: img)
        }
        return richPage(html)
    }

    // Simple HTML as rich text, with plain paragraphs for list items (else each bullet shows twice).
    static func richPage(_ html: String) -> NSAttributedString? {
        guard let data = html.data(using: .utf8),
              let page = NSMutableAttributedString(html: data, baseURL: Bundle.main.resourceURL ?? URL(fileURLWithPath: "/"),
                                                   documentAttributes: nil) else { return nil }
        page.enumerateAttribute(.paragraphStyle, in: NSRange(location: 0, length: page.length)) { value, range, _ in
            guard let style = value as? NSParagraphStyle, !style.textLists.isEmpty,
                  let plain = style.mutableCopy() as? NSMutableParagraphStyle else { return }
            plain.textLists = []
            page.addAttribute(.paragraphStyle, value: plain, range: range)
        }
        // Shrink the pictures to the width of the tab.
        page.enumerateAttribute(.attachment, in: NSRange(location: 0, length: page.length)) { value, _, _ in
            guard let a = value as? NSTextAttachment else { return }
            let size = a.image?.size ?? a.bounds.size
            if size.width > 460 { a.bounds = NSRect(x: 0, y: 0, width: 460, height: size.height * 460 / size.width) }
        }
        return page
    }

    static let shotNames = ["apps", "sites", "general", "off", "words"]   // the first five tabs, in order

    // AutoLangSwitcher --screenshots <folder>: saves the first five Settings tabs as help-<name>.png,
    // using example apps (not yours). Nothing is loaded or saved.
    func takeScreenshots(to dir: String) {
        // Names that aren't installed apps or enabled input sources are shown as they are.
        map = ["WhatsApp": "Hebrew", "Microsoft Word": "Hebrew", "Mail": "Hebrew", "Safari": "ABC", "com.apple.Terminal": "ABC",
               "site:web.whatsapp.com": "Hebrew", "site:github.com": "ABC", "site:mail.google.com": "Hebrew"]
        starts = ["WhatsApp": "Hebrew", "Mail": "Hebrew"]
        locks = ["com.apple.Terminal": "ABC", "Mail": "ABC", "site:github.com": "ABC"]
        smart.offApps = Set(SmartSwitch.defaultOffApps.map { $0.lowercased() })
        smart.on = true   // so the General tab shows its options enabled
        SmartSwitch.myWords = ["yeet", "\u{05E1}\u{05D1}\u{05D1}\u{05D4}", "\u{043D}\u{043E}\u{0440}\u{043C}"]   // English, Hebrew, Russian
        helpLangs = ["en", "he", "ar", "fr"]   // whatever is installed here
        buildSettingsWindow()
        guard let window = settingsWindow, let tabs = settingsTabs, let view = window.contentView else { exit(1) }
        window.appearance = NSAppearance(named: .aqua)   // light, to match the Help page
        let folder = URL(fileURLWithPath: dir)
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        view.layoutSubtreeIfNeeded()
        if let warm = view.bitmapImageRepForCachingDisplay(in: view.bounds) { view.cacheDisplay(in: view.bounds, to: warm) }   // the first drawing misses the tab bar
        for (i, name) in Self.shotNames.enumerated() {
            tabs.selectTabViewItem(at: i)
            refreshSelectedTab()
            view.layoutSubtreeIfNeeded()
            guard let rep = view.bitmapImageRepForCachingDisplay(in: view.bounds) else { continue }
            view.cacheDisplay(in: view.bounds, to: rep)
            try? rep.representation(using: .png, properties: [:])?.write(to: folder.appendingPathComponent("help-\(name).png"))
        }
        guard let help = Self.helpPage(fixKey: "Control+Option+Z") else { print("the Help page could not be read"); exit(2) }
        var pictures = 0
        help.enumerateAttribute(.attachment, in: NSRange(location: 0, length: help.length)) { v, _, _ in if v != nil { pictures += 1 } }
        print("Help page: \(help.length) characters, \(pictures) picture(s)")
        // The Help and What's new tabs themselves, to check how the pages look (not used in the page).
        for (tab, file) in [("App keys", "check-appkeys.png"), ("Help", "check-help.png"), ("Help", "check-help-ar.png"), ("Help", "check-help-fr.png"), ("What's new", "check-whatsnew.png")] {
            tabs.selectTabViewItem(withIdentifier: tab)
            if tab == "Help" { fillHelp(in: file == "check-help.png" ? "he" : String(file.dropFirst(11).prefix(2))) }
            view.layoutSubtreeIfNeeded()
            if tab == "App keys", let keys = appKeysView {   // as if "ca" was typed for F2
                appKeys.keys = ["F1": "com.apple.Safari", "F5": "com.apple.mail"]
                keys.refresh()
                keys.boxes[1].stringValue = "ca"
                keys.open(1, "ca")
            }
            if let rep = view.bitmapImageRepForCachingDisplay(in: view.bounds) {
                view.cacheDisplay(in: view.bounds, to: rep)
                try? rep.representation(using: .png, properties: [:])?.write(to: folder.appendingPathComponent(file))
            }
        }
        // The menu bar icon with the new version dot.
        let icon = NSButton(image: normalIcon, target: nil, action: nil)
        icon.isBordered = false
        icon.frame = NSRect(x: 0, y: 0, width: 28, height: 24)
        Self.addUpdateDot(to: icon)
        view.addSubview(icon)
        view.layoutSubtreeIfNeeded()
        if let rep = icon.bitmapImageRepForCachingDisplay(in: icon.bounds) {
            icon.cacheDisplay(in: icon.bounds, to: rep)
            try? rep.representation(using: .png, properties: [:])?.write(to: folder.appendingPathComponent("check-icon.png"))
        }
    }

    // AutoLangSwitcher --help-page <file>: the Help tab as a page of the download site (docs/help-mac.html).
    // docs/lang.js translates it. The build on GitHub checks that it is up to date.
    static func saveHelpPage(to file: String) throws {
        var html = helpHTML.replacingOccurrences(of: "{FIXKEY}", with: SmartSwitch.fixKeys[0].name)
        for name in shotNames {
            let data = try Data(contentsOf: Bundle.main.resourceURL!.appendingPathComponent("help-\(name).png"))
            html = html.replacingOccurrences(of: "{IMG:\(name)}", with: "<img class='shot' alt='' src='data:image/png;base64,\(data.base64EncodedString())'>")
        }
        var contents = "<ul class='contents'>\n"
        var parts = html.components(separatedBy: "<h2>")
        for i in 1..<parts.count {
            let title = parts[i].components(separatedBy: "</h2>")[0]
            let id = title.lowercased().split { !($0.isASCII && ($0.isLetter || $0.isNumber)) }.joined(separator: "-")
            contents += "<li><a href='#\(id)'>\(title)</a></li>\n"
            parts[i] = "<h2 id='\(id)'>" + parts[i]
        }
        parts[0] += contents + "</ul>\n\n"
        html = parts.joined()
            .replacingOccurrences(of: "<html>", with: "<!DOCTYPE html>\n<html lang='en'>")
            .replacingOccurrences(of: "<style>", with: "<meta name='viewport' content='width=device-width, initial-scale=1'>\n" +
                "<title>AutoLangSwitcher Help for Mac</title>\n<script src='lang.js'></script>\n<style>")
            .replacingOccurrences(of: "</style>", with: """
                body { font-size: 16px; line-height: 1.6; max-width: 760px; margin: 0 auto; padding: 24px 16px 48px; overflow-wrap: break-word; }
                h1 { font-size: 26px; } h2 { font-size: 20px; margin-top: 28px; } li { margin: 4px 0; }
                kbd, code { font-size: 0.9em; padding: 1px 4px; border-radius: 3px; }
                .note { border-left: 3px solid #1a5fb4; padding-left: 12px; }
                .shot { max-width: 100%; margin: 8px 0; }
                .contents { columns: 2; }
                [dir=rtl] ul, [dir=rtl] ol { padding: 0 22px 0 0; }
                [dir=rtl] .note { border-left: 0; border-right: 3px solid #1a5fb4; padding: 0 12px 0 0; }
                @media (max-width: 560px) { .contents { columns: 1; } }
                </style>
                """)
            .replacingOccurrences(of: "<h1>AutoLangSwitcher</h1>", with: "<p><a href='./'>&larr; Download page</a></p>\n" +
                "<h1>AutoLangSwitcher Help for Mac</h1>\n<p class='note'>This is the <b>Help</b> tab of the Mac app.</p>\n" +
                "<p><a href='help.html'>Help for the Windows app</a></p>")
        try (html + "\n").write(toFile: file, atomically: true, encoding: .utf8)
    }

    // The Help tab's page. NSAttributedString reads simple HTML and CSS only. Hebrew is written as entities.
    static let helpHTML = """
        <html><head><meta charset='utf-8'><style>
        body { font-family: -apple-system, 'Helvetica Neue', sans-serif; font-size: 13px; color: #222; }
        h1 { font-size: 20px; color: #1a5fb4; margin: 0 0 4px; }
        h2 { font-size: 15px; color: #1a5fb4; margin: 18px 0 4px; }
        p { margin: 5px 0; }
        li { margin: 2px 0; }
        code, kbd { font-family: Menlo, monospace; font-size: 12px; color: #333; background-color: #f0f0f0; }
        .lead { color: #555; }
        .note { color: #1a4f8b; }
        .he { font-weight: bold; }
        .blue { color: #1a5fb4; font-weight: bold; } .green { color: #2e8b3d; font-weight: bold; }
        .purple { color: #8a3ab9; font-weight: bold; } .gray { color: #777; font-weight: bold; } .red { color: #c01c28; font-weight: bold; }
        a { color: #1a5fb4; }
        </style></head><body>

        <h1>AutoLangSwitcher</h1>
        <p class='lead'>Remembers the keyboard input source you last used in each app, and switches back to it when you return.
        For example: your own language in WhatsApp, English in your code editor.</p>

        <h2>How to use it</h2>
        <p>There is nothing to set up. Just use your Mac as usual:</p>
        <ul>
        <li>Switch the input source in an app (<kbd>Control</kbd>+<kbd>Space</kbd>, the Globe key, or the input menu in the menu bar). AutoLangSwitcher remembers it.</li>
        <li>When you come back to that app, even after a restart, its input source comes back by itself.</li>
        <li>To change an app's input source, just switch it again. The new choice replaces the old one.</li>
        </ul>
        <p class='note'>It remembers by <b>app</b>, not by window. In a web browser it remembers by <b>website</b> instead:
        see <b>Websites in browsers</b> below.</p>

        <h2>The menu bar menu</h2>
        <p>Click the keyboard icon in the menu bar: <b>Settings…</b> opens this window, <b>Help</b> opens it on this page,
        <b>Pause</b> stops switching for a while, <b>App keys</b> lists the keys you set to open apps (click one to open its app), and
        <b>Check for Updates…</b> looks for a newer version.</p>

        <h2>The tabs</h2>
        {IMG:apps}
        <ul>
        <li><b>Apps:</b> the apps it remembers and their input sources. Click a <b>Start in</b> or <b>Locked to</b> cell to choose an
        input source (below), and tick or untick <b>Smart</b> to turn Smart Keyboard Auto Switch on or off there.
        <b>Right-click</b> (or Control-click) an app to forget it, or select several (<kbd>Command</kbd>-click) and right-click to change
        them together.</li>
        <li><b>Sites:</b> the same for websites in a browser: their input sources, and <b>Start in</b> and <b>Locked to</b> rules.
        To set one up for a website you haven't used yet, type it next to <b>Add</b> (for example <code>web.whatsapp.com</code>).</li>
        </ul>
        {IMG:sites}
        <ul>
        <li><b>General:</b> pause it, start it when you log in, check for updates, the Caps Lock badge, the niqqud, Arabic and French charts, websites in browsers, and Smart Keyboard Auto Switch.</li>
        <li><b>Smart switch off:</b> the apps where Smart Keyboard Auto Switch stays off, by bundle id (<code>com.jetbrains.*</code> matches a family).</li>
        <li><b>Words:</b> words to leave alone, and your own words (see <b>Smart Keyboard Auto Switch</b> below).</li>
        <li><b>App keys:</b> the app each of <kbd>F1</kbd> to <kbd>F12</kbd> opens when you hold it (see <b>App keys</b> below).</li>
        <li><b>Saved list:</b> the remembered list, as stored in the app's preferences.</li>
        <li><b>Log:</b> what it has been doing: <span class='blue'>blue</span> switches you made, <span class='green'>green</span> switches it made,
        <span class='purple'>purple</span> smart switch, <span class='gray'>gray</span> focus changes, <span class='red'>red</span> problems.</li>
        <li><b>What's new:</b> the changes in this version, and the earlier ones.</li>
        </ul>

        <h2>Language rules: lock, or start in a language</h2>
        <p>Normally the last input source you used in an app wins. To give an app a fixed one instead, choose one in its
        <b>Start in</b> or <b>Locked to</b> column on the <b>Apps</b> tab:</p>
        <ul>
        <li><b>Lock to:</b> the app gets this input source <b>every time</b> it comes to the front. You can still switch while you're in it,
        but that switch isn't remembered: leave and come back, and it's back to the locked one. Example: lock Terminal to ABC.</li>
        <li><b>Start in:</b> the app gets this input source <b>when it's opened</b> after being quit. While it runs, your switches are
        remembered as usual. Example: WhatsApp always opens in your own language.</li>
        <li><b>Both:</b> an app can have both: it opens in its start input source, and every time you come back to it it gets
        the locked one.</li>
        </ul>
        <p>Choose <b>None</b> to remove a rule.</p>

        <h2>Websites in browsers</h2>
        <p>In Safari, Chrome, Edge, Firefox, Brave, Opera and Vivaldi the input source is remembered per <b>website</b>, not for the
        whole browser. Gmail can be in your own language and GitHub in ABC, and switching tabs switches the input source. A website
        keeps its input source in every tab and every browser, and after a restart. Websites are listed on the <b>Sites</b> tab.
        It reads the website from the browser's address field, so it needs the <b>Accessibility</b> permission (the same one
        Smart Keyboard Auto Switch uses); macOS asks for it the first time a browser comes to the front.</p>
        <p>A browser has two input sources: the <b>website's</b> (its row on the <b>Sites</b> tab), for typing in the page, and the
        <b>browser's</b> (its row on the <b>Apps</b> tab, for example Safari), for everything else:</p>
        <ul>
        <li><b>In a page:</b> the website's input source. A switch you make here is remembered for that website.</li>
        <li><b>Address field:</b> the browser's, while you type in it. Click back into the page (or press <kbd>Return</kbd> to open
        the address) and the website's comes back. A switch you make in the address field is remembered for the browser.
        Example: Safari is ABC and mail.google.com is Hebrew. You write an email in Hebrew, press <kbd>Command</kbd>-<kbd>L</kbd> and type
        an address in ABC without switching, then go back to the email in Hebrew.</li>
        <li><b>New tab and browser pages:</b> the browser's: they have no website.</li>
        <li><b>A new website:</b> the first time you open it, it starts in the browser's input source, not in the one of the tab you
        came from. Switch there if you want another one, and it is remembered for that website from then on.</li>
        </ul>
        <p><b>Why it works this way.</b> macOS doesn't know about tabs, so AutoLangSwitcher reads the website each time the tab or page
        changes, and switches for it. The address field gets the browser's input source because addresses and searches are usually
        typed in one language, whatever the page is in. A new website starts in the browser's input source so you always know what
        you'll get, instead of whatever the last tab happened to have.</p>
        <ul>
        <li>A website is its name in the address field, without <code>www.</code>: mail.google.com and google.com are two websites.</li>
        <li><b>Start in</b> and <b>Locked to</b> work for websites too. <b>Locked to</b> gives the website its input source every time you
        go to it; <b>Start in</b> the first time you go to it after the browser was opened.</li>
        <li>Smart Keyboard Auto Switch is on or off for the whole browser (its <b>Smart</b> box on the <b>Apps</b> tab), not per website.</li>
        <li><b>Private windows</b> (Incognito, InPrivate, Private Browsing): nothing is remembered from them. Websites you already have
        still get their input source; a new one gets the browser's and isn't added to the <b>Sites</b> tab. A private window is
        recognized by the words the browser shows (in the most common languages); a Safari private window may not be recognized.</li>
        <li>To turn it off, untick <b>Remember the input source per website in browsers</b> on the <b>General</b> tab: each browser
        then has one input source again. The websites already saved are kept, greyed out on the <b>Sites</b> tab; delete them there
        with <b>Remove all</b> or right-click, <b>Forget</b>.</li>
        <li><b>Privacy:</b> the list of websites is kept only on this Mac, in the app's preferences, and is never sent anywhere.</li>
        </ul>

        <h2>Smart Keyboard Auto Switch</h2>
        <p class='lead'>Optional, and off unless you turn it on in General.</p>
        {IMG:general}
        <p>Typed <code>ghbdtn</code> when you meant &#x43F;&#x440;&#x438;&#x432;&#x435;&#x442; (Russian), or <code>akuo</code> when you meant <span class='he'>&#x5E9;&#x5DC;&#x5D5;&#x5DD;</span> (Hebrew)? When you finish a word (with <kbd>Space</kbd>,
        punctuation like <code>, . ? !</code>, or <kbd>Return</kbd>), AutoLangSwitcher checks whether the same keys make a real word in another
        of your enabled input sources. If they do:</p>
        <ul>
        <li><b>Only suggest:</b> the fix appears next to the menu bar icon. Press <kbd>{FIXKEY}</kbd> within 10 seconds to retype the word.</li>
        <li><b>Fix automatically:</b> it retypes the word right away. A word ended with <kbd>Return</kbd> is fixed before the Return goes through,
        so a chat message is sent already fixed. (When only suggesting, words ended with Return aren't checked: the message would already be sent.)</li>
        </ul>
        <p>Either way it also switches the input source.</p>
        <p><b>The fix key</b> (<kbd>{FIXKEY}</kbd>, you can choose another in General) does four things:</p>
        <ul>
        <li>Fixes a suggested word.</li>
        <li>Right after a fix you didn't want, puts the word back. That word then goes on the <b>Never change these words</b> list on the <b>Words</b> tab.</li>
        <li>Right after a word that looks right but isn't, like <code>tbh</code> when you meant the Hebrew <span class='he'>&#x5D0;&#x5E0;&#x5D9;</span>, changes it to
        your other keyboard language. Press it again to put it back.</li>
        <li>With text selected, changes the whole selection to your other keyboard language: a sentence or a paragraph you typed before noticing. Select it, press the fix key, and it is replaced (the keyboard language switches too). Your clipboard is kept. Nothing selected: the key works as usual in that app. The same is in the right-click menu of selected text: <b>Services &gt; Fix Keyboard Language</b> (it works even with Smart Keyboard Auto Switch off).</li>
        </ul>
        <p><b>Good to know</b></p>
        <ul>
        <li>Short words that are real in both languages are decided by the words around them. For example, with English and Hebrew: <code>do akuo</code> becomes
        <span class='he'>&#x5D2;&#x5DD; &#x5E9;&#x5DC;&#x5D5;&#x5DD;</span>, while <code>I went to akuo</code> keeps its English <code>to</code>.</li>
        <li>Words that aren't in any dictionary, like names, are left alone. It uses the spelling dictionaries built into macOS, plus letter
        statistics for English, Hebrew, Russian, Ukrainian, Arabic, Greek, French, German, Italian and Spanish.</li>
        <li>Slang or a name the dictionary doesn't know? Add it to <b>My words</b> on the <b>Words</b> tab. It is one list for all your keyboard languages: write each word in its own language's letters, and the letters tell AutoLangSwitcher which language it is. For example, add <b>yeet</b> for English, <b>&#x5E1;&#x5D1;&#x5D1;&#x5D4;</b> (sababa) for Hebrew and <b>&#x43D;&#x43E;&#x440;&#x43C;</b> (norm) for Russian. Each is left alone when typed correctly, and fixed when you type it on the wrong keyboard.</li>
        <li>For Hebrew: an English word with a Hebrew prefix or plural ending glued on, like <span class='he'>&#x5D4;</span><code>webserver</code> (the webserver) or <code>server</code><span class='he'>&#x5D9;&#x5DD;</span> (servers), typed all on the Hebrew keyboard: only the English part is fixed, and the keyboard stays in Hebrew.</li>
        <li>Hebrew acronyms, like <span class='he'>&#x5E6;&#x5D4;&quot;&#x5DC;</span>, are recognized by their shape: a few letters, a quote mark and a last letter, sometimes with an ending. Typed on the Hebrew keyboard they are left alone; typed on the English keyboard, like <code>mv&quot;k</code>, they are changed to Hebrew.</li>
        <li>It stays off in code editors and terminals (VS Code, Xcode, JetBrains IDEs, Terminal, iTerm and others), where keys can be commands
        and auto-complete changes the text. Change that on the <b>Smart switch off</b> tab, or by unticking <b>Smart</b> on the <b>Apps</b> tab.</li>
        <li>macOS asks you to allow AutoLangSwitcher under System Settings &gt; Privacy &amp; Security &gt; <b>Accessibility</b>. It is needed to
        read the keys and to retype the word. After you rebuild the app, macOS may ask again: remove the old entry and allow the new one.</li>
        </ul>
        {IMG:off}
        {IMG:words}
        <p class='note'><b>Privacy:</b> the letters of the last few words stay in memory only while you type. Nothing is logged or sent, and only
        the never-change list and My words are saved. Password fields are never read (macOS hides them from all apps). While the feature is off,
        AutoLangSwitcher doesn't read your typing at all (with <b>App keys</b> set, only which key is pressed is looked at, to notice a
        held <kbd>F</kbd> key).</p>

        <h2>App keys</h2>
        <p class='lead'>Optional: no key is set until you choose one on the App keys tab.</p>
        <p>Hold one of <kbd>F1</kbd> to <kbd>F12</kbd> for half a second to open an app. If it is already open, it comes to the front.
        Choose the apps on the <b>App keys</b> tab: click a box and type any part of the name (in either keyboard language), or pick from the
        list. Empty the box to clear the key. <b>App keys</b> in the menu bar menu shows the keys you set.</p>
        <ul>
        <li>On a Mac the top row changes the brightness and volume. Hold <kbd>fn</kbd> (or the Globe key) together with the F key, or turn on
        <b>Use F1, F2, etc. keys as standard function keys</b> in System Settings &gt; Keyboard &gt; Keyboard Shortcuts &gt; Function Keys.</li>
        <li>A <b>quick press</b> works as usual. When you hold the key, only the app opens.</li>
        <li>On a key you set, the quick press reaches the app when you let go of the key, and holding it no longer repeats it.</li>
        <li>Keys you didn't set, and combinations like <kbd>Command</kbd>+<kbd>F5</kbd> or <kbd>Control</kbd>+<kbd>F2</kbd>, are never touched.</li>
        <li>It needs the <b>Accessibility</b> permission, the same one as Smart Keyboard Auto Switch.</li>
        <li><b>Pause</b> in the menu bar menu pauses the app keys too. To turn them off for good, untick <b>Open apps by holding F1 to F12</b>
        on the <b>App keys</b> tab: the apps you chose are kept, greyed out.</li>
        </ul>

        <h2>Niqqud (Hebrew vowel marks)</h2>
        <p>Hold <kbd>Option</kbd> (left or right) for half a second while the keyboard is in Hebrew: a chart shows every niqqud mark with its
        key. Let go and it closes.</p>
        <ul>
        <li>Type the letter first. Then, still holding Option, press the mark's key, or click the mark in the chart.
        A letter can get two marks, for example a dagesh and a patah.</li>
        <li>The keys are part of macOS and work without the chart too: if you know the key, press it right away.</li>
        <li>Shin and sin with their dot are typed as a whole letter, so don't type the <span class='he'>&#x5E9;</span> first.</li>
        <li>Clicking a mark needs the <b>Accessibility</b> permission. Seeing the chart doesn't.</li>
        <li><b>Pause</b> in the menu bar menu pauses the chart too. To turn it off for good, untick <b>Show the niqqud chart</b> on
        the <b>General</b> tab (it is there when a Hebrew keyboard is enabled).</li>
        </ul>

        <h2>Arabic vowel marks and French characters</h2>
        <p>Arabic and French keyboards have a chart too: hold <kbd>Option</kbd> for half a second. It shows how your keyboard types each
        character, and a click types it.</p>
        <ul>
        <li>The signs are the ones in the Mac's menus: ⌥ is Option, ⇧ is Shift and ⇪ is Caps Lock. Where there is no ⌥, let go of Option first.</li>
        <li><b>Arabic:</b> fatha, damma, kasra, sukun, tanwin, shadda and more. Type the letter first.</li>
        <li><b>French:</b> the characters that aren't printed on the keys, such as É, À, Ç, œ, « and ». Where no key is shown, your keyboard has
        none: click the character.</li>
        <li>To turn a chart off, untick it on the <b>General</b> tab. Each language has its own box, shown when its keyboard is enabled.</li>
        </ul>
        <p class='note'><b>Please help:</b> people who write Arabic or French haven't tried these two charts yet. If a key, a character or a name
        is wrong, or something doesn't work, please <a href='https://github.com/AniDavid/AutoLangSwitcher/issues'>tell us on GitHub</a> and say
        which keyboard you use.</p>

        <h2>How it works</h2>
        <ol>
        <li>macOS tells AutoLangSwitcher each time a different app comes to the front.</li>
        <li>For that app, it looks up the saved input source and switches to it.</li>
        <li>About half a second later it checks that the switch worked, and asks again if it didn't.</li>
        <li>macOS also tells it whenever you change the input source, so your choice is remembered right away for the app in front.</li>
        </ol>

        <h2>Tips</h2>
        <ul>
        <li>Turn off macOS's own <b>Automatically switch to a document's input source</b> so the two don't fight. It's in
        System Settings &gt; Keyboard &gt; Text Input &gt; Input Sources &gt; Edit.</li>
        <li>An app keeps getting the wrong input source? Open the Log tab right after it happens, click <b>Copy all</b>, and paste it into
        <a href='https://github.com/AniDavid/AutoLangSwitcher/issues'>an issue on GitHub</a>.</li>
        <li><b>Pause</b> it from the menu bar to switch input sources by hand for a while.</li>
        <li>While Caps Lock is on, the menu bar keyboard turns orange and shows a capital <b>A</b>, and a small orange <b>A</b> appears under the text cursor. Finding the text cursor needs the Accessibility permission; without it, or in apps that don't say where their text cursor is, a bigger one shows at the bottom middle of the window instead. To hide it, untick <b>Show an orange A next to the text cursor</b> on the <b>General</b> tab.</li>
        <li><b>Check for Updates…</b> in the menu bar menu asks GitHub for the latest version. It also checks once a day by itself, unless
        you untick that on the General tab. Only the list of versions is fetched; nothing about you is sent. When there is a newer version,
        the menu bar icon gets a <b>red dot</b> until you update, and the item becomes <b>Download Version…</b>: open the downloaded file and
        drag AutoLangSwitcher onto the Applications folder, replacing the old copy.</li>
        </ul>
        </body></html>
        """
}

// MARK: - Main
// An explicit entry point (built with -parse-as-library). Newer compilers want it on the main actor, because
// AppDelegate is one through NSApplicationDelegate; Swift 5.4 (macOS 11's compiler) has no actors.
// No async/await, Task or @MainActor elsewhere, for the same reason: timers and hops use DispatchQueue.main.

@main
struct Main {
#if compiler(>=5.5)
    @MainActor static func main() { AppDelegate.launch() }
#else
    static func main() { AppDelegate.launch() }
#endif
}

extension AppDelegate {
    static func launch() {
        let app = NSApplication.shared
        if CommandLine.arguments.contains("--selftest") { exit(SmartSwitch.selfTest() + AppDelegate.ruleSelfTest() + Browsers.selfTest() + CapsBadge.selfTest()
                                                                       + AppKeys.selfTest() + NiqqudChart.selfTest() + AppDelegate.updateSelfTest() + AppDelegate.helpSelfTest() + ClickMenu.selfTest()) }
        let args = CommandLine.arguments
        if args.count == 3, args[1] == "--help-page" {
            do { try AppDelegate.saveHelpPage(to: args[2]) } catch {
                print("the Help page could not be written: \(error)")
                exit(1)
            }
            exit(0)
        }
        if args.count == 3, args[1] == "--screenshots" {
            AppDelegate().takeScreenshots(to: args[2])
            exit(0)
        }
        let delegate = AppDelegate()
        app.delegate = delegate                // NSApplication holds its delegate weakly
        app.setActivationPolicy(.accessory)    // menu bar only, no Dock icon
        withExtendedLifetime(delegate) { app.run() }
    }
}
