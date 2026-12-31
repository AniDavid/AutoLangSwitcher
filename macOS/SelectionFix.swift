import Cocoa
import Carbon

// The fix key with text selected (and nothing just typed): the selection is changed to the other keyboard
// language, as if its keys had been typed there. The text is read with Command-C and put back with Command-V; the
// clipboard's own content is restored afterwards. Nothing selected: the key goes on to the app as usual.
// The same conversion is the "Fix Keyboard Language" item of the Services menu (right-click on selected text).
extension SmartSwitch {
    // `key`: the fix key that was pressed, which goes on to the app when nothing is selected; nil from the menu.
    func fixSelection(pid: pid_t, key: (code: UInt16, flags: CGEventFlags)?) {
        func passOn() { if let k = key { Self.post(k.code, k.flags) } }
        guard NSWorkspace.shared.frontmostApplication?.processIdentifier == pid, !IsSecureEventInputEnabled() else {
            passOn()
            return
        }
        let how = key == nil ? "menu" : "\(fixKeyName) pressed"
        copySelection { text, saved, restore in
            let current = self.layouts.first { $0.id == InputSources.currentID() }
            guard let t = text, !t.isEmpty, NSWorkspace.shared.frontmostApplication?.processIdentifier == pid,
                  let result = Self.convertSelection(t, self.layouts, current: current) else {
                restore()
                if text?.isEmpty ?? true { passOn() }   // nothing selected
                else { self.app.log("smart switch \(self.app.currentApp ?? "?"): \(how), nothing in the selected text to change") }
                return
            }
            self.pasteFix(pid, t, result.text, saved, remember: true)
            InputSources.select(result.to.id)   // carry on typing in the language the text is in now
            self.app.log("smart switch \(self.app.currentApp ?? "?"): \(how), selected text (\(t.count) characters) " +
                         "changed to \(InputSources.name(result.to.id))")
        }
    }

    // pasteOver, for a change that Undo Fix in the menu can take back. `remember`: also later, with the word selected.
    func pasteFix(_ pid: pid_t, _ text: String, _ changed: String, _ saved: [NSPasteboardItem], remember: Bool) {
        pasteOver(changed, saved)
        // Undone by erasing: not over line breaks, where apps differ, and only while the typing is followed.
        let made = LastFix(pid: pid, back: text, text: changed, backSource: InputSources.currentID() ?? "")
        let simple = text.count <= LastFix.most && !text.contains(where: { $0.isNewline || $0 == "\t" })
        if simple && remember { rememberFix(made) }
        lastFix = simple && tap != nil ? made : nil
    }

    // Puts `text` in the place of the selection with Command-V, then `saved` back on the clipboard.
    func pasteOver(_ text: String, _ saved: [NSPasteboardItem]) {
        let board = NSPasteboard.general
        board.clearContents()
        board.setString(text, forType: .string)
        let ours = board.changeCount
        Self.post(commandKey("v", kVK_ANSI_V), .maskCommand)
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.5) {   // after the app has pasted
            if board.changeCount == ours { Self.restoreClipboard(board, saved) }   // else something newer was copied
        }
    }

    // Reads the selected text with Command-C: nil when nothing is selected. `then` also gets the clipboard as it was, and
    // a function that puts it back.
    func copySelection(_ then: @escaping (String?, [NSPasteboardItem], @escaping () -> Void) -> Void) {
        let board = NSPasteboard.general
        guard let saved = Self.saveClipboard(board) else {
            app.log("smart switch \(app.currentApp ?? "?"): the clipboard could not be read, selected text left alone")
            return
        }
        let count = board.changeCount
        Self.post(commandKey("c", kVK_ANSI_C), .maskCommand)
        let start = Date()
        func poll() {
            let text = board.changeCount != count ? board.string(forType: .string) : nil
            if text == nil && Date().timeIntervalSince(start) < 0.5 {   // the app hasn't copied yet
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.03) { poll() }
                return
            }
            then(text, saved) { if board.changeCount != count { Self.restoreClipboard(board, saved) } }
        }
        poll()
    }

    // The key that means this letter with Command: where the current layout has it (Dvorak's C is QWERTY's I). Layouts
    // without Latin letters, and "Dvorak - QWERTY Command", use the QWERTY place.
    func commandKey(_ letter: Character, _ qwerty: Int) -> UInt16 {
        guard let current = layouts.first(where: { $0.id == InputSources.currentID() }), !current.id.uppercased().contains("QWERTYCMD"),
              let key = Self.keyMap(current)[letter], !key.shift, !key.option else { return UInt16(qwerty) }
        return key.code
    }

    // One key press with these modifiers, tagged so the event tap lets it through.
    static func post(_ code: UInt16, _ flags: CGEventFlags) {
        let src = CGEventSource(stateID: .privateState)
        src?.userData = marker
        for down in [true, false] {
            guard let e = CGEvent(keyboardEventSource: src, virtualKey: CGKeyCode(code), keyDown: down) else { continue }
            e.flags = flags
            e.post(tap: .cghidEventTap)
        }
    }

    // A copy of every item and type on the clipboard (text, pictures, files...). Nil if it can't be read.
    static func saveClipboard(_ board: NSPasteboard) -> [NSPasteboardItem]? {
        guard let items = board.pasteboardItems else { return nil }
        var copies: [NSPasteboardItem] = []
        for item in items {
            let copy = NSPasteboardItem()
            for type in item.types {
                if let data = item.data(forType: type) { copy.setData(data, forType: type) }
            }
            copies.append(copy)
        }
        return copies
    }

    static func restoreClipboard(_ board: NSPasteboard, _ items: [NSPasteboardItem]) {
        board.clearContents()
        if !items.isEmpty { board.writeObjects(items) }
    }

    // Every character a layout types, with the key that types it (fewest modifiers first).
    static func keyMap(_ layout: KeyLayout) -> [Character: KeyStroke] {
        var map: [Character: KeyStroke] = [:]
        for (shift, option) in [(false, false), (true, false), (false, true), (true, true)] {
            for code in UInt16(0)..<UInt16(128) {
                let k = KeyStroke(code: code, shift: shift, option: option, caps: false)
                if let c = char(k, layout), map[c] == nil { map[c] = k }
            }
        }
        return map
    }

    // The text as it comes out when its keys are typed on another layout: from the layout that types most of its
    // letters (the current one on a tie), to the one giving the most real words. Nil if nothing changes.
    static func convertSelection(_ text: String, _ layouts: [KeyLayout], current: KeyLayout?) -> (text: String, to: KeyLayout)? {
        let maps = layouts.map { keyMap($0) }
        let bare = NiqqudChart.withoutNiqqud(text)   // a letter with its marks is one character, which no key types
        var from: Int?
        var most = 0
        for (i, l) in layouts.enumerated() {
            let n = bare.prefix(1000).filter { $0.isLetter && maps[i][$0] != nil }.count
            if n > most || (n == most && n > 0 && l.id == current?.id) {
                most = n
                from = i
            }
        }
        guard let f = from else { return nil }
        var best: (text: String, to: KeyLayout, words: Int)?
        for l in layouts where twoLetter(l.lang) != twoLetter(layouts[f].lang) {
            var out = ""
            for ch in NiqqudChart.isHebrew(layouts[f]) ? bare : text {
                if ch.isWhitespace { out.append(ch); continue }   // line breaks and tabs stay
                if let k = maps[f][ch], let c = char(k, l) { out.append(c) } else { out.append(ch) }
            }
            var words = 0
            for w in out.split(whereSeparator: { $0.isWhitespace }).prefix(50) {   // the first words tell the language; a long text would take seconds
                if isWord(l.lang, w.trimmingCharacters(in: CharacterSet(charactersIn: wordEnders))) == true { words += 1 }
            }
            if best == nil || words > best!.words { best = (out, l, words) }
        }
        guard let b = best, b.text != text else { return nil }
        return (b.text, b.to)
    }

    static func selectionSelfTest(_ en: KeyLayout, _ he: KeyLayout, _ check: (Bool, String) -> Void) {
        let shalom = "\u{05E9}\u{05DC}\u{05D5}\u{05DD}"
        let both = [en, he]
        let s = convertSelection("akuo", both, current: en)
        check(s?.text == shalom && s?.to.id == he.id, "selected 'akuo' becomes shalom")
        let meant = convertSelection("hello world", both, current: en)?.text ?? ""
        check(convertSelection(meant, both, current: he)?.text == "hello world",
              "selected English typed on the Hebrew keyboard becomes English again")
        check(convertSelection("akuo\n\takuo", both, current: he)?.text == shalom + "\n\t" + shalom,
              "line breaks and tabs are kept, and the layout is found from the letters")
        check(convertSelection("\u{05D9}\u{05E7}\u{05B8}\u{05DA}\u{05BC}\u{05DA}\u{05DD}", both, current: he)?.text == "hello",
              "niqqud marks are dropped when the selection becomes English")
        check(convertSelection("123 !?", both, current: en) == nil, "a selection without letters is left alone")
    }
}

// The Services menu item (Info.plist NSServices, see build.sh): macOS hands over the selected text and puts the
// answer in its place. Works without Smart Keyboard Auto Switch and without the Accessibility permission.
extension AppDelegate {
    @objc func fixKeyboardLanguage(_ pboard: NSPasteboard, userData: String?, error: AutoreleasingUnsafeMutablePointer<NSString?>) {
        let layouts = SmartSwitch.keyboardLayouts()
        let current = layouts.first { $0.id == InputSources.currentID() }
        guard let text = pboard.string(forType: .string),
              let result = SmartSwitch.convertSelection(text, layouts, current: current) else { return }
        pboard.clearContents()
        pboard.setString(result.text, forType: .string)
        _ = InputSources.select(result.to.id)
        log("Services menu: selected text (\(text.count) characters) changed to \(InputSources.name(result.to.id))")
    }
}
