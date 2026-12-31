// Control + right-click in any app: this app's own menu, at the pointer, for the app in front, as in Windows/ClickMenu.cs.
// A plain right-click, or one with other keys held, is never touched. Needs the Accessibility permission, but doesn't ask
// for it by itself: only ticking the box on the General tab does. Saved in the app's preferences: "clickMenu".

import Cocoa
import Carbon

private func clickMenuTapCallback(proxy: CGEventTapProxy, type: CGEventType, event: CGEvent,
                                  info: UnsafeMutableRawPointer?) -> Unmanaged<CGEvent>? {
    guard let info = info else { return Unmanaged.passUnretained(event) }
    let me = Unmanaged<ClickMenu>.fromOpaque(info).takeUnretainedValue()
    return me.handle(type, event) ? nil : Unmanaged.passUnretained(event)   // the tap runs on the main run loop
}

// Decides which clicks are this app's. No macOS calls, so the self-test can run it.
struct ClickGate {
    var held = false   // the button went down for the menu: its release is kept from the app too

    // Returns true to keep the click from the app in front. `usable`: is there an app the menu can be for?
    mutating func down(_ flags: CGEventFlags, paused: Bool, usable: Bool) -> Bool {
        held = !paused && usable && flags.intersection([.maskControl, .maskCommand, .maskAlternate, .maskShift]) == .maskControl
        return held
    }

    mutating func up() -> Bool {
        defer { held = false }
        return held
    }
}

// The last fix made, and what was typed after it. It can be undone as long as the text before the cursor is known to end
// with both: a click, Return, an arrow or a shortcut ends it.
struct LastFix {
    static let most = 200   // characters to erase and type again
    let pid: pid_t
    let back: String, text: String   // the words as they were, and as fixed
    let backSource: String
    var after = ""

    init(pid: pid_t, back: String, text: String, backSource: String) {
        self.pid = pid
        self.back = back
        self.text = text
        self.backSource = backSource
    }

    mutating func erased() -> Bool { after.popLast() != nil }

    // False: the text isn't known any more. nil: a key that types nothing.
    mutating func typed(_ c: Character?) -> Bool {
        guard let c = c, after.count < Self.most, !c.unicodeScalars.contains(where: { CharacterSet.controlCharacters.contains($0) }) else { return false }
        after.append(c)
        return true
    }
}

extension SmartSwitch {
    // Called for every key the user presses.
    func trackLastFix(_ code: UInt16, _ flags: CGEventFlags) {
        guard let fix = lastFix, NSWorkspace.shared.frontmostApplication?.processIdentifier == fix.pid else { return }
        if Int(code) == kVK_Tab, flags.contains(.maskCommand) { return }   // Command-Tab
        let known: Bool
        if flags.contains(.maskCommand) || flags.contains(.maskControl) || IsSecureEventInputEnabled() {
            known = false
        } else if Int(code) == kVK_Delete {
            known = !flags.contains(.maskAlternate) && lastFix!.erased()   // Option-Delete erases a whole word
        } else if Int(code) == kVK_Space {
            known = lastFix!.typed(" ")
        } else {
            let key = KeyStroke(code: code, shift: flags.contains(.maskShift), option: flags.contains(.maskAlternate), caps: flags.contains(.maskAlphaShift))
            let id = InputSources.currentID()
            known = lastFix!.typed(layouts.first { $0.id == id }.flatMap { Self.isDead(key, $0) ? nil : Self.char(key, $0) })
        }
        if !known { lastFix = nil }
    }

    func rememberFix(_ fix: LastFix) {
        recentFixes.insert(fix, at: 0)
        if recentFixes.count > 50 { recentFixes.removeLast() }
    }

    // What a fixed text, or one word of it, was before; nil if it isn't one. Spaces around it stay.
    static func unfixed(_ fixes: [LastFix], _ selected: String) -> String? {
        let text = selected.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty, let place = selected.range(of: text, options: .literal) else { return nil }
        for fix in fixes {
            var back = fix.text.trimmingCharacters(in: .whitespaces) == text ? fix.back.trimmingCharacters(in: .whitespaces) : nil
            let now = fix.text.split(separator: " ").map(String.init), before = fix.back.split(separator: " ").map(String.init)
            if back == nil, now.count == before.count {
                for (n, b) in zip(now, before) {
                    let ender = String(n.dropFirst(withoutEnders(n).count))
                    if n == text { back = b } else if withoutEnders(n) == text, b.hasSuffix(ender) { back = String(b.dropLast(ender.count)) }
                    if back != nil { break }
                }
            }
            if let b = back { return selected.replacingCharacters(in: place, with: b) }
        }
        return nil
    }

    // An accent key that waits for the next letter: the two make one character on the screen.
    static func isDead(_ s: KeyStroke, _ layout: KeyLayout) -> Bool {
        let mods = UInt32((s.shift ? shiftKey : 0) | (s.option ? optionKey : 0) | (s.caps ? alphaLock : 0)) >> 8
        var dead: UInt32 = 0
        var len = 0
        var chars = [UniChar](repeating: 0, count: 4)
        let status = layout.data.withUnsafeBytes { raw -> OSStatus in
            guard let base = raw.baseAddress else { return OSStatus(paramErr) }
            return UCKeyTranslate(base.assumingMemoryBound(to: UCKeyboardLayout.self), s.code, UInt16(kUCKeyActionDown),
                                  mods, UInt32(LMGetKbdType()), 0, &dead, 4, &len, &chars)
        }
        return status == noErr && dead != 0
    }

    // Only puts the word back. Unlike an undo with the fix key, it doesn't go on the never-change list.
    func undoLastFix() {
        guard let fix = lastFix else { return }   // clicked meanwhile
        keyCount += 1   // also cancels a word check still waiting to run
        setFix(nil)
        endRun()
        lastFix = nil
        // After typing on, the input source in use now is the right one.
        if fix.after.isEmpty { InputSources.select(fix.backSource) }
        Self.retype(erase: fix.text.count + fix.after.count, text: fix.back + fix.after)
        app.log("smart switch \(app.currentApp ?? "?"): fix undone from the menu")
    }
}

final class ClickMenu: NSObject {
    unowned let app: AppDelegate
    var on = true
    var tap: CFMachPort?
    var waitingForAccess = false
    var gate = ClickGate()
    var isOpen = false
    var menuApps: [String]?              // the app (or website) the open menu is for, see selectedApps()
    var actions: [() -> Void] = []       // of the items made here, by tag
    var chosen: (() -> Void)?

    init(app: AppDelegate) { self.app = app }

    func load() {
        on = UserDefaults.standard.object(forKey: "clickMenu") as? Bool ?? true
        update()
    }

    func setOn(_ value: Bool) {
        on = value
        UserDefaults.standard.set(on, forKey: "clickMenu")
        if on, !AXIsProcessTrustedWithOptions(["AXTrustedCheckOptionPrompt": !app.askedForAccess] as CFDictionary) {
            app.askedForAccess = true   // macOS shows its own request, once
            app.log("the Control + right-click menu is waiting for the Accessibility permission (System Settings > Privacy & Security > Accessibility)")
        }
        update()
    }

    // MARK: The mouse

    // Starts or stops the event tap, as needed.
    func update() {
        guard on else {
            stop()
            return
        }
        guard tap == nil, !waitingForAccess else { return }
        guard AXIsProcessTrusted() else {
            waitingForAccess = true
            DispatchQueue.main.asyncAfter(deadline: .now() + 3) { [weak self] in
                self?.waitingForAccess = false
                self?.update()
            }
            return
        }
        let mask = CGEventMask(1) << CGEventMask(CGEventType.rightMouseDown.rawValue) | CGEventMask(1) << CGEventMask(CGEventType.rightMouseUp.rawValue)
        guard let t = CGEvent.tapCreate(tap: .cgSessionEventTap, place: .headInsertEventTap, options: .defaultTap,
                                        eventsOfInterest: mask, callback: clickMenuTapCallback,
                                        userInfo: Unmanaged.passUnretained(self).toOpaque()) else {
            app.log("Control + right-click menu FAILED to start (no event tap)")
            return
        }
        CFRunLoopAddSource(CFRunLoopGetMain(), CFMachPortCreateRunLoopSource(nil, t, 0), .commonModes)
        tap = t
    }

    // The tap made last is asked first, and this one must be: smart switch forgets the fix that can be undone on every
    // click it sees.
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
        gate = ClickGate()
    }

    // Returns true to swallow the event.
    func handle(_ type: CGEventType, _ event: CGEvent) -> Bool {
        if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
            gate = ClickGate()
            if let t = tap { CGEvent.tapEnable(tap: t, enable: true) }
            return false
        }
        if type == .rightMouseDown { return gate.down(event.flags, paused: app.paused, usable: !isOpen && app.currentApp != nil) }
        guard gate.up() else { return false }
        DispatchQueue.main.async { self.show() }
        return true
    }

    // MARK: The menu

    func show() {
        guard !isOpen, let front = NSWorkspace.shared.frontmostApplication, let current = app.currentApp else { return }
        let pid = front.processIdentifier
        let menu = make(pid, app.browser != nil ? app.browserSite ?? current : current)
        chosen = nil
        isOpen = true
        // Returns when the menu has closed.
        let picked = menu.popUp(positioning: nil, at: NSEvent.mouseLocation, in: nil)
        isOpen = false
        if !picked {   // maybe closed by a click in the app, which may have moved its cursor
            app.smart.endRun()
            app.smart.setFix(nil)
            app.smart.lastFix = nil
        }
        DispatchQueue.main.async {   // after the action of the item, which may still be on its way
            let run = self.chosen
            self.chosen = nil
            self.menuApps = nil
            if NSWorkspace.shared.frontmostApplication?.processIdentifier == pid { run?() }
        }
    }

    private func make(_ pid: pid_t, _ key: String) -> NSMenu {
        let smart = app.smart
        let menu = NSMenu()
        menu.autoenablesItems = false
        actions = []
        // Reading the selection means Command-C: not where smart switch is off, as on Windows.
        let off = smart.isOffHere()
        if let fix = smart.lastFix, fix.pid == pid {
            add(menu, "Undo Fix: put “\(Self.shorten(fix.back))” back", enabled: true) { smart.undoLastFix() }
        } else {
            add(menu, "Undo Fix of the Selected Word", enabled: !off && !smart.recentFixes.isEmpty) { [weak self] in self?.undoSelected(pid) }
        }
        add(menu, "Fix Selected Text", enabled: !off) {
            if smart.tap == nil { smart.refreshLayouts() }
            smart.fixSelection(pid: pid, key: nil)
        }
        let cases = NSMenu()
        cases.autoenablesItems = false
        func addCase(_ title: String, _ change: @escaping (String) -> String) {
            add(cases, title, enabled: !off) { [weak self] in
                if smart.tap == nil { smart.refreshLayouts() }
                self?.changeCase(pid, change)
            }
        }
        addCase("Caps Lock was on: hELLO becomes Hello", Self.swapCase)
        addCase("Hello world. How are you?", Self.sentenceCase)
        addCase("hello world") { $0.lowercased() }
        addCase("HELLO WORLD") { $0.uppercased() }
        addSubmenu(menu, "Fix Capital Letters", cases)
        add(menu, "Add Selected Word to My Words", enabled: !off) { [weak self] in
            if smart.tap == nil { smart.refreshLayouts() }
            self?.addSelectedWord(pid)
        }
        add(menu, "Never Change the Selected Word", enabled: !off) { [weak self] in
            if smart.tap == nil { smart.refreshLayouts() }
            self?.neverChangeSelected(pid)
        }
        menu.addItem(.separator())

        let langs = NSMenu()
        langs.autoenablesItems = false
        let now = app.expected ?? InputSources.currentID()
        for layout in SmartSwitch.keyboardLayouts() {
            let item = add(langs, InputSources.name(layout.id), enabled: true) { [weak self] in
                // The user's choice: remembered like any other switch. An automatic one still being checked must not undo it.
                self?.app.expected = nil
                self?.app.failedSource = nil
                _ = InputSources.select(layout.id)
            }
            item.state = layout.id == now ? .on : .off
        }
        addSubmenu(menu, "Switch Input Source", langs)

        menuApps = [key]
        let rules = NSMenu()
        app.fillRulesMenu(rules, [key], sites: Browsers.isSite(key))
        addSubmenu(menu, app.displayName(key), rules)
        let keys = NSMenu()
        app.fillAppKeysMenu(keys)
        addSubmenu(menu, "App keys", keys)
        return menu
    }

    @discardableResult
    private func add(_ menu: NSMenu, _ title: String, enabled: Bool, _ action: @escaping () -> Void) -> NSMenuItem {
        let item = NSMenuItem(title: title, action: #selector(itemChosen(_:)), keyEquivalent: "")
        item.target = self
        item.tag = actions.count
        item.isEnabled = enabled
        actions.append(action)
        menu.addItem(item)
        return item
    }

    private func addSubmenu(_ menu: NSMenu, _ title: String, _ sub: NSMenu) {
        let item = NSMenuItem(title: title, action: nil, keyEquivalent: "")
        item.submenu = sub
        menu.addItem(item)
    }

    // Only noted: it runs once the menu is gone (see show).
    @objc func itemChosen(_ item: NSMenuItem) { chosen = actions[item.tag] }

    static func shorten(_ text: String) -> String {
        let t = text.trimmingCharacters(in: .whitespaces)
        return t.count > 30 ? String(t.prefix(30)) + "…" : t
    }

    // MARK: What the items do

    // It isn't known where the last fix is (a click, another app...): the user has selected the word to put back.
    func undoSelected(_ pid: pid_t) {
        guard NSWorkspace.shared.frontmostApplication?.processIdentifier == pid, !IsSecureEventInputEnabled() else { return }
        let smart = app.smart
        smart.copySelection { [weak self] text, saved, restore in
            guard let back = SmartSwitch.unfixed(smart.recentFixes, text ?? ""),
                  NSWorkspace.shared.frontmostApplication?.processIdentifier == pid else {
                restore()
                self?.note("Select a fixed word first")
                return
            }
            smart.pasteOver(back, saved)
            smart.app.log("smart switch \(smart.app.currentApp ?? "?"): fix of the selected text undone from the menu")
        }
    }

    func addSelectedWord(_ pid: pid_t) {
        guard NSWorkspace.shared.frontmostApplication?.processIdentifier == pid, !IsSecureEventInputEnabled() else { return }
        app.smart.copySelection { [weak self] text, _, restore in
            restore()
            guard let self = self else { return }
            guard let word = Self.oneWord(text) else {
                self.note("Select one word first")
                return
            }
            let added = self.app.smart.addMyWord(word)
            if self.app.settingsWindow != nil { self.app.refreshSelectedTab() }
            self.note("“\(word)” " + (added ? "was added to My words" : "is already in My words"))
        }
    }

    // A word this app has just changed goes back to what was typed: that is what must not be changed again.
    func neverChangeSelected(_ pid: pid_t) {
        guard NSWorkspace.shared.frontmostApplication?.processIdentifier == pid, !IsSecureEventInputEnabled() else { return }
        let smart = app.smart
        smart.copySelection { [weak self] text, saved, restore in
            let back = SmartSwitch.unfixed(smart.recentFixes, text ?? "")
            guard let self = self, let word = Self.keepWord(back ?? text),
                  NSWorkspace.shared.frontmostApplication?.processIdentifier == pid else {
                restore()
                self?.note("Select one word first")
                return
            }
            if let b = back {
                smart.pasteOver(b, saved)
                smart.lastFix = nil
            } else { restore() }
            let added = !smart.keepWords.contains(word)
            if added { smart.setKeepWords(word, keeping: smart.keepWords) }
            if self.app.settingsWindow != nil { self.app.refreshSelectedTab() }
            self.note("“\(word)” " + (added ? "won't be changed again" : "is already on the never-change list"))
        }
    }

    // The single word in a selection, as the never-change list has it; nil for none, or more than one.
    static func keepWord(_ text: String?) -> String? {
        guard let t = text, t.count <= 100, t.split(whereSeparator: { $0.isWhitespace }).count == 1 else { return nil }
        return SmartSwitch.keepWordsOf(t).first
    }

    func changeCase(_ pid: pid_t, _ change: @escaping (String) -> String) {
        guard NSWorkspace.shared.frontmostApplication?.processIdentifier == pid, !IsSecureEventInputEnabled() else { return }
        let smart = app.smart
        smart.copySelection { [weak self] text, saved, restore in
            let t = text ?? "", changed = change(t)
            guard changed != t, NSWorkspace.shared.frontmostApplication?.processIdentifier == pid else {
                restore()
                if t.isEmpty { self?.note("Select some text first") }
                return
            }
            smart.pasteFix(pid, t, changed, saved, remember: false)
            smart.app.log("menu: capital letters changed in the selected text (\(t.count) characters)")
        }
    }

    static func swapCase(_ text: String) -> String {
        text.map { $0.isUppercase ? $0.lowercased() : $0.uppercased() }.joined()
    }

    // Small letters, with a capital at the start of each line and sentence.
    static func sentenceCase(_ text: String) -> String {
        var out = ""
        var start = true, ended = false   // ended: after a period, which only ends a sentence when a space follows (not "a.com")
        for c in text.lowercased() {
            if c.isLetter || c.isNumber {
                out += start ? c.uppercased() : String(c)
                start = false
                ended = false
                continue
            }
            if c == "." || c == "!" || c == "?" { ended = true } else if c.isNewline || (ended && c.isWhitespace) { start = true }
            out.append(c)
        }
        return out
    }

    // The single word in a selection, without the punctuation around it; nil for none, or more than one.
    static func oneWord(_ text: String?) -> String? {
        let around = CharacterSet.whitespacesAndNewlines.union(CharacterSet(charactersIn: SmartSwitch.wordEnders + "\"()\u{200E}\u{200F}"))
        let word = (text ?? "").trimmingCharacters(in: around)
        guard word.count <= 50, word.contains(where: { $0.isLetter }),
              !word.contains(where: { $0.isWhitespace || $0 == "," }) else { return nil }   // My words is split at commas
        return word
    }

    // A few words next to the menu bar icon, for a moment.
    func note(_ text: String) {
        guard let button = app.statusItem?.button else { return }
        let title = " " + text
        button.title = title
        button.imagePosition = .imageLeft
        DispatchQueue.main.asyncAfter(deadline: .now() + 4) { if button.title == title { button.title = "" } }
    }

    // MARK: Self-test

    static func selfTest() -> Int32 {
        var fails: Int32 = 0
        func check(_ ok: Bool, _ what: String) {
            print((ok ? "ok    " : "FAIL  ") + what)
            if !ok { fails += 1 }
        }
        var g = ClickGate()
        var steps = [g.down(.maskControl, paused: false, usable: true), g.up(), !g.up()]
        check(!steps.contains(false), "menu: Control + right-click opens it once, and the app sees neither press nor release")
        steps = [!g.down([], paused: false, usable: true), !g.up()]
        check(!steps.contains(false), "menu: a plain right-click is left alone")
        steps = [CGEventFlags.maskShift, .maskAlternate, .maskCommand].map { !g.down([.maskControl, $0], paused: false, usable: true) }
        check(!steps.contains(false), "menu: with Shift, Option or Command held too, the click is left alone")
        steps = [!g.down(.maskControl, paused: true, usable: true), !g.down(.maskControl, paused: false, usable: false), !g.up()]
        check(!steps.contains(false), "menu: paused, or with no app to be for, the click is left alone")
        let shai = "\u{05E9}\u{05D9}", tsahal = "\u{05E6}\u{05D4}\"\u{05DC}"
        check(oneWord(shai + ", ") == shai && oneWord("(hello).") == "hello" && oneWord(tsahal) == tsahal,
              "menu: the selected word, without the punctuation around it")
        check(keepWord(" akuo, ") == "akuo" && keepWord(",usv") == ",usv" && [nil, " ", "two words"].allSatisfy { keepWord($0) == nil },
              "menu: the one word for the never-change list, as typed")
        check(sentenceCase("hELLO wORLD. HOW? see a.COM\r\n\"yes\" 3.5 KG") == "Hello world. How? See a.com\r\n\"Yes\" 3.5 kg" && sentenceCase(shai) == shai,
              "menu: a capital at the start of each sentence and line only")
        check(swapCase("hELLO wORLD 1") == "Hello World 1", "menu: text typed with Caps Lock on")
        var fix = LastFix(pid: 0, back: "akuo ", text: "x ", backSource: "")
        steps = [fix.typed("a"), fix.typed("b"), fix.erased(), fix.typed(" ")]
        check(!steps.contains(false) && fix.after == "a ", "undo: what was typed after the fix is kept, Delete too")
        var fresh = LastFix(pid: 0, back: "a", text: "b", backSource: "")
        steps = [!fix.typed("\r"), !fix.typed(nil), !fresh.erased()]
        check(!steps.contains(false), "undo: not after Return, an arrow, or erasing into the fixed word")
        let fixes = [LastFix(pid: 0, back: "vhh akuo, ", text: "HI SHALOM, ", backSource: ""),
                     LastFix(pid: 0, back: "ch, ", text: "BYT ", backSource: "")]
        func undone(_ s: String) -> String? { SmartSwitch.unfixed(fixes, s) }
        check(undone("SHALOM") == "akuo" && undone("HI ") == "vhh " && undone("HI SHALOM,") == "vhh akuo,",
              "undo: a selected word that was fixed becomes what was typed")
        check(undone("BYT") == "ch," && undone("other") == nil && undone(" ") == nil,
              "undo: a comma key that was a letter comes back, and other words are left alone")
        let us = SmartSwitch.keyboardLayouts(all: true).first { $0.id == "com.apple.keylayout.US" }
        if let us = us {   // Option-E is the accent of é
            let e = KeyStroke(code: UInt16(kVK_ANSI_E), shift: false, option: true, caps: false)
            let plain = KeyStroke(code: UInt16(kVK_ANSI_E), shift: false, option: false, caps: false)
            check(SmartSwitch.isDead(e, us) && !SmartSwitch.isDead(plain, us), "undo: accent keys that wait for a letter are recognized")
        }
        check([nil, "", "two words", "a,b", "123"].allSatisfy { oneWord($0) == nil }, "menu: nothing, several words or a number is not a word to add")
        return fails
    }
}

extension AppDelegate {
    @objc func clickMenuBoxClicked(_ sender: NSButton) { clickMenu.setOn(sender.state == .on) }
}
