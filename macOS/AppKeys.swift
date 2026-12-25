// App keys: hold one of F1 to F12 to open an app (or bring it to the front), as in Windows/AppKeys.cs. A quick press
// works as usual: the key is kept back while it is down, and sent on when it is released early. Only keys the user
// has set are touched, and the event tap exists only while there is one. Needs the Accessibility permission.
// Saved in the app's preferences: "appKeys", "F5" -> bundle id; "appKeysOn", the tick box.

import Cocoa
import Carbon

private func appKeysTapCallback(proxy: CGEventTapProxy, type: CGEventType, event: CGEvent,
                                info: UnsafeMutableRawPointer?) -> Unmanaged<CGEvent>? {
    guard let info = info else { return Unmanaged.passUnretained(event) }
    let me = Unmanaged<AppKeys>.fromOpaque(info).takeUnretainedValue()
    return me.handle(proxy, type, event) ? nil : Unmanaged.passUnretained(event)   // the tap runs on the main run loop
}

// Decides what happens to each key press. No macOS calls, so the self-test can run it.
struct HoldKey {
    var key: Int?
    var opened = false
    var waiting: Bool { key != nil && !opened }

    // swallow: keep the key from the app in front. send: a key to send to it now.
    mutating func down(_ k: Int, set: Bool, repeated: Bool) -> (swallow: Bool, send: Int?) {
        if repeated { return (k == key, nil) }
        let send = waiting && k != key ? key : nil   // another key: it was a quick press after all
        if set {
            key = k
            opened = false
        } else if waiting || k == key {
            key = nil
        }
        return (set, send)
    }

    mutating func up(_ k: Int) -> (swallow: Bool, send: Int?) {
        guard k == key else { return (false, nil) }
        let send = opened ? nil : key
        key = nil
        return (true, send)
    }

    // The hold time has passed: the key whose app to open.
    mutating func held() -> Int? {
        guard waiting else { return nil }
        opened = true
        return key
    }
}

struct AppItem {
    let id: String       // bundle id
    let name: String     // as Finder shows it
    let file: String     // the file's name, which stays English on a Mac in another language
}

final class AppKeys {
    static let holdTime = 0.5
    static let codes = [kVK_F1, kVK_F2, kVK_F3, kVK_F4, kVK_F5, kVK_F6, kVK_F7, kVK_F8, kVK_F9, kVK_F10, kVK_F11, kVK_F12]

    unowned let app: AppDelegate
    var on = true
    var keys: [String: String] = [:]   // "F5" -> bundle id
    var tap: CFMachPort?
    var waitingForAccess = false
    var hold = HoldKey()
    var holdTimer: Timer?
    var flags: CGEventFlags = []       // of the key being held, to send it on as it was

    init(app: AppDelegate) { self.app = app }

    func load() {
        on = UserDefaults.standard.object(forKey: "appKeysOn") as? Bool ?? true
        keys = UserDefaults.standard.dictionary(forKey: "appKeys") as? [String: String] ?? [:]
        update()
    }

    func set(_ key: String, _ id: String?) {
        keys[key] = id
        UserDefaults.standard.set(keys, forKey: "appKeys")
        update()
    }

    // Off: no key is touched, and the chosen apps are kept for when it is turned back on.
    func setOn(_ value: Bool) {
        on = value
        UserDefaults.standard.set(on, forKey: "appKeysOn")
        update()
    }

    // MARK: The keyboard

    // Starts or stops the event tap, as needed.
    func update() {
        guard on, !keys.isEmpty else {
            stop()
            return
        }
        guard tap == nil, !waitingForAccess else { return }
        if !AXIsProcessTrustedWithOptions(["AXTrustedCheckOptionPrompt": !app.askedForAccess] as CFDictionary) {
            if !app.askedForAccess {
                app.log("app keys are waiting for the Accessibility permission (System Settings > Privacy & Security > Accessibility)")
            }
            app.askedForAccess = true   // macOS shows its own request, once
            waitingForAccess = true
            DispatchQueue.main.asyncAfter(deadline: .now() + 3) { [weak self] in
                self?.waitingForAccess = false
                self?.update()
            }
            return
        }
        let mask = CGEventMask(1) << CGEventMask(CGEventType.keyDown.rawValue) | CGEventMask(1) << CGEventMask(CGEventType.keyUp.rawValue)
        guard let t = CGEvent.tapCreate(tap: .cgSessionEventTap, place: .headInsertEventTap, options: .defaultTap,
                                        eventsOfInterest: mask, callback: appKeysTapCallback,
                                        userInfo: Unmanaged.passUnretained(self).toOpaque()) else {
            app.log("app keys FAILED to start (no event tap)")
            return
        }
        CFRunLoopAddSource(CFRunLoopGetMain(), CFMachPortCreateRunLoopSource(nil, t, 0), .commonModes)
        tap = t
        app.log("app keys on")
    }

    // The tap made last is asked first, and this one must be: it may hold back a key that smart switch would count as typed.
    func moveFirst() {
        guard tap != nil else { return }
        stop()
        update()
    }

    func stop() {
        guard let t = tap else { return }
        CGEvent.tapEnable(tap: t, enable: false)
        CFMachPortInvalidate(t)
        tap = nil
        reset()
        app.log("app keys off")
    }

    func reset() {
        holdTimer?.invalidate()
        holdTimer = nil
        hold = HoldKey()
    }

    // Returns true to swallow the event.
    func handle(_ proxy: CGEventTapProxy, _ type: CGEventType, _ event: CGEvent) -> Bool {
        if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
            reset()
            if let t = tap { CGEvent.tapEnable(tap: t, enable: true) }
            return false
        }
        if event.getIntegerValueField(.eventSourceUserData) == SmartSwitch.marker { return false }   // sent by this app
        let code = Int(event.getIntegerValueField(.keyboardEventKeycode))
        let heldFlags = flags
        let result: (swallow: Bool, send: Int?)
        if type == .keyDown {
            // F keys always carry the Fn flag, so that one doesn't count as a modifier.
            let plain = event.flags.intersection([.maskCommand, .maskControl, .maskAlternate, .maskShift]).isEmpty
            let set = plain && !app.paused && Self.name(code).map { keys[$0] != nil } ?? false
            let repeated = event.getIntegerValueField(.keyboardEventAutorepeat) != 0
            result = hold.down(code, set: set, repeated: repeated)
            if !repeated {
                holdTimer?.invalidate()
                holdTimer = nil
                if hold.waiting {
                    flags = event.flags
                    let timer = Timer(timeInterval: Self.holdTime, repeats: false) { [weak self] _ in self?.holdOver() }
                    RunLoop.main.add(timer, forMode: .common)   // also while a menu is open
                    holdTimer = timer
                }
            }
        } else {
            result = hold.up(code)
            if !hold.waiting {
                holdTimer?.invalidate()
                holdTimer = nil
            }
        }
        if let key = result.send {
            // Smart switch ignores keys sent by this app, but this one is the user's: it ends the word and any fix waiting.
            if app.smart.tap != nil, let press = CGEvent(keyboardEventSource: nil, virtualKey: CGKeyCode(key), keyDown: true) {
                press.flags = heldFlags
                _ = app.smart.handle(.keyDown, press)
            }
            Self.send(key, heldFlags, proxy)
        }
        return result.swallow
    }

    // "F5" for its key code.
    static func name(_ code: Int) -> String? { codes.firstIndex(of: code).map { "F\($0 + 1)" } }

    // A press of the key, put into the event stream just before the event being handled.
    static func send(_ code: Int, _ flags: CGEventFlags, _ proxy: CGEventTapProxy) {
        let src = CGEventSource(stateID: .privateState)
        src?.userData = SmartSwitch.marker
        for down in [true, false] {
            guard let e = CGEvent(keyboardEventSource: src, virtualKey: CGKeyCode(code), keyDown: down) else { continue }
            e.flags = flags
            e.tapPostEvent(proxy)
        }
    }

    func holdOver() {
        holdTimer = nil
        guard let code = hold.held(), let key = Self.name(code), let id = keys[key] else { return }
        open(id, "\(key) held")
    }

    // MARK: Opening

    // Starts the app; one that is already open comes to the front, with its window if that was minimized or closed.
    func open(_ id: String, _ why: String) {
        guard let url = NSWorkspace.shared.urlForApplication(withBundleIdentifier: id) else {
            app.log("app keys: \(why), \(id) is not installed any more")
            return
        }
        let name = app.displayName(id)
        NSWorkspace.shared.openApplication(at: url, configuration: NSWorkspace.OpenConfiguration()) { [weak self] _, error in
            let end = error.map { " FAILED to open: \($0.localizedDescription)" } ?? " opened"
            DispatchQueue.main.async { self?.app.log("app keys: \(why), \(name)\(end)") }
        }
    }

    // The apps in the Applications folders (and the folders in them), by name.
    static func installedApps() -> [AppItem] {
        let fm = FileManager.default
        var urls: [URL] = []
        for dir in ["/Applications", "/System/Applications", NSHomeDirectory() + "/Applications"] {
            guard let walk = fm.enumerator(at: URL(fileURLWithPath: dir), includingPropertiesForKeys: nil,
                                           options: [.skipsHiddenFiles, .skipsPackageDescendants]) else { continue }
            for case let url as URL in walk {
                if url.pathExtension == "app" { urls.append(url) } else if walk.level > 2 { walk.skipDescendants() }
            }
        }
        // Kept elsewhere by macOS.
        urls += ["com.apple.Safari", "com.apple.finder"].compactMap { NSWorkspace.shared.urlForApplication(withBundleIdentifier: $0) }
        var seen = Set<String>()
        var apps: [AppItem] = []
        for url in urls {
            guard let id = Bundle(url: url)?.bundleIdentifier, seen.insert(id).inserted else { continue }
            apps.append(AppItem(id: id, name: fm.displayName(atPath: url.path).replacingOccurrences(of: ".app", with: ""),
                                file: url.deletingPathExtension().lastPathComponent))
        }
        return apps.sorted { $0.name.localizedCaseInsensitiveCompare($1.name) == .orderedAscending }
    }

    // The apps matching what was typed in a search box, best first: names starting with it, then names with a word
    // starting with it, then the rest (anywhere in the name, the file's name or the bundle id). All of `typed` are
    // tried: the text as it is, and as it comes out on the other keyboards.
    static func match(_ apps: [AppItem], _ typed: [String]) -> [AppItem] {
        var ranks: [[AppItem]] = [[], [], []]
        for app in apps {
            var best = 3
            for t in typed {
                func has(_ text: String, _ part: String) -> Bool { text.range(of: part, options: .caseInsensitive) != nil }
                if app.name.range(of: t, options: [.caseInsensitive, .anchored]) != nil { best = 0 }
                else if has(app.name, " " + t) { best = min(best, 1) }
                else if has(app.name, t) || has(app.file, t) || has(app.id, t) { best = min(best, 2) }
            }
            if best < 3 { ranks[best].append(app) }
        }
        return ranks[0] + ranks[1] + ranks[2]
    }

    static func onAllKeyboards(_ text: String, _ layouts: [KeyLayout], current: String?) -> [String] {
        var all = [text]
        guard let from = layouts.first(where: { $0.id == current }) else { return all }
        let map = SmartSwitch.keyMap(from)
        for to in layouts where to.id != from.id {
            let other = String(text.map { ch in map[ch].flatMap { SmartSwitch.char($0, to) } ?? ch })
            if !all.contains(other) { all.append(other) }
        }
        return all
    }

    // MARK: Self-test

    static func selfTest() -> Int32 {
        var fails: Int32 = 0
        func check(_ ok: Bool, _ what: String) {
            print((ok ? "ok    " : "FAIL  ") + what)
            if !ok { fails += 1 }
        }
        func same(_ r: (swallow: Bool, send: Int?), _ swallow: Bool, _ send: Int?) -> Bool { r.swallow == swallow && r.send == send }
        let f5 = kVK_F5, f6 = kVK_F6, a = kVK_ANSI_A
        var h = HoldKey()
        var steps = [same(h.down(f5, set: true, repeated: false), true, nil), same(h.up(f5), true, f5)]
        check(!steps.contains(false), "app keys: a quick press sends the key")
        steps = [same(h.down(f5, set: true, repeated: false), true, nil), h.held() == f5, same(h.down(f5, set: true, repeated: true), true, nil),
                 h.held() == nil, same(h.up(f5), true, nil)]
        check(!steps.contains(false), "app keys: a hold opens the app once and never sends the key")
        steps = [same(h.down(f5, set: true, repeated: false), true, nil), same(h.down(a, set: false, repeated: false), false, f5),
                 h.held() == nil, same(h.up(f5), false, nil)]
        check(!steps.contains(false), "app keys: another key during the hold makes it a quick press")
        steps = [same(h.down(f5, set: true, repeated: false), true, nil), same(h.down(f6, set: true, repeated: false), true, f5),
                 h.held() == f6, same(h.up(f6), true, nil)]
        check(!steps.contains(false), "app keys: a second app key starts its own hold")
        steps = [same(h.down(f5, set: false, repeated: false), false, nil), same(h.down(f5, set: true, repeated: true), false, nil),
                 same(h.up(f5), false, nil)]
        check(!steps.contains(false), "app keys: a key that isn't set, or is with Command or Control, is left alone")
        steps = [same(h.down(f5, set: true, repeated: false), true, nil), h.held() == f5, same(h.down(f5, set: true, repeated: false), true, nil),
                 h.held() == f5]
        check(!steps.contains(false), "app keys: works again after a release that wasn't seen")
        check(name(kVK_F1) == "F1" && name(kVK_F12) == "F12" && name(kVK_ANSI_A) == nil, "app keys: key names")
        let apps = [AppItem(id: "x.word", name: "Letters", file: "Letters"), AppItem(id: "y", name: "New Whiteboard", file: "NB"),
                    AppItem(id: "z", name: "WhatsApp", file: "WhatsApp")]
        check(match(apps, ["w"]).map { $0.name } == ["WhatsApp", "New Whiteboard", "Letters"] && match(apps, ["'v", "WH"]).count == 2
              && match(apps, ["qq"]).isEmpty, "app keys: search finds apps by any part of the name, best first")
        let found = installedApps()
        check(found.contains { $0.id == "com.apple.Safari" } && found.contains { $0.id == "com.apple.finder" }
              && found.contains { $0.id == "com.apple.calculator" }, "app keys: \(found.count) installed apps found, Safari and Finder too")
        let all = SmartSwitch.keyboardLayouts(all: true)
        if let en = all.first(where: { $0.id == "com.apple.keylayout.US" }), let he = all.first(where: { $0.id == "com.apple.keylayout.Hebrew" }) {
            check(onAllKeyboards("akuo", [en, he], current: en.id) == ["akuo", "\u{05E9}\u{05DC}\u{05D5}\u{05DD}"],
                  "app keys: the search also tries the text on the other keyboards")
        }
        return fails
    }
}

// MARK: - Menu bar submenu

extension AppDelegate {
    func fillAppKeysMenu(_ menu: NSMenu) {
        menu.removeAllItems()
        menu.autoenablesItems = false
        for code in AppKeys.codes {
            guard let key = AppKeys.name(code), let id = appKeys.keys[key] else { continue }
            let item = NSMenuItem(title: "\(key)   \(displayName(id))", action: #selector(appKeyItemClicked(_:)), keyEquivalent: "")
            item.target = self
            item.representedObject = id
            item.isEnabled = appKeys.on
            menu.addItem(item)
        }
        if menu.numberOfItems > 0 { menu.addItem(.separator()) }
        let change = NSMenuItem(title: "Change…", action: #selector(changeAppKeys), keyEquivalent: "")
        change.target = self
        menu.addItem(change)
    }

    @objc func appKeyItemClicked(_ sender: NSMenuItem) {
        if let id = sender.representedObject as? String { appKeys.open(id, "menu") }
    }

    @objc func changeAppKeys() { showSettingsTab("App keys") }
}

// MARK: - Settings tab

// A search box: tells when it is clicked, so the list can open.
private final class KeyField: NSTextField {
    var clicked: () -> Void = {}
    override func mouseDown(with event: NSEvent) {
        super.mouseDown(with: event)
        guard isEnabled else { return }   // greyed out: AppKit still sends clicks
        currentEditor()?.selectAll(nil)
        clicked()
    }
}

// The list under a box. It never takes the focus, so typing goes on in the box.
private final class MatchTable: NSTableView {
    override var acceptsFirstResponder: Bool { false }
}

// Each key has a search box; one list, shown under the box in use, has the apps that match.
final class AppKeysView: NSView, NSTextFieldDelegate, NSTableViewDataSource, NSTableViewDelegate {
    let keys: AppKeys
    var apps: [AppItem] = []
    var shown: [AppItem?] = []      // the rows of the list; nil is "(nothing)"
    var active = 0                  // the box the list belongs to
    var boxes: [NSTextField] = []
    let list = NSScrollView()
    private let table = MatchTable()

    override var isFlipped: Bool { true }

    init(_ keys: AppKeys) {
        self.keys = keys
        super.init(frame: NSRect(x: 0, y: 0, width: 520, height: 360))
        let onBox = NSButton(checkboxWithTitle: "Open apps by holding F1 to F12", target: self, action: #selector(onBoxClicked(_:)))
        onBox.state = keys.on ? .on : .off
        let note = NSTextField(wrappingLabelWithString: "Hold a key for half a second to open its app, or bring it to the front if it is already open. " +
                               "A quick press works as usual. Click a box and type part of the app's name; empty the box to clear the key. " +
                               "Needs the Accessibility permission. If your F keys change the brightness and volume, hold fn too.")
        note.preferredMaxLayoutWidth = 590
        for i in 0..<12 {
            let box = KeyField(string: "")
            box.placeholderString = "type to search"
            box.setAccessibilityLabel("App for F\(i + 1)")
            box.delegate = self
            box.lineBreakMode = .byTruncatingTail
            box.isEnabled = keys.on
            box.widthAnchor.constraint(equalToConstant: 210).isActive = true
            box.clicked = { [weak self] in self?.open(i, "") }
            boxes.append(box)
        }
        func label(_ i: Int) -> NSView { NSTextField(labelWithString: "F\(i + 1)") }
        let grid = NSGridView(views: (0..<6).map { [label($0), boxes[$0], label($0 + 6), boxes[$0 + 6]] })
        grid.rowAlignment = .firstBaseline
        grid.column(at: 2).leadingPadding = 16
        for i in [0, 2] { grid.column(at: i).width = i == 0 ? 26 : 42 }   // else the labels take the spare width
        let stack = NSStackView(views: [onBox, note, grid])
        stack.orientation = .vertical
        stack.alignment = .leading
        stack.spacing = 10
        stack.translatesAutoresizingMaskIntoConstraints = false
        addSubview(stack)
        NSLayoutConstraint.activate([stack.topAnchor.constraint(equalTo: topAnchor, constant: 16),
                                     stack.leadingAnchor.constraint(equalTo: leadingAnchor, constant: 16)])

        let column = NSTableColumn(identifier: NSUserInterfaceItemIdentifier("app"))
        column.resizingMask = .autoresizingMask
        table.addTableColumn(column)
        table.headerView = nil
        table.rowHeight = 20
        table.dataSource = self
        table.delegate = self
        table.target = self
        table.action = #selector(rowClicked)
        table.setAccessibilityLabel("Matching apps")
        list.documentView = table
        list.hasVerticalScroller = true
        list.borderType = .lineBorder
        list.isHidden = true
        addSubview(list)   // last, so it is drawn over the boxes
        showKeys()
    }

    required init?(coder: NSCoder) { nil }

    // The tab is shown: look for installed apps again. In the background: a slow disk would hold up typing in every app,
    // as the event taps run on the main thread.
    func refresh() {
        showKeys()
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            let found = AppKeys.installedApps()
            DispatchQueue.main.async {
                guard let self = self else { return }
                self.apps = found
                if self.list.isHidden { return }
                let text = self.boxes[self.active].stringValue, id = self.keys.keys["F\(self.active + 1)"]
                self.open(self.active, text == id.map({ self.keys.app.displayName($0) }) ? "" : text.trimmingCharacters(in: .whitespaces))
            }
        }
    }

    func showKeys() {
        for i in 0..<boxes.count { boxes[i].stringValue = keys.keys["F\(i + 1)"].map { keys.app.displayName($0) } ?? "" }
        list.isHidden = true
    }

    @objc func onBoxClicked(_ sender: NSButton) {
        keys.setOn(sender.state == .on)
        boxes.forEach { $0.isEnabled = keys.on }
        showKeys()
    }

    // The list for a box: every app, or those matching `typed`.
    func open(_ i: Int, _ typed: String) {
        active = i
        if typed.isEmpty {
            shown = [nil] + apps.map { $0 as AppItem? }
        } else {
            shown = AppKeys.match(apps, AppKeys.onAllKeyboards(typed, SmartSwitch.keyboardLayouts(), current: InputSources.currentID()))
                .map { $0 as AppItem? }
        }
        table.reloadData()
        let id = keys.keys["F\(i + 1)"]
        select(typed.isEmpty && id != nil ? shown.firstIndex { $0?.id == id } ?? 0 : 0)
        // Under the box, or above it where there is more room.
        let box = boxes[i].convert(boxes[i].bounds, to: self)
        let below = bounds.height - box.maxY - 6, above = box.minY - 6
        let height = min(CGFloat(max(min(shown.count, 12), 1)) * (table.rowHeight + table.intercellSpacing.height) + 4, max(below, above))
        list.frame = NSRect(x: box.minX, y: height <= below ? box.maxY + 2 : box.minY - height - 2, width: box.width + 40, height: height)
        table.sizeLastColumnToFit()
        list.isHidden = false
    }

    func select(_ row: Int) {
        guard shown.indices.contains(row) else { return }
        table.selectRowIndexes(IndexSet(integer: row), byExtendingSelection: false)
        table.scrollRowToVisible(row)
    }

    @objc func rowClicked() { choose(table.clickedRow) }

    func choose(_ row: Int) {
        guard !list.isHidden, shown.indices.contains(row) else { return }
        keys.set("F\(active + 1)", shown[row]?.id)
        showKeys()
        boxes[active].currentEditor()?.selectAll(nil)
    }

    func numberOfRows(in tableView: NSTableView) -> Int { max(shown.count, 1) }

    func tableView(_ tableView: NSTableView, viewFor tableColumn: NSTableColumn?, row: Int) -> NSView? {
        let text = shown.indices.contains(row) ? shown[row]?.name ?? "(nothing)" : "(no app found)"
        let label = NSTextField(labelWithString: text)
        label.lineBreakMode = .byTruncatingTail
        return label
    }

    // Emptied: the key is cleared right away, and the list shows every app.
    func controlTextDidChange(_ note: Notification) {
        guard let i = boxes.firstIndex(where: { $0 === note.object as? NSTextField }) else { return }
        let typed = boxes[i].stringValue.trimmingCharacters(in: .whitespaces)
        if typed.isEmpty { keys.set("F\(i + 1)", nil) }
        open(i, typed)
    }

    // Left the box without choosing: back to what it was.
    func controlTextDidEndEditing(_ note: Notification) { showKeys() }

    func control(_ control: NSControl, textView: NSTextView, doCommandBy selector: Selector) -> Bool {
        guard let i = boxes.firstIndex(where: { $0 === control }) else { return false }
        let isShown = !list.isHidden && active == i
        switch selector {
        case #selector(NSResponder.moveDown(_:)), #selector(NSResponder.moveUp(_:)):
            if !isShown { open(i, "") } else { select(table.selectedRow + (selector == #selector(NSResponder.moveDown(_:)) ? 1 : -1)) }
        case #selector(NSResponder.insertNewline(_:)):
            if !isShown { return false }
            choose(table.selectedRow)
        case #selector(NSResponder.cancelOperation(_:)):
            if !isShown { return false }
            showKeys()
            textView.selectAll(nil)
        default:
            return false
        }
        return true
    }
}
