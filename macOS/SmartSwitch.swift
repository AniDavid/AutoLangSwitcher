// Smart Keyboard Auto Switch for macOS: the same feature as Windows/SmartSwitch.cs. It notices a word
// typed with the wrong input source (e.g. "akuo" when Hebrew was meant) and suggests the fix or makes it.
// Off by default; while it is off no event tap is installed. Typed keys stay in memory until the word
// ends: never saved, never logged. Needs the Accessibility permission (to read keys and to retype).

import Cocoa
import Carbon
import IOKit.hidsystem

struct KeyStroke { var code: UInt16; var shift, option, caps: Bool; var quote: Character? = nil }   // quote: see isQuote
struct TypedWord { var keys: [KeyStroke]; var source: String }   // source: input source id
struct KeyLayout { let id: String; let lang: String; let data: Data }

// Event tap callback (a C function): hands the event to the SmartSwitch on the main thread.
private func smartTapCallback(proxy: CGEventTapProxy, type: CGEventType, event: CGEvent,
                              info: UnsafeMutableRawPointer?) -> Unmanaged<CGEvent>? {
    guard let info = info else { return Unmanaged.passUnretained(event) }
    let me = Unmanaged<SmartSwitch>.fromOpaque(info).takeUnretainedValue()
    let swallow = me.handle(type, event)   // the tap runs on the main run loop
    return swallow ? nil : Unmanaged.passUnretained(event)
}

final class SmartSwitch {
    // Keys the user can pick to apply (or undo) a fix; there is no Pause/Break key on a Mac. A letter is
    // matched by what the key types in an enabled layout, so it follows AZERTY and other layouts.
    struct FixKey { let name: String; let letter: String?; let code: Int }
    static let fixKeys = [FixKey(name: "Control+Option+Z", letter: "z", code: 0),
                          FixKey(name: "Control+Option+X", letter: "x", code: 0),
                          FixKey(name: "Control+Option+F", letter: "f", code: 0),
                          FixKey(name: "F13", letter: nil, code: kVK_F13)]
    static let wordEnders = ".,?!:;"     // punctuation that ends a word like Space does
    static let marker: Int64 = 0x414C53   // tags the key events we post ourselves
    static let lookBack = 3               // earlier words of the same run that a fix may also change
    enum Verdict { case no, ambiguous, clear }

    unowned let app: AppDelegate
    var on = false, auto = false
    var fixKey = 0   // index into fixKeys
    var tap: CFMachPort?
    var askedForAccess = false
    var layouts: [KeyLayout] = []
    var word: [KeyStroke] = []
    var history: [TypedWord] = []   // the words before it, separated by single spaces ("a run")
    var wordPid: pid_t = 0
    // The word and run of the app typed in before this one, kept for when the user Command-Tabs back.
    var saved: (pid: pid_t, word: [KeyStroke], history: [TypedWord])?
    var marked = false              // the word being typed has niqqud: the rest of it is not checked
    var keyCount = 0                // key presses so far; a change means the user typed on after a word ended

    // The fix for the last words, waiting for the fix key (suggest mode), or the undo of a fix just made.
    var fixText: String?
    var fixBack = "", fixSource = "", fixBackSource = ""
    var fixErase = 0, fixPid: pid_t = 0, fixIsUndo = false
    var fixOpenEnd = false   // ended with punctuation: a Space may still follow
    var fixCapsOff = false   // the words were typed with Caps Lock on by mistake: turn it off too
    var fixForced = false    // made by the fix key with no fix waiting
    // The last word ended (and what ended it), for the fix key when no fix is waiting ("force fix").
    var lastWord: (word: TypedWord, ender: String, pid: pid_t)?
    var fixUntil = Date.distantPast
    // For Undo in the Control + right-click menu (ClickMenu.swift): the last fix while it is known where it is, and the latest ones.
    var lastFix: LastFix?
    var recentFixes: [LastFix] = []   // newest first; never saved
    var returnDeadline = Date.distantPast   // a fix made inside the tap after this is dropped
    // Words never to change (lower case): the ones whose fix the user undid, plus any the user added.
    var keepWords = Set<String>()
    // The user's own dictionary (lower case): real words the system dictionary doesn't know (slang, names). They
    // are left alone, and fixed when typed on the wrong keyboard.
    static var myWords = Set<String>()
    // Apps where smart switch stays off (bundle ids, lower case; "prefix*" matches a family). Code editors
    // and terminals by default: there, keys may be commands (Vim), auto-complete changes the text, and
    // Return runs things.
    static let defaultOffApps = ["com.microsoft.vscode", "com.todesktop.*", "com.exafunction.windsurf", "com.apple.dt.xcode",
                                 "com.jetbrains.*", "com.google.android.studio", "com.sublimetext.*", "org.vim.macvim",
                                 "com.apple.terminal", "com.googlecode.iterm2", "dev.warp.*", "net.kovidgoyal.kitty",
                                 "org.alacritty", "com.github.wez.wezterm", "com.mitchellh.ghostty"]
    var offApps = Set<String>()
    var offPid: pid_t = -1, offHere = false   // offHere: worked out for the app with offPid
    var warmLangs = Set<String>()   // languages whose spell checker is loaded
    static let returnBudget = 0.15   // seconds a fix may take inside the tap (macOS gives up on slow taps)

    var fixKeyName: String { Self.fixKeys[fixKey].name }

    init(app: AppDelegate) { self.app = app }

    // MARK: Settings

    func load() {
        on = UserDefaults.standard.bool(forKey: "smartSwitch")
        auto = UserDefaults.standard.bool(forKey: "smartSwitchAuto")
        fixKey = min(max(UserDefaults.standard.integer(forKey: "smartSwitchKey"), 0), Self.fixKeys.count - 1)
        keepWords = Set(UserDefaults.standard.stringArray(forKey: "smartSwitchNeverChange") ?? [])
        Self.myWords = Set(UserDefaults.standard.stringArray(forKey: "smartSwitchMyWords") ?? [])
        offApps = Set((UserDefaults.standard.stringArray(forKey: "smartSwitchOffApps") ?? Self.defaultOffApps).map { $0.lowercased() })
        if on { start() }
    }

    func set(on newOn: Bool, auto newAuto: Bool, key: Int) {
        auto = newAuto
        fixKey = key
        if newOn != on {
            on = newOn
            if on { start() } else { stop() }
        }
        UserDefaults.standard.set(on, forKey: "smartSwitch")
        UserDefaults.standard.set(auto, forKey: "smartSwitchAuto")
        UserDefaults.standard.set(fixKey, forKey: "smartSwitchKey")
    }

    var myWordsText: String { Self.myWords.sorted().joined(separator: "\n") }

    func setMyWords(_ text: String, keeping: Set<String> = []) {
        Self.myWords = Set(text.split(whereSeparator: { $0.isWhitespace || $0 == "," }).map { $0.lowercased() }).union(keeping)
        saveMyWords()
    }

    // False if it was there already.
    func addMyWord(_ word: String) -> Bool {
        let added = Self.myWords.insert(word.lowercased()).inserted
        if added { saveMyWords() }
        return added
    }

    private func saveMyWords() {
        UserDefaults.standard.set(Self.myWords.sorted(), forKey: "smartSwitchMyWords")
    }

    // The never-change list as text, one word per line.
    var keepWordsText: String { keepWords.sorted().joined(separator: "\n") }

    // Replaces the list with the words in `text` (separated by spaces or new lines), plus `keeping`, and saves it.
    func setKeepWords(_ text: String, keeping: Set<String> = []) {
        keepWords = Self.keepWordsOf(text).union(keeping)
        UserDefaults.standard.set(keepWords.sorted(), forKey: "smartSwitchNeverChange")
    }

    // Commas are part of a word: words are listed as typed, and the comma key is a letter on the Hebrew keyboard. Only at
    // the end they are dropped (see isKept).
    static func keepWordsOf(_ text: String) -> Set<String> {
        Set(text.split(whereSeparator: { $0.isWhitespace }).map { withoutEnders($0.lowercased()) }.filter { !$0.isEmpty })
    }

    static func withoutEnders(_ word: String) -> String {
        String(word.reversed().drop(while: { wordEnders.contains($0) }).reversed())
    }

    var offAppsText: String { offApps.sorted().joined(separator: "\n") }

    func setOffApps(_ text: String) {
        // An app without a bundle id is listed by its file name, which can have spaces.
        offApps = Set(text.split(whereSeparator: { $0.isNewline || $0 == "," })
                        .map { $0.trimmingCharacters(in: .whitespaces).lowercased() }.filter { !$0.isEmpty })
        UserDefaults.standard.set(offApps.sorted(), forKey: "smartSwitchOffApps")
        offPid = -1   // work it out again
    }

    func isOff(_ appID: String) -> Bool {
        let id = appID.lowercased()
        return offApps.contains { $0.hasSuffix("*") ? id.hasPrefix(String($0.dropLast())) : id == $0 }
    }

    // Turns smart switch off (or back on) in these apps, as picked on the Apps tab. An app turned off by a
    // "prefix*" line stays off until that line is edited on the Smart switch off tab.
    func setAppsOff(_ ids: [String], _ off: Bool) {
        for id in ids.map({ $0.lowercased() }) {
            if off { offApps.insert(id) } else { offApps.remove(id) }
        }
        UserDefaults.standard.set(offApps.sorted(), forKey: "smartSwitchOffApps")
        offPid = -1
    }

    // Is smart switch off in the frontmost app? Worked out once per app.
    func isOffHere() -> Bool {
        guard let front = NSWorkspace.shared.frontmostApplication else { return false }
        if front.processIdentifier == offPid { return offHere }
        offPid = front.processIdentifier
        let id = front.bundleIdentifier ?? front.executableURL?.lastPathComponent ?? ""
        offHere = isOff(id)
        if offHere { app.log("smart switch is off in \(id) (Smart switch off tab)") }
        return offHere
    }

    // Undone words are saved without a trailing comma or period, but those keys may still be in the
    // typed word (on a Hebrew/English Mac they are Hebrew letters).
    func isKept(_ typed: String) -> Bool {
        let t = typed.lowercased()
        return keepWords.contains(t) || keepWords.contains(Self.withoutEnders(t))
    }

    // True once every enabled language's spell checker is loaded. Loading one can be slow, so it never
    // happens inside the tap: the missing ones are loaded right after it returns.
    func spellersReady() -> Bool {
        let missing = Set(layouts.map { $0.lang }).subtracting(warmLangs)
        for lang in missing {
            DispatchQueue.main.async { _ = Spelling.check(lang, "a"); self.warmLangs.insert(lang) }
        }
        return missing.isEmpty
    }

    func start() {
        guard on, tap == nil else { return }
        // Asks macOS for the Accessibility permission once; then waits for the user to give it.
        let options = ["AXTrustedCheckOptionPrompt": !askedForAccess] as CFDictionary   // kAXTrustedCheckOptionPrompt
        let trusted = AXIsProcessTrustedWithOptions(options)
        if !trusted {
            if !askedForAccess {
                app.log("smart switch is waiting for the Accessibility permission (System Settings > Privacy & Security > Accessibility)")
            }
            askedForAccess = true
            DispatchQueue.main.asyncAfter(deadline: .now() + 3) { [weak self] in self?.start() }
            return
        }
        var mask: CGEventMask = 0
        for type in [CGEventType.keyDown, .leftMouseDown, .rightMouseDown] { mask |= CGEventMask(1) << CGEventMask(type.rawValue) }
        guard let t = CGEvent.tapCreate(tap: .cgSessionEventTap, place: .headInsertEventTap, options: .defaultTap,
                                        eventsOfInterest: mask, callback: smartTapCallback,
                                        userInfo: Unmanaged.passUnretained(self).toOpaque()) else {
            app.log("smart switch FAILED to start (no event tap)")
            return
        }
        CFRunLoopAddSource(CFRunLoopGetMain(), CFMachPortCreateRunLoopSource(nil, t, 0), .commonModes)
        tap = t
        refreshLayouts()
        _ = spellersReady()   // load them soon: a word ended with Return is checked inside the tap
        app.log("smart switch on")
        app.appKeys.moveFirst()
        app.clickMenu.moveFirst()
    }

    func stop() {
        guard let t = tap else { return }
        CGEvent.tapEnable(tap: t, enable: false)
        CFMachPortInvalidate(t)
        tap = nil
        endRun()
        setFix(nil)
        lastFix = nil   // the typing after it isn't seen any more
        app.log("smart switch off")
    }

    // MARK: Typing

    func isFixKey(_ code: UInt16, _ flags: CGEventFlags) -> Bool {
        let k = Self.fixKeys[fixKey]
        guard let letter = k.letter else { return Int(code) == k.code }
        guard flags.contains(.maskControl), flags.contains(.maskAlternate), !flags.contains(.maskCommand) else { return false }
        let s = KeyStroke(code: code, shift: false, option: false, caps: false)
        // The letter as the current layout places it (AZERTY's Z is QWERTY's W); a layout without
        // Latin letters, like Hebrew, falls back to any layout that has it.
        func z(_ l: KeyLayout) -> Bool { Self.char(s, l).map { String($0).lowercased() } == letter }
        if let cur = layouts.first(where: { $0.id == InputSources.currentID() }),
           (0..<128).contains(where: { Self.char(KeyStroke(code: UInt16($0), shift: false, option: false, caps: false), cur)
                                        .map { String($0).lowercased() } == letter }) {
            return z(cur)
        }
        return layouts.contains(where: z)
    }

    // Returns true to swallow the event: the fix key when it applies a fix, or Return when a fix comes first.
    func handle(_ type: CGEventType, _ event: CGEvent) -> Bool {
        if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
            if let t = tap { CGEvent.tapEnable(tap: t, enable: true) }
            return false
        }
        if event.getIntegerValueField(.eventSourceUserData) == Self.marker { return false }
        if app.clickMenu.isOpen { return false }   // choosing from this app's own menu
        if type != .keyDown {
            endRun()       // a click may have moved the cursor
            saved = nil    // shortcut: any click, even on the Dock; telling where it landed needs the window list
            setFix(nil)
            lastFix = nil
            return false
        }
        if isOffHere() { return false }   // its keys are left alone and don't touch other apps' words
        let code = UInt16(event.getIntegerValueField(.keyboardEventKeycode))
        let flags = event.flags
        if isFixKey(code, flags) {
            if fixText != nil, Date() >= fixUntil || NSWorkspace.shared.frontmostApplication?.processIdentifier != fixPid { setFix(nil) }   // too late for it
            if fixText != nil {
                DispatchQueue.main.async { self.applyFix() }
                return true
            }
            // No fix waiting: convert the word just typed anyway ("tbh" typed for the Hebrew word for "I",
            // real in both languages).
            var target: (word: TypedWord, ender: String, pid: pid_t)? = word.isEmpty ? lastWord : nil
            if let c = currentWord() { target = (c.0, "", c.1) }
            if on, !app.paused, let t = target, NSWorkspace.shared.frontmostApplication?.processIdentifier == t.pid {
                DispatchQueue.main.async { self.forceFix(t.word, ender: t.ender, pid: t.pid) }
                return true
            }
            // Nothing typed just now (a click, Shift+arrows or Command-A clears that): change the selected text,
            // if any (SelectionFix.swift). The key is held back, and sent on when nothing is selected.
            if on, !app.paused, let pid = NSWorkspace.shared.frontmostApplication?.processIdentifier {
                DispatchQueue.main.async { self.fixSelection(pid: pid, key: (code, flags)) }
                return true
            }
        }
        keyCount += 1
        trackLastFix(code, flags)
        if Int(code) == kVK_Space, fixText != nil, fixOpenEnd, !fixIsUndo, !app.paused,
           NSWorkspace.shared.frontmostApplication?.processIdentifier == fixPid {
            // "akuo," then Space: the suggestion stays, and the fix keeps the Space.
            fixText! += " "
            fixBack += " "
            fixErase += 1
            fixOpenEnd = false
            endRun()
            return false
        }
        if fixText != nil { setFix(nil) }   // typing on: the suggestion no longer applies
        if Int(code) == kVK_Tab, flags.contains(.maskCommand), !flags.contains(.maskControl) { return false }   // Command-Tab
        if app.paused || flags.contains(.maskCommand) || flags.contains(.maskControl) || IsSecureEventInputEnabled() {
            endRun()   // paused, a shortcut, or a password field: not part of a word
            return false
        }
        var s = KeyStroke(code: code, shift: flags.contains(.maskShift), option: flags.contains(.maskAlternate),
                          caps: flags.contains(.maskAlphaShift))
        switch Int(code) {
        case kVK_Delete:
            if word.isEmpty { history.removeAll(); lastWord = nil } else { word.removeLast() }   // editing an earlier word: forget the run
            return false
        case kVK_Space:
            endWord(" ")
            return false
        case kVK_Return, kVK_ANSI_KeypadEnter:
            // Fix-automatically mode checks the word before Return goes through (it may send a message):
            // right here in the tap, so nothing typed after Return can come first.
            var swallow = false
            if auto, spellersReady(), case let (w, pid)? = currentWord() {
                returnDeadline = Date().addingTimeInterval(Self.returnBudget)
                swallow = check(w, history, pid, keyCount, ender: "", thenReturn: flags.intersection(.maskShift))
            }
            endRun()
            return swallow   // when fixed, the retyping ends with a new Return
        default:
            break
        }
        let current = layouts.first { $0.id == InputSources.currentID() }
        if let l = current, let c = Self.char(s, l), c.unicodeScalars.contains(where: NiqqudChart.isNiqqud) {
            markTyped()
            return false
        }
        // A key belongs to the word if it is a letter in any enabled layout: in English the Hebrew letter
        // tav is the comma key, for example.
        if layouts.contains(where: { Self.char(s, $0)?.isLetter == true }) {
            if !marked { word.append(s) }
            return false
        }
        // A quote mark right after a letter may be inside a Hebrew acronym (see isAcronym), so it stays in the word.
        if let l = current, let c = Self.char(s, l), Self.isQuote(c), !word.isEmpty,
           layouts.contains(where: { Self.twoLetter($0.lang) == "he" }) {
            if word.contains(where: { $0.quote != nil }) {
                endWord(String(c))   // a closing quote
            } else {
                s.quote = c
                word.append(s)
            }
            return false
        }
        if let l = current, let c = Self.char(s, l), Self.wordEnders.contains(c) {
            endWord(String(c))
        } else {
            endRun()   // Tab, arrows, digits... end the run without a check
        }
        return false
    }

    // Letters after a quote mark that don't make the word a Hebrew acronym: the word starts after the quote.
    func splitAtQuote() {
        guard let quote = word.firstIndex(where: { $0.quote != nil }),
              let id = InputSources.currentID(), let layout = layouts.first(where: { $0.id == id }) else { return }
        // Comma and period keys at the end may be punctuation after the acronym.
        var end = word.count
        while end > quote + 1, let c = Self.char(word[end - 1], layout), Self.wordEnders.contains(c) { end -= 1 }
        if end - quote - 1 < 2 || looksAcronym(word, layout) || looksAcronym(Array(word[..<end]), layout) { return }
        word.removeFirst(quote + 1)
        history.removeAll()
    }

    func looksAcronym(_ keys: [KeyStroke], _ layout: KeyLayout) -> Bool {
        guard let he = layouts.first(where: { Self.twoLetter($0.lang) == "he" }),
              let typed = Self.text(keys, layout), let meant = Self.text(keys, he) else { return false }
        return Self.isAcronymShape(typed, meant)
    }

    // The word ended with Space or punctuation (`ender`, already typed): check it once the tap returns.
    func endWord(_ ender: String) {
        guard case let (w, pid)? = currentWord() else {
            endRun()   // two spaces in a row, or punctuation after a space
            return
        }
        let before = history, count = keyCount
        lastWord = (w, ender, pid)
        DispatchQueue.main.async { _ = self.check(w, before, pid, count, ender: ender, thenReturn: nil) }
        word.removeAll()
        // Punctuation ends the run too, also when its key went into the word as a letter ("akuo,").
        let layout = layouts.first { $0.id == w.source }
        if ender != " " || w.keys.last?.quote != nil || layout.flatMap({ Self.char(w.keys.last!, $0) }).map({ Self.wordEnders.contains($0) }) == true {
            history.removeAll()
            return
        }
        history.append(w)
        if history.count > Self.lookBack { history.removeFirst() }
    }

    // The word typed so far and the app it is typed in, or nil when there is none.
    func currentWord() -> (TypedWord, pid_t)? {
        splitAtQuote()
        guard !word.isEmpty, let source = InputSources.currentID(),
              let pid = NSWorkspace.shared.frontmostApplication?.processIdentifier else { return nil }
        return (TypedWord(keys: word, source: source), pid)
    }

    // Another app came to the front: keep this app's word, and pick up the new one's if it was the app
    // typed in just before.
    func switched(to pid: pid_t) {
        let back = saved?.pid == pid ? saved : nil
        saved = (wordPid, word, history)
        word = back?.word ?? []
        history = back?.history ?? []
        wordPid = pid
        marked = false
    }

    // Niqqud was typed: the word is in the right language, and no dictionary has it with its marks.
    func markTyped(inWord: Bool = true) {
        keyCount += 1   // also cancels a word check still waiting to run
        setFix(nil)
        lastFix = nil
        endRun()
        marked = inWord
    }

    func endRun() {
        marked = false
        lastWord = nil
        word.removeAll()
        history.removeAll()
    }

    // `before`: the earlier words of the same run, oldest first. `ender`: what was typed after the word
    // (" ", punctuation, or "" for Return, which `thenReturn` then types after the fix, with those flags).
    // Returns true if it fixed the words right away.
    func check(_ current: TypedWord, _ before: [TypedWord], _ pid: pid_t, _ count: Int,
               ender: String, thenReturn: CGEventFlags?) -> Bool {
        guard on, count == keyCount, NSWorkspace.shared.frontmostApplication?.processIdentifier == pid,
              !IsSecureEventInputEnabled() else { return false }
        if thenReturn == nil { refreshLayouts() }   // not inside the tap, which must be quick
        guard let layout = layouts.first(where: { $0.id == current.source }) else { return false }
        // The end of the run, current word last. A word typed with another source, or one on the
        // never-change list, cuts it.
        var run: [[KeyStroke]] = [], typed: [String] = []
        for w in before + [current] {
            if w.source == layout.id, let t = Self.text(w.keys, layout), !isKept(t) {
                run.append(w.keys)
                typed.append(t)
            } else {
                run.removeAll()
                typed.removeAll()
            }
        }
        if run.isEmpty { return false }
        // Caps Lock on by mistake: a second pass reads the keys as if it were off ("AKUO" meant as Hebrew).
        let anyCaps = run.contains { $0.contains { $0.caps } }
        for capsOff in anyCaps ? [false, true] : [false] {
        for other in layouts where Self.twoLetter(other.lang) != Self.twoLetter(layout.lang) {
            let meant = run.map { Self.text(capsOff ? $0.map { var k = $0; k.caps = false; return k } : $0, other) }
            guard let first = Self.fixStart(typed, layout.lang, meant, other.lang) else { continue }
            let typedRun = typed[first...].joined(separator: " ")
            let meantRun = meant[first...].compactMap { $0 }.joined(separator: " ")
            let n = typed.count - first
            let words = n == 1 ? "word" : "\(n) words"
            let name = InputSources.name(other.id)
            app.log("smart switch \(app.currentApp ?? "?"): last \(words) looked like \(name)" +
                    (auto ? ", fixed" : ", suggested (\(fixKeyName))"))
            fixBack = typedRun + ender
            fixErase = fixBack.count   // the words and what was typed after them
            fixPid = pid
            fixSource = other.id
            fixBackSource = layout.id
            fixIsUndo = false
            fixForced = false
            fixCapsOff = capsOff
            fixOpenEnd = ender.count == 1 && ender != " " && thenReturn == nil
            if auto {
                setFix(meantRun + ender)
                return applyFix(thenReturn: thenReturn)
            }
            setFix(meantRun + ender, hint: "Fix \u{2192} \(name): \(fixKeyName)")
            return false
        }
        }
        // "hwebserver" (the webserver), "serverim" (servers): an English word with a Hebrew prefix or ending,
        // all typed on the Hebrew keyboard.
        if let cur = Self.text(current.keys, layout), !isKept(cur),
           let found = Self.gluedMeant(current.keys, layout, cur, layouts) {
            let (fixed, other) = found
            let name = InputSources.name(other.id)
            app.log("smart switch \(app.currentApp ?? "?"): word with a prefix or ending looked like \(name)" +
                    (auto ? ", fixed" : ", suggested (\(fixKeyName))"))
            fixBack = cur + ender
            fixErase = fixBack.count
            fixPid = pid
            fixSource = layout.id   // the prefix's language stays
            fixBackSource = layout.id
            fixIsUndo = false
            fixForced = false
            fixCapsOff = false
            fixOpenEnd = ender.count == 1 && ender != " " && thenReturn == nil
            if auto {
                setFix(fixed + ender)
                return applyFix(thenReturn: thenReturn)
            }
            setFix(fixed + ender, hint: "Fix \u{2192} \(name): \(fixKeyName)")
            return false
        }
        // "akuo,": on a Hebrew/English Mac the comma key is also a Hebrew letter, so it went into the
        // word. Try again with it as punctuation.
        if current.keys.count > 1, let last = current.keys.last, let c = Self.char(last, layout),
           Self.wordEnders.contains(c) {
            return check(TypedWord(keys: Array(current.keys.dropLast()), source: current.source), before, pid, count,
                         ender: String(c) + ender, thenReturn: thenReturn)
        }
        return false
    }

    // The fix key with no fix waiting: change the word to the other keyboard language, even though it
    // looked right (a real word in both). With more than two languages, one where it is a real word wins.
    func forceFix(_ w: TypedWord, ender e: String, pid: pid_t) {
        guard on, NSWorkspace.shared.frontmostApplication?.processIdentifier == pid, !IsSecureEventInputEnabled(),
              let layout = layouts.first(where: { $0.id == w.source }) else { return }
        var keys = w.keys, ender = e
        if keys.count > 1, let c = Self.char(keys[keys.count - 1], layout), Self.wordEnders.contains(c), !looksAcronym(keys, layout) {
            keys.removeLast()   // "akuo," with the comma key: keep the comma as it is
            ender = String(c) + ender
        }
        guard let typed = Self.text(keys, layout) else { return }
        var best: (layout: KeyLayout, text: String)?
        for other in layouts where Self.twoLetter(other.lang) != Self.twoLetter(layout.lang) {
            guard let t = Self.text(keys, other) else { continue }
            if let b = best, !(Self.isWord(other.lang, t) == true && Self.isWord(b.layout.lang, b.text) != true) { continue }
            best = (other, t)
        }
        guard let b = best else { return }
        app.log("smart switch \(app.currentApp ?? "?"): \(fixKeyName) pressed, last word changed to \(InputSources.name(b.layout.id))")
        fixBack = typed + ender
        fixErase = fixBack.count
        fixPid = pid
        fixSource = b.layout.id
        fixBackSource = layout.id
        fixIsUndo = false
        fixForced = true
        fixCapsOff = false
        fixOpenEnd = false
        setFix(b.text + ender)
        applyFix()
    }

    // A pending fix for 10 seconds, with an optional hint next to the menu bar icon.
    func setFix(_ text: String?, hint: String? = nil) {
        fixText = text
        if text != nil { fixUntil = Date().addingTimeInterval(10) }
        if let button = app.statusItem?.button {
            button.title = hint.map { " " + $0 } ?? ""
            button.imagePosition = .imageLeft
        }
        guard hint != nil else { return }
        DispatchQueue.main.asyncAfter(deadline: .now() + 10) { [weak self] in
            if let self = self, Date() >= self.fixUntil { self.setFix(nil) }
        }
    }

    // `thenReturn`: press Return (with these modifier flags) after the retyped text, or nil.
    @discardableResult
    func applyFix(thenReturn: CGEventFlags? = nil) -> Bool {
        guard let text = fixText else { return false }
        setFix(nil)
        guard Date() < fixUntil, NSWorkspace.shared.frontmostApplication?.processIdentifier == fixPid else { return false }
        if thenReturn != nil, Date() > returnDeadline {
            // macOS may already have let the Return through: a fix now would send a second message.
            app.log("smart switch \(app.currentApp ?? "?"): the check took too long, word left alone")
            return false
        }
        InputSources.select(fixSource)   // the app then remembers it like a switch made by hand
        if fixCapsOff && !fixIsUndo { Self.turnCapsLockOff() }
        Self.retype(erase: fixErase, text: text, thenReturn: thenReturn)
        history.removeAll()   // the screen now differs from what was typed
        word.removeAll()
        lastWord = nil
        lastFix = nil
        if !fixIsUndo {
            let made = LastFix(pid: fixPid, back: fixBack, text: text, backSource: fixBackSource, learn: !fixForced)
            rememberFix(made)
            if thenReturn == nil { lastFix = made }
        }
        if fixIsUndo, fixForced {
            app.log("smart switch \(app.currentApp ?? "?"): fix undone")
            return true
        }
        if fixIsUndo {
            setKeepWords(keepWordsText + "\n" + text)
            app.log("smart switch \(app.currentApp ?? "?"): fix undone, those words are on the never-change list now")
            return true
        }
        if thenReturn != nil { return true }   // after Return there is nothing left to undo on this line
        // The fix key again, before typing anything else, puts the words back.
        fixIsUndo = true
        fixOpenEnd = false
        fixErase = text.count
        swap(&fixSource, &fixBackSource)
        let back = fixBack
        fixBack = text
        setFix(back)
        return true
    }

    // Caps Lock is a state of the keyboard: a key event can't change it.
    static func turnCapsLockOff() {
        let service = IOServiceGetMatchingService(kIOMasterPortDefault, IOServiceMatching(kIOHIDSystemClass))
        guard service != 0 else { return }
        defer { IOObjectRelease(service) }
        var connect: io_connect_t = 0
        guard IOServiceOpen(service, mach_task_self_, UInt32(kIOHIDParamConnectType), &connect) == KERN_SUCCESS else { return }
        IOHIDSetModifierLockState(connect, Int32(kIOHIDCapsLockState), false)
        IOServiceClose(connect)
    }

    // Deletes `erase` characters, then types `text`, as key events tagged with `marker`.
    static func retype(erase: Int, text: String, thenReturn: CGEventFlags? = nil) {
        let src = CGEventSource(stateID: .privateState)
        src?.userData = marker
        func post(_ code: Int, _ s: String?, _ flags: CGEventFlags = []) {
            for down in [true, false] {
                guard let e = CGEvent(keyboardEventSource: src, virtualKey: CGKeyCode(code), keyDown: down) else { continue }
                e.flags = flags   // the user may still be holding Control+Option
                if let s = s {
                    let u = Array(s.utf16)
                    e.keyboardSetUnicodeString(stringLength: u.count, unicodeString: u)
                }
                e.post(tap: .cghidEventTap)
            }
        }
        for _ in 0..<erase { post(kVK_Delete, nil) }
        for ch in text { post(ch == " " ? kVK_Space : 0, String(ch)) }
        if let flags = thenReturn { post(kVK_Return, nil, flags) }
    }

    // MARK: Keyboard layouts

    // The enabled keyboard layouts (input methods without a key layout are skipped).
    func refreshLayouts() {
        layouts = Self.keyboardLayouts()
    }

    // all: also the installed layouts that aren't enabled (for the self-test).
    static func keyboardLayouts(all: Bool = false) -> [KeyLayout] {
        let filter: [String: Any] = [kTISPropertyInputSourceCategory as String: kTISCategoryKeyboardInputSource as String,
                                     kTISPropertyInputSourceIsSelectCapable as String: true]
        let list = TISCreateInputSourceList(filter as CFDictionary, all)?.takeRetainedValue() as? [TISInputSource] ?? []
        return list.compactMap { src -> KeyLayout? in   // typed: Swift before 5.7 cannot infer it
            guard let id = InputSources.property(src, kTISPropertyInputSourceID),
                  let p = TISGetInputSourceProperty(src, kTISPropertyUnicodeKeyLayoutData) else { return nil }
            let data = Unmanaged<CFData>.fromOpaque(p).takeUnretainedValue() as Data
            var lang = ""
            if let lp = TISGetInputSourceProperty(src, kTISPropertyInputSourceLanguages),
               let langs = Unmanaged<CFArray>.fromOpaque(lp).takeUnretainedValue() as? [String],
               let primary = langs.first {
                lang = primary
            }
            return KeyLayout(id: id, lang: lang, data: data)
        }
    }

    // The character a key gives in a layout, or nil.
    static func char(_ s: KeyStroke, _ layout: KeyLayout) -> Character? {
        if let q = s.quote { return q }   // not always on the same key: British keyboards may have it on 2
        var mods: UInt32 = 0
        if s.shift { mods |= UInt32(shiftKey >> 8) }
        if s.option { mods |= UInt32(optionKey >> 8) }
        if s.caps { mods |= UInt32(alphaLock >> 8) }
        var dead: UInt32 = 0
        var len = 0
        var chars = [UniChar](repeating: 0, count: 4)
        let status = layout.data.withUnsafeBytes { raw -> OSStatus in
            guard let base = raw.baseAddress else { return OSStatus(paramErr) }
            return UCKeyTranslate(base.assumingMemoryBound(to: UCKeyboardLayout.self), s.code, UInt16(kUCKeyActionDown),
                                  mods, UInt32(LMGetKbdType()), OptionBits(kUCKeyTranslateNoDeadKeysMask),
                                  &dead, 4, &len, &chars)
        }
        guard status == noErr, len > 0 else { return nil }
        let str = String(utf16CodeUnits: chars, count: len)
        return str.count == 1 ? str.first : nil
    }

    static func text(_ keys: [KeyStroke], _ layout: KeyLayout) -> String? {
        var out = ""
        for k in keys {
            guard let c = char(k, layout) else { return nil }
            out.append(c)
        }
        return out
    }

    static func twoLetter(_ lang: String) -> String {
        String(lang.prefix { $0 != "-" && $0 != "_" })
    }

    // Letters a language glues to the front of a word: Hebrew's and, the, in, as, to, from, that.
    static let prefixLetters: [String: Set<Character>] = ["he": Set("\u{05D5}\u{05D4}\u{05D1}\u{05DB}\u{05DC}\u{05DE}\u{05E9}")]

    // Endings a language glues to the end of a word: Hebrew's plurals -im and -ot.
    static let suffixEndings: [String: [String]] = ["he": ["\u{05D9}\u{05DD}", "\u{05D5}\u{05EA}"]]

    // A word of another language typed on this keyboard with this language's prefix letters (up to 3) and/or
    // ending glued on ("hwebserver", "serverim"): the prefix and ending as typed, the middle as meant, and the
    // middle's layout, if the middle is a real word and the whole isn't. Otherwise nil.
    static func gluedMeant(_ keys: [KeyStroke], _ layout: KeyLayout, _ typed: String,
                           _ layouts: [KeyLayout]) -> (String, KeyLayout)? {
        let two = twoLetter(layout.lang)
        guard let prefixes = prefixLetters[two], isWord(layout.lang, typed) != true else { return nil }
        let chars = Array(typed)
        guard chars.count == keys.count else { return nil }
        for p in 0...3 {
            if p > 0 && (p > chars.count || !prefixes.contains(chars[p - 1])) { break }
            for s in [""] + (suffixEndings[two] ?? []) {
                let len = keys.count - p - s.count
                if (p == 0 && s.isEmpty) || len < 3 || !typed.hasSuffix(s) { continue }
                for other in layouts where twoLetter(other.lang) != two {
                    if let meant = text(Array(keys[p..<p + len]), other),
                       isWrongLanguage(String(chars[p..<p + len]), layout.lang, meant, other.lang) {
                        return (String(chars[..<p]) + meant + s, other)
                    }
                }
            }
        }
        return nil
    }

    // MARK: Deciding (the same rules as Windows/SmartSwitch.cs)

    // A run of words, current word last, as typed and as the same keys give in another layout.
    // Returns the index of the first word to change, or nil to leave the run alone.
    //  - A word that is gibberish here but a real word there ("akuo" / shalom) is clear.
    //  - A real word in both languages ("do" / gam) is ambiguous: it is changed only together with a
    //    clear word next to it, and not when a word that is real only here comes before it
    //    ("I went to akuo": "to" stays English, like "went").
    static func fixStart(_ typed: [String], _ lang: String, _ meant: [String?], _ otherLang: String) -> Int? {
        let last = typed.count - 1
        let verdict = judge(typed[last], lang, meant[last], otherLang)
        if verdict == .no { return nil }
        var first = last, firstClear = verdict == .clear ? last : -1
        var stoppedByWord = false
        for i in stride(from: last - 1, through: 0, by: -1) {
            let v = judge(typed[i], lang, meant[i], otherLang)
            if v == .no {
                stoppedByWord = true
                break
            }
            first = i
            if v == .clear { firstClear = i }
        }
        if firstClear < 0 { return nil }   // only ambiguous words: no evidence
        return stoppedByWord ? firstClear : first
    }

    static func isWrongLanguage(_ typed: String, _ lang: String, _ meant: String?, _ otherLang: String) -> Bool {
        judge(typed, lang, meant, otherLang) == .clear
    }

    // typed: the word as it came out; meant: the same keys in another layout.
    static func judge(_ typed: String, _ lang: String, _ meant: String?, _ otherLang: String) -> Verdict {
        guard let meant = meant else { return .no }
        if twoLetter(otherLang) == "he", isAcronym(typed, lang, meant) { return .clear }
        guard meant.allSatisfy({ $0.isLetter }) else { return .no }
        let bare = typed.trimmingCharacters(in: CharacterSet(charactersIn: ",.;'\"/[]`"))
        if isWord(otherLang, meant) != true { return .no }
        guard let here = isWord(lang, bare) else { return .no }
        if here { return .ambiguous }
        if myWords.contains(meant.lowercased()) { return .clear }   // the user's own word: letter statistics don't get a say
        // Second opinion: a typed word that still looks normal for its language is probably a name or
        // slang missing from the dictionary, so leave it alone. (Not for 1-2 letters.)
        let a = twoLetter(lang), b = twoLetter(otherLang)
        let looksNormal = bare.count >= 3 && LetterStats.has(a) && LetterStats.has(b) &&
            LetterStats.margin(b, meant) >= LetterStats.margin(a, bare)
        return looksNormal ? .no : .clear
    }

    // The quote mark in Hebrew acronyms: the plain one, or the Hebrew gershayim.
    static func isQuote(_ c: Character) -> Bool { c == "\"" || c == "\u{05F4}" }

    // What may follow an acronym's last letter: -i, -it, -im, -ot and the like, as in the words for
    // "female manager" (mankalit) and "reports" (dochot).
    static let acronymEndings: Set<String> = [
        "", "\u{05D9}", "\u{05D9}\u{05EA}", "\u{05D9}\u{05DD}", "\u{05D5}\u{05EA}", "\u{05D9}\u{05D9}\u{05DD}", "\u{05D9}\u{05D5}\u{05EA}",
        "\u{05E0}\u{05D9}\u{05E7}", "\u{05E0}\u{05D9}\u{05E7}\u{05D9}\u{05DD}",
    ]

    // The shape of a Hebrew acronym: Hebrew letters, a quote mark, one letter and maybe an ending ('mv"k' for Tzahal).
    // Not when what follows the quote is punctuation here ('Dana",': the comma key is the Hebrew letter tav).
    static func isAcronymShape(_ typed: String, _ meant: String) -> Bool {
        let t = Array(typed), m = Array(meant)
        guard t.count == m.count, let quote = m.firstIndex(where: { isQuote($0) }), quote >= 1, quote <= m.count - 2,
              isQuote(t[quote]), t[quote + 1].isLetter else { return false }
        let first: Character = "\u{05D0}", last: Character = "\u{05EA}"
        for (i, c) in m.enumerated() where i != quote && (c < first || c > last) { return false }
        return acronymEndings.contains(String(m[(quote + 2)...]))
    }

    // A Hebrew acronym typed on another keyboard. No dictionary is asked, as few acronyms are in one. Typed on the
    // Hebrew keyboard it is left alone: with the quote mark in it, it is no word of another language.
    // Not when the part before the quote is a real word here ('said"I': a missing space).
    static func isAcronym(_ typed: String, _ lang: String, _ meant: String) -> Bool {
        guard isAcronymShape(typed, meant), let quote = typed.firstIndex(where: { isQuote($0) }) else { return false }
        let before = String(typed[..<quote])
        return before.count < 3 || isWord(lang, before) != true   // 'gu"s' is a lawyer: short ones prove nothing
    }

    // Acronyms and chat abbreviations people type in lower case, and "i". Dictionaries don't know most of
    // them, and letter statistics can't tell them from gibberish ("cmd" looks no more English than "akt").
    static let abbreviations: Set<String> = words("""
        i ok js ts ai ui ux vs tv pc os ip id pm am db hr pr qa eu uk
        api sdk cli gui url uri http https html css json xml yaml sql cmd exe dll msi pdf docx xlsx pptx csv txt
        zip usb ssd hdd cpu gpu ram rom ios wifi vpn dns tcp udp ssh ftp smtp git npm nuget sudo bash apt dev prod
        ceo cto cfo faq diy asap btw fyi imo imho idk lol omg thx pls plz brb afk etc aka
        """)

    static func words(_ list: String) -> Set<String> {
        Set(list.split(whereSeparator: { $0.isWhitespace }).map(String.init))
    }

    // Real 1-2 letter words, for languages whose dictionary accepts almost any one or two letters.
    // Longer words go to the dictionary.
    static let shortWords: [String: Set<String>] = [
        "en": words("a i ad ah am an as at be by do eh ex go ha he hi hm if in is it me mr ms my no of oh ok on or ox pi so to uh um up us we ya ye yo"),
        "he": words("\u{05E9}\u{05DC} \u{05D0}\u{05EA} \u{05D6}\u{05D4} \u{05D6}\u{05D5} \u{05DC}\u{05D0} \u{05DB}\u{05DF} \u{05DE}\u{05D4} \u{05DE}\u{05D9} \u{05E2}\u{05DC} \u{05D0}\u{05DD} \u{05D2}\u{05DD} \u{05E8}\u{05E7} \u{05E2}\u{05DD} \u{05D9}\u{05E9} \u{05D0}\u{05D6} \u{05D3}\u{05D9} \u{05D4}\u{05DD} \u{05D4}\u{05DF} \u{05DC}\u{05D9} \u{05DC}\u{05D5} \u{05DC}\u{05DA} \u{05DC}\u{05D4} \u{05D1}\u{05D5} \u{05D1}\u{05D4} \u{05D1}\u{05D9} \u{05E4}\u{05D4} \u{05E9}\u{05DD} \u{05DB}\u{05DC} \u{05D0}\u{05DA} \u{05DB}\u{05D9} \u{05E0}\u{05D0} \u{05D0}\u{05DC} \u{05D0}\u{05E3} \u{05E2}\u{05D3} \u{05D0}\u{05D9} \u{05D0}\u{05D5} \u{05D1}\u{05DF} \u{05D1}\u{05EA} \u{05D0}\u{05D1} \u{05D0}\u{05D7} \u{05D9}\u{05D3} \u{05E4}\u{05D9} \u{05D7}\u{05D9} \u{05E7}\u{05D5} \u{05E6}\u{05D5} \u{05D2}\u{05DF} \u{05D3}\u{05D2} \u{05D7}\u{05D2} \u{05E2}\u{05E5} \u{05D2}\u{05D1} \u{05D7}\u{05DD} \u{05E7}\u{05E8} \u{05E8}\u{05E2} \u{05E2}\u{05D6} \u{05D0}\u{05E9} \u{05D9}\u{05DD} \u{05D7}\u{05DF} \u{05D2}\u{05DC} \u{05E8}\u{05D1} \u{05D4}\u{05E8} \u{05DB}\u{05E3} \u{05D3}\u{05E3} \u{05E1}\u{05DC} \u{05D2}\u{05E8} \u{05DE}\u{05E1} \u{05EA}\u{05DF} \u{05E7}\u{05D7} \u{05E9}\u{05D1} \u{05E8}\u{05D3} \u{05E6}\u{05D0} \u{05D1}\u{05D0} \u{05D6}\u{05D6} \u{05E0}\u{05E2} \u{05DB}\u{05DA} \u{05D0}\u{05D4} \u{05D3}\u{05DD} \u{05E9}\u{05DF} \u{05DC}\u{05D1} \u{05E2}\u{05D8} \u{05E6}\u{05D1} \u{05EA}\u{05D4} \u{05E1}\u{05D1} \u{05D4}\u{05D9} \u{05D9}\u{05D5} \u{05E9}\u{05D9} \u{05E6}\u{05D3} \u{05D7}\u{05D3} \u{05E6}\u{05E8} \u{05D4}\u{05D3} \u{05E4}\u{05E8} \u{05D0}\u{05D3} \u{05E9}\u{05D3} \u{05E0}\u{05D8} \u{05D5}\u{05D9} \u{05E4}\u{05DF}"),
    ]

    // Names that no dictionary has and that would be changed. With their capital: "jo" may be the Hebrew word for hot.
    // (The last one is Adel, in Hebrew.)
    static let names: Set<String> = words("Di Jo Vi \u{05D0}\u{05D3}\u{05DC}")

    // True or false, or nil when there is neither a macOS dictionary nor letter statistics.
    static func isWord(_ lang: String, _ w: String) -> Bool? {
        if w.isEmpty || !w.allSatisfy({ $0.isLetter }) { return false }
        let lower = w.lowercased()
        if abbreviations.contains(lower) || myWords.contains(lower) || names.contains(w) { return true }
        let two = twoLetter(lang)
        if let short = shortWords[two], w.count <= 2 { return short.contains(lower) }
        // A word in capitals ("AKUO", typed with Caps Lock on) is checked in lower case, as spell checkers may accept
        // anything in capitals; real acronyms ("API") are then found with their capitals.
        let asked = w.uppercased() == w && lower != w ? lower : w
        if let known = Spelling.check(lang, asked) {
            // Dictionaries list acronyms and names only with their capitals: "API", "London".
            // Not for 1-2 letters: almost every pair of capitals is some code.
            return known || (w.count >= 3 && Spelling.knownWithOtherCase(lang, asked))
        }
        if LetterStats.has(two) { return LetterStats.margin(two, w) <= 0 }
        return nil
    }

    // MARK: Self-test (AutoLangSwitcher.app/Contents/MacOS/AutoLangSwitcher --selftest)

    static func selfTest() -> Int32 {
        var fails: Int32 = 0
        func check(_ ok: Bool, _ what: String) {
            print((ok ? "ok    " : "FAIL  ") + what)
            if !ok { fails += 1 }
        }
        let shalom = "\u{05E9}\u{05DC}\u{05D5}\u{05DD}"
        check(keepWordsOf(",usv akt,\nABC, d;e\n,\n") == [",usv", "akt", "abc", "d;e"], "never-change list: words with the comma key stay whole")
        print("spelling dictionaries: " + NSSpellChecker.shared.availableLanguages.joined(separator: " "))
        if Spelling.check("en", "hello") != nil {
            check(Spelling.check("en", "hello") == true, "English dictionary knows 'hello'")
            check(Spelling.check("en", "akuo") == false, "English dictionary rejects 'akuo'")
        }
        if let he = Spelling.check("he", shalom) {
            check(he, "Hebrew dictionary knows shalom")
        } else {
            print("      no usable Hebrew dictionary: Hebrew uses letter statistics")
        }
        for lang in LetterStats.tables.keys.sorted() {
            let samples = LetterStats.tables[lang]!.samples
            let good = samples.filter { LetterStats.margin(lang, $0) <= 0 }.count
            check(good >= samples.count * 9 / 10, "\(lang) letter statistics accept \(good)/\(samples.count) common words")
        }

        let all = keyboardLayouts(all: true)
        print("keyboard layouts: \(all.count) installed")
        guard let en = all.first(where: { $0.id == "com.apple.keylayout.US" }) ?? all.first(where: { twoLetter($0.lang) == "en" }),
              let he = all.first(where: { $0.id == "com.apple.keylayout.Hebrew" }) ?? all.first(where: { twoLetter($0.lang) == "he" }) else {
            print("skip  English/Hebrew typing tests: both keyboard layouts must be installed")
            return fails
        }
        func keys(_ text: String, _ l: KeyLayout) -> [KeyStroke]? {
            var out: [KeyStroke] = []
            for ch in text {
                var found: KeyStroke?
                search: for shift in [false, true] {
                    for code in UInt16(0)..<UInt16(128) {
                        let k = KeyStroke(code: code, shift: shift, option: false, caps: false)
                        if char(k, l) == ch { found = k; break search }
                    }
                }
                guard let k = found else { return nil }
                out.append(k)
            }
            return out
        }
        func typedOn(_ text: String, _ from: KeyLayout, _ to: KeyLayout) -> String? {
            keys(text, from).flatMap { self.text($0, to) }
        }
        check(typedOn("akuo", en, he) == shalom, "keys a-k-u-o on the Hebrew layout give shalom")
        selectionSelfTest(en, he, check)
        // "Hello" typed on the Hebrew keyboard, Shift on the first key: caught whatever Shift gives there.
        if let hello = typedOn("Hello", en, he) {
            check(isWrongLanguage(hello, he.lang, "Hello", en.lang), "'Hello' typed on the Hebrew keyboard (\(hello)) is detected as English")
        } else {
            print("skip  'Hello' on the Hebrew keyboard: Shift+H types nothing on this Hebrew layout, so there is no such word to fix")
        }
        check(isWrongLanguage("akuo", en.lang, shalom, he.lang), "'akuo' is detected as Hebrew typed on English")
        check(isWrongLanguage(typedOn("i", en, he) ?? "", he.lang, "i", en.lang), "'i' typed on the Hebrew keyboard is caught")
        for w in ["hello", "api", "london", "json", "cmd"] {
            check(!isWrongLanguage(w, en.lang, typedOn(w, en, he), he.lang), "'\(w)' is left alone")
        }
        check(isWrongLanguage("vh", en.lang, typedOn("vh", en, he), he.lang), "'vh' is caught as the Hebrew greeting hei")
        for w in ["ah", "ms", "js", "mr", "vs", "pr", "ts", "as", "by", "uh", "pi", "tsk"] {
            check(!isWrongLanguage(typedOn(w, en, he) ?? "", he.lang, w, en.lang), "the Hebrew word or name on the keys '\(w)' is left alone")
        }
        for w in ["Di", "Jo", "Vi"] {
            check(!isWrongLanguage(w, en.lang, typedOn(w.lowercased(), en, he), he.lang), "the name '\(w)' is left alone")
        }
        check(isWrongLanguage("jo", en.lang, typedOn("jo", en, he), he.lang), "'jo' is caught as the Hebrew word for hot")
        check(fixStart(["as", "hello"].map { typedOn($0, en, he) ?? "" }, he.lang, ["as", "hello"], en.lang) == 0,
              "'as hello' typed on the Hebrew keyboard: 'as' is changed with hello")
        // Hebrew acronyms, given as typed on the English keyboard.
        func acronym(_ w: String) -> String? {
            guard var k = keys(w, en) else { return nil }
            for (i, c) in w.enumerated() where isQuote(c) { k[i].quote = c }
            return self.text(k, he)
        }
        let tzahal = "\u{05E6}\u{05D4}\"\u{05DC}"
        check(acronym("mv\"k") == tzahal, "keys m-v-quote-k on the Hebrew layout give the acronym Tzahal")
        for w in ["mv\"k", "s\"r", "g\"h", "trv\"c", ",b\"l", "MV\"K", "nbf\"kh,", "su\"ju,", "hu\"rho", "mv\"kh"] {
            check(isWrongLanguage(w, en.lang, acronym(w.lowercased()), he.lang), "'\(w)' is caught as a Hebrew acronym")
        }
        for w in ["said\"i", "hello\"", "hello\",", "dana\",", "dana\".", "mv\"kkk"] {
            check(!isWrongLanguage(w, en.lang, acronym(w), he.lang), "'\(w)' is not taken for a Hebrew acronym")
        }
        check(!isWrongLanguage(tzahal, he.lang, "mv\"k", en.lang), "an acronym typed on the Hebrew keyboard is left alone")
        // A Hebrew prefix glued to an English word, all typed on the Hebrew keyboard: only the English part changes.
        // Given the keys as on the English keyboard.
        func glued(_ k: String) -> String? {
            guard let ks = keys(k, en), let t = text(ks, he) else { return nil }
            return gluedMeant(ks, he, t, [en, he])?.0
        }
        let hei = "\u{05D4}", im = "\u{05D9}\u{05DD}"
        // Needs a Hebrew dictionary: by letter statistics alone, 'server' on the Hebrew keys could be Hebrew.
        if Spelling.check("he", shalom) == true {
            check(glued("vserver") == hei + "server", "'hserver' (the server) typed on the Hebrew keyboard: the prefix stays, 'server' is fixed")
            check(glued("serverho") == "server" + im, "'serverim' (servers): the ending stays, 'server' is fixed")
            check(glued("vserverho") == hei + "server" + im, "'hserverim' (the servers): prefix and ending stay")
        }
        if let h = keys("hello", en) {
            check(glued("akuo") == nil && gluedMeant(h, en, "hello", [en, he]) == nil,
                  "Hebrew words and English words are not split into a prefix, word and ending")
        }
        let split = LetterStats.tables["he"]!.samples.filter { w in keys(w, he).map { gluedMeant($0, he, w, [en, he]) != nil } ?? false }
        check(split.isEmpty, "common Hebrew words are left whole" + (split.isEmpty ? "" : ": split " + split.joined(separator: " ")))
        // Slang missing from the dictionary: once in My words, it's fixed when typed on the wrong keyboard.
        if let slang = typedOn("dfdfd", en, he) {
            let fixedBefore = isWrongLanguage("dfdfd", en.lang, slang, he.lang)
            myWords.insert(slang)
            check(!fixedBefore && isWrongLanguage("dfdfd", en.lang, slang, he.lang) && !isWrongLanguage(slang, he.lang, "dfdfd", en.lang),
                  "a made-up Hebrew word in My words is fixed when typed on the English keyboard")
            myWords.remove(slang)
        }
        func runCheck(_ text: String, _ expected: Int?, _ what: String) {
            let typed = text.split(separator: " ").map(String.init)
            check(fixStart(typed, en.lang, typed.map { typedOn($0, en, he) }, he.lang) == expected, what)
        }
        runCheck("do akuo", 0, "'do akuo': 'do' (gam) is changed together with shalom")
        runCheck("went to akuo", 2, "'went to akuo': 'to' stays English like 'went'")
        runCheck("akuo do", 0, "'akuo do': ambiguous 'do' after shalom is changed with it")
        runCheck("to do so", nil, "'to do so': all ambiguous, left alone")
        runCheck("hello world", nil, "'hello world' is left alone")
        runCheck("akuo tbh", 0, "'akuo tbh': 'tbh' (the Hebrew word for I) is changed with shalom")
        for (lang, meantOn, typedWith) in [("he", he, en), ("en", en, he)] {
            var found = 0, total = 0
            for w in LetterStats.tables[lang]!.samples {
                guard let t = typedOn(w, meantOn, typedWith) else { continue }
                total += 1
                if isWrongLanguage(t, typedWith.lang, w, meantOn.lang) {
                    found += 1
                } else {   // sample words, not the user's typing: shows why a word was missed
                    let a = twoLetter(typedWith.lang), b = twoLetter(meantOn.lang)
                    print("      missed \(w) typed as \(t): dictionary \(String(describing: Spelling.check(typedWith.lang, t))), " +
                          "real there \(String(describing: isWord(meantOn.lang, w))), here \(String(describing: isWord(typedWith.lang, t))), " +
                          "margins \(LetterStats.margin(b, w)) / \(LetterStats.margin(a, t))")
                }
            }
            check(found >= total * 7 / 10, "\(lang) words typed on the wrong layout detected: \(found)/\(total)")
        }
        return fails
    }
}

// macOS's spelling dictionaries (the ones TextEdit uses), one per language.
enum Spelling {
    static var languages: [String: String?] = [:]

    // The dictionary name for a language code ("he", "en-US"...), or nil when macOS has none.
    static func language(_ lang: String) -> String? {
        if let known = languages[lang] { return known }
        let available = NSSpellChecker.shared.availableLanguages
        let two = SmartSwitch.twoLetter(lang)
        var found = available.first { $0 == lang } ?? available.first { $0 == two } ??
            available.first { SmartSwitch.twoLetter($0) == two }
        // Some dictionaries accept anything (macOS's Hebrew one accepts gibberish): if it accepts a
        // nonsense word made of the language's letters, use the letter statistics instead.
        if let l = found, let alphabet = LetterStats.tables[two]?.alphabet, let first = alphabet.first, let last = alphabet.last {
            let nonsense = String(repeating: String(first), count: 4) + String(repeating: String(last), count: 3)
            let r = NSSpellChecker.shared.checkSpelling(of: nonsense, startingAt: 0, language: l, wrap: false,
                                                        inSpellDocumentWithTag: 0, wordCount: nil)
            if r.location == NSNotFound { found = nil }
        }
        languages[lang] = found
        return found
    }

    // True or false, or nil when there is no dictionary for the language.
    static func check(_ lang: String, _ word: String) -> Bool? {
        guard let l = language(lang) else { return nil }
        let r = NSSpellChecker.shared.checkSpelling(of: word, startingAt: 0, language: l, wrap: false,
                                                    inSpellDocumentWithTag: 0, wordCount: nil)
        return r.location == NSNotFound
    }

    // Whether the dictionary knows the word with other capitals ("api" -> "API").
    static func knownWithOtherCase(_ lang: String, _ word: String) -> Bool {
        guard let l = language(lang) else { return false }
        let guesses = NSSpellChecker.shared.guesses(forWordRange: NSRange(location: 0, length: (word as NSString).length),
                                                    in: word, language: l, inSpellDocumentWithTag: 0) ?? []
        return guesses.prefix(10).contains { $0.lowercased() == word.lowercased() }
    }
}

// Letter-pair statistics: how much a word looks like a language, for languages macOS has no dictionary
// for (and as a second opinion when it has). The tables are in LetterStatsData.swift.
enum LetterStats {
    static let foreign = 36   // cost of a character outside the language's alphabet

    struct Table { let alphabet: [Character]; let costs: [Int]; let threshold: Double; let samples: [String] }

    static let tables: [String: Table] = {
        var t: [String: Table] = [:]
        var i = 0
        while i + 4 < data.count {
            t[data[i]] = Table(alphabet: Array(data[i + 1]),
                               costs: data[i + 4].map { Int(String($0), radix: 36) ?? foreign },
                               threshold: Double(data[i + 2]) ?? 0,
                               samples: data[i + 3].split(separator: ",").map(String.init))
            i += 5
        }
        return t
    }()

    static func has(_ lang: String) -> Bool { tables[lang] != nil }

    // Average cost per letter pair (word start and end included) minus the language's threshold.
    // Negative: looks like a word of this language. Two-letter language code, e.g. "he".
    static func margin(_ lang: String, _ word: String) -> Double {
        guard let t = tables[lang] else { return 0 }
        let size = t.alphabet.count + 1
        let letters = Array(word.lowercased())
        var prev = 0, sum = 0
        for ch in letters {
            guard let index = t.alphabet.firstIndex(of: ch) else {
                sum += foreign
                prev = 0
                continue
            }
            sum += t.costs[prev * size + index + 1]
            prev = index + 1
        }
        sum += t.costs[prev * size]
        return Double(sum) / Double(letters.count + 1) - t.threshold
    }
}
