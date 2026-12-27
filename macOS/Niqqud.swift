import Cocoa
import Carbon
import ApplicationServices

// Niqqud chart: hold Option on a Hebrew keyboard and a chart shows every niqqud mark and its key. macOS itself types the
// marks (Option and the key, after the letter); this only shows them, and types a mark when it is clicked. Showing it needs
// no permission: a timer looks at whether Option is down. Typing a clicked mark needs the Accessibility permission.
// Arabic keyboards get the same chart for their vowel marks, and French ones for the characters that aren't printed on them.
final class NiqqudChart {
    // The languages with a chart, the settings that turn each on, and the tick boxes' text.
    static let charts = [
        (lang: "he", key: "niqqudChart", text: "Show the niqqud chart while Option is held on the Hebrew keyboard"),
        (lang: "ar", key: "chartArabic", text: "Show the vowel marks chart while Option is held on the Arabic keyboard"),
        (lang: "fr", key: "chartFrench", text: "Show the chart of É, œ, «… while Option is held on the French keyboard"),
    ]

    struct Mark { let char: Character, name: String, key: String }

    unowned let app: AppDelegate
    private(set) var on: Set<String> = []   // languages
    private var timer: Timer?
    private var hold = Hold()
    private var presses: UInt32 = 0        // key and mouse presses counted by macOS when Option went down
    private var front: pid_t?              // the app the chart was opened for
    private var panel: NSPanel?

    init(app: AppDelegate) { self.app = app }

    func load() {
        on = Set(Self.charts.filter { UserDefaults.standard.object(forKey: $0.key) as? Bool ?? true }.map { $0.lang })
        update()
    }

    func set(_ chart: Int, on value: Bool) {
        let c = Self.charts[chart]
        if value { on.insert(c.lang) } else { on.remove(c.lang) }
        UserDefaults.standard.set(value, forKey: c.key)
        app.log("chart for \(c.lang): \(value ? "on" : "off")")
        update()
    }

    private func update() {
        timer?.invalidate()
        timer = nil
        panel?.orderOut(nil)
        hold = Hold()
        guard !on.isEmpty else { return }
        let t = Timer(timeInterval: 0.1, repeats: true) { [weak self] _ in self?.tick() }
        t.tolerance = 0.02
        RunLoop.main.add(t, forMode: .common)
        timer = t
    }

    private func tick() {
        // The keys really held: a mark this app types after a click must not look like letting go of Option.
        let flags = CGEventSource.flagsState(.hidSystemState)
        let down = !app.paused && flags.contains(.maskAlternate) && !flags.contains(.maskCommand) && !flags.contains(.maskControl)
        let visible = panel?.isVisible == true
        if !down && !visible && !hold.held { return }
        let count = Self.pressCount()
        if !hold.held { presses = count }
        let open = hold.tick(down, otherKey: count != presses, now: ProcessInfo.processInfo.systemUptime)
        if visible, !open || NSWorkspace.shared.frontmostApplication?.processIdentifier != front {
            hold.close()
            panel?.orderOut(nil)
        } else if open, !visible, !show() {
            hold.close()   // a keyboard without a chart: don't look again until Option is released
        }
    }

    private static func pressCount() -> UInt32 {
        let types: [CGEventType] = [.keyDown, .leftMouseDown, .rightMouseDown]
        return types.reduce(0) { $0 &+ CGEventSource.counterForEventType(.hidSystemState, eventType: $1) }
    }

    private func show() -> Bool {
        let id = InputSources.currentID()
        guard let layout = SmartSwitch.keyboardLayouts().first(where: { $0.id == id }), on.contains(Self.chartLang(layout)), case let marks = Self.marks(layout), !marks.isEmpty, let primary = NSScreen.screens.first else { return false }
        let running = NSWorkspace.shared.frontmostApplication
        front = running?.processIdentifier
        let window = running.flatMap { CapsBadge.windowRect($0.processIdentifier) }
        let size = ChartView.size(marks.count)
        // Accessibility and window positions count down from the top of the main screen; Cocoa counts up from its bottom.
        var anchor: CGRect
        if let caret = CapsBadge.place(caret: CapsBadge.caretRect(), window: window) {
            anchor = caret
        } else if let w = window {   // no text cursor known: near the bottom of the window, above a chat app's message box
            anchor = CGRect(x: w.midX, y: w.maxY - size.height - 120, width: 0, height: 0)
        } else {
            return false
        }
        anchor.origin.y = primary.frame.height - anchor.maxY
        let screen = NSScreen.screens.first { $0.frame.contains(anchor.origin) } ?? primary
        let p = panel ?? Self.makePanel()
        panel = p
        p.contentView = ChartView(marks, rightToLeft: Self.chartLang(layout) != "fr") { [weak self] in self?.typeMark($0) }
        p.setFrame(NSRect(origin: Self.origin(caret: anchor, size: size, screen: screen.visibleFrame), size: size), display: true)
        p.orderFrontRegardless()
        return true
    }

    private func typeMark(_ mark: Character) {
        guard AXIsProcessTrustedWithOptions(["AXTrustedCheckOptionPrompt": !app.askedForAccess] as CFDictionary) else {
            app.askedForAccess = true   // macOS shows its own request, once
            app.log("niqqud chart: a clicked mark needs the Accessibility permission (System Settings > Privacy & Security > Accessibility)")
            return
        }
        app.log("chart: mark clicked, typed into \(NSWorkspace.shared.frontmostApplication?.bundleIdentifier ?? "?")")
        SmartSwitch.retype(erase: 0, text: String(mark))
        app.smart.markTyped(inWord: !mark.isPunctuation)   // a word may start after «
    }

    // A panel over everything, on every Space, that takes clicks but never the focus.
    private static func makePanel() -> NSPanel {
        let panel = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 100, height: 100),
                            styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: true)
        panel.hasShadow = true
        panel.hidesOnDeactivate = false
        panel.level = .statusBar
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .ignoresCycle, .stationary]
        return panel
    }

    // Under the text cursor, or above it when there is no room below. Cocoa coordinates (up from the bottom).
    static func origin(caret: CGRect, size: CGSize, screen: CGRect) -> CGPoint {
        var y = caret.minY - 6 - size.height
        if y < screen.minY { y = caret.maxY + 6 }
        return CGPoint(x: max(screen.minX, min(caret.minX - size.width / 2, screen.maxX - size.width)),
                       y: min(y, screen.maxY - size.height))
    }

    // MARK: The marks

    static func isHebrew(_ layout: KeyLayout) -> Bool { ["he", "iw"].contains(SmartSwitch.twoLetter(layout.lang)) }

    // Hebrew niqqud and cantillation marks (not the maqaf and other punctuation between them).
    static func isNiqqud(_ c: Unicode.Scalar) -> Bool {
        (0x0591...0x05C7).contains(c.value) && c.properties.generalCategory == .nonspacingMark
    }

    static func isNiqqud(_ c: Character) -> Bool {
        c.unicodeScalars.count == 1 && isNiqqud(c.unicodeScalars.first!)
    }

    static func withoutNiqqud(_ text: String) -> String {
        var out = String.UnicodeScalarView()
        for c in text.unicodeScalars where !isNiqqud(c) { out.append(c) }
        return String(out)
    }

    // In the chart's order, the same as on Windows. The keys don't follow the names, as they do there.
    static let names: [(Character, String)] = [
        ("\u{05B8}", "קמץ"), ("\u{05B7}", "פתח"), ("\u{05B5}", "צירי"), ("\u{05B6}", "סגול"), ("\u{05B4}", "חיריק"), ("\u{05B9}", "חולם"),
        ("\u{05BB}", "קובוץ"), ("\u{05B0}", "שווא"), ("\u{05BC}", "דגש"), 
        ("\u{05E9}\u{05C1}", "אות שלמה"), ("\u{05E9}\u{05C2}", "אות שלמה"),   // the Mac types these with the letter, not the dot alone
        ("\u{05B2}", "חטף פתח"), ("\u{05B1}", "חטף סגול"), ("\u{05B3}", "חטף קמץ"), ("\u{05BA}", "חולם חסר"), ("\u{05C7}", "קמץ קטן"),
        ("\u{05BD}", "מתג"), ("\u{05BF}", "רפה"),
    ]

    // What is printed on the keys that don't type a Hebrew letter.
    static let caps: [Int: String] = [
        kVK_ANSI_Q: "Q", kVK_ANSI_W: "W", kVK_ANSI_LeftBracket: "[", kVK_ANSI_RightBracket: "]", kVK_ANSI_Backslash: "\\",
        kVK_ANSI_Semicolon: ";", kVK_ANSI_Quote: "'", kVK_ANSI_Comma: ",", kVK_ANSI_Period: ".", kVK_ANSI_Slash: "/",
        kVK_ANSI_Minus: "-", kVK_ANSI_Equal: "=", kVK_ANSI_Grave: "`",
    ]

    static let arabicNames: [(Character, String)] = [
        ("\u{064E}", "فتحة"), ("\u{064F}", "ضمة"), ("\u{0650}", "كسرة"), ("\u{0652}", "سكون"), ("\u{064B}", "تنوين فتح"), ("\u{064C}", "تنوين ضم"),
        ("\u{064D}", "تنوين كسر"), ("\u{0651}", "شدة"), ("\u{0670}", "ألف خنجرية"), ("\u{0653}", "مدة"),
    ]

    static let frenchNames: [(Character, String)] = [
        ("É", "E aigu"), ("È", "E grave"), ("À", "A grave"), ("Ç", "C cédille"), ("Ù", "U grave"), ("œ", "e dans l’o"), ("Œ", "e dans l’o"),
        ("æ", "e dans l’a"), ("Æ", "e dans l’a"), ("«", "ouvrant"), ("»", "fermant"),
    ]

    // The chart of a keyboard; empty if it needs none.
    static func marks(_ layout: KeyLayout) -> [Mark] {
        if isHebrew(layout) { return hebrewMarks(layout) }
        switch SmartSwitch.twoLetter(layout.lang) {
        case "ar": return arabicNames.compactMap { n -> Mark? in keyOf(n.0, layout).map { Mark(char: n.0, name: n.1, key: $0) } }
        case "fr":
            return frenchNames.compactMap { n -> Mark? in
                let key = keyOf(n.0, layout) ?? ""   // no key at all (É on the Swiss keyboard): only a click types it
                return key.hasPrefix("⇧") ? nil : Mark(char: n.0, name: n.1, key: key)   // with Shift alone: an ordinary capital
            }
        default: return []
        }
    }

    // How a keyboard types a character, as in menus: "⌥⇧" and the key under it.
    private static func keyOf(_ char: Character, _ layout: KeyLayout) -> String? {
        for (symbols, shift, option, caps) in [("⇧", true, false, false), ("⌥", false, true, false), ("⌥⇧", true, true, false), ("⇪", false, false, true)] {
            for code in UInt16(0)...UInt16(50)
            where SmartSwitch.char(KeyStroke(code: code, shift: shift, option: option, caps: caps), layout) == char {
                let plain = SmartSwitch.char(KeyStroke(code: code, shift: false, option: false, caps: false), layout).map { String($0) } ?? "?"
                return symbols + "\n" + (plain.utf8.count == 1 ? plain.uppercased() : plain)
            }
        }
        return nil
    }

    static func chartLang(_ layout: KeyLayout) -> String { isHebrew(layout) ? "he" : SmartSwitch.twoLetter(layout.lang) }

    // The marks a Hebrew keyboard types with Option, and with Shift+Option.
    private static func hebrewMarks(_ layout: KeyLayout) -> [Mark] {
        var keys: [Character: String] = [:]
        for shift in [false, true] {
            // The number keys (18 to 29) first: some marks are on a letter key as well.
            for code in Array(UInt16(18)...UInt16(29)) + Array(UInt16(0)...UInt16(50)) {
                guard let c = SmartSwitch.char(KeyStroke(code: code, shift: shift, option: true, caps: false), layout),
                      names.contains(where: { $0.0 == c }), keys[c] == nil else { continue }
                let plain = SmartSwitch.char(KeyStroke(code: code, shift: false, option: false, caps: false), layout)
                var label = plain.map { String($0) } ?? "?"
                if !("\u{05D0}"..."\u{05EA}").contains(label), let cap = caps[Int(code)] { label = cap }
                keys[c] = (shift ? "Shift\n" : "") + label
            }
        }
        let found = names.compactMap { n -> Mark? in keys[n.0].map { Mark(char: n.0, name: n.1, key: $0) } }
        return found.count < 5 ? [] : found   // too few to be worth a chart
    }

    // MARK: When it opens

    // Decides from the state of Option whether the chart is open.
    struct Hold {
        private(set) var held = false
        private var open = false, spoiled = false
        private var since: TimeInterval = 0

        // Closed until Option is released.
        mutating func close() {
            open = false
            spoiled = true
        }

        mutating func tick(_ down: Bool, otherKey: Bool, now: TimeInterval) -> Bool {
            guard down else {
                self = Hold()
                return false
            }
            if !held {
                held = true
                since = now
            }
            if !open && otherKey { spoiled = true }   // already typing a mark (or another shortcut): no chart needed
            if !spoiled && now - since >= 0.5 { open = true }
            return open
        }
    }

    // MARK: The chart

    final class ChartView: NSView {
        static let cell = CGSize(width: 84, height: 74), gap: CGFloat = 8
        let marks: [Mark]
        let rightToLeft: Bool
        let picked: (Character) -> Void

        init(_ marks: [Mark], rightToLeft: Bool, _ picked: @escaping (Character) -> Void) {
            self.marks = marks
            self.rightToLeft = rightToLeft
            self.picked = picked
            super.init(frame: NSRect(origin: .zero, size: Self.size(marks.count)))
        }

        required init?(coder: NSCoder) { fatalError("not used") }

        static func columns(_ count: Int) -> Int { count <= 8 ? 4 : 6 }

        static func size(_ count: Int) -> CGSize {
            let columns = Self.columns(count)
            let rows = (count + columns - 1) / columns
            return CGSize(width: CGFloat(columns) * cell.width + 2 * gap, height: CGFloat(rows) * cell.height + 2 * gap)
        }

        func rect(_ i: Int) -> CGRect {
            let columns = Self.columns(marks.count), cell = Self.cell
            let column = rightToLeft ? columns - 1 - i % columns : i % columns
            return CGRect(x: Self.gap + CGFloat(column) * cell.width, y: Self.gap + CGFloat(i / columns) * cell.height,
                          width: cell.width, height: cell.height)
        }

        override var isFlipped: Bool { true }
        override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

        override func mouseDown(with event: NSEvent) {
            let at = convert(event.locationInWindow, from: nil)
            if let i = marks.indices.first(where: { rect($0).contains(at) }) { picked(marks[i].char) }
        }

        override func draw(_ dirtyRect: NSRect) {
            NSColor.windowBackgroundColor.setFill()
            bounds.fill()
            NSColor.separatorColor.setStroke()
            NSBezierPath(rect: bounds.insetBy(dx: 0.5, dy: 0.5)).stroke()
            func put(_ s: String, _ font: NSFont, _ color: NSColor, _ r: CGRect) {
                let style = NSMutableParagraphStyle()
                style.alignment = .center
                let text = NSAttributedString(string: s, attributes: [.font: font, .foregroundColor: color, .paragraphStyle: style])
                let h = text.size().height
                text.draw(in: CGRect(x: r.minX, y: r.midY - h / 2, width: r.width, height: h))
            }
            for (i, m) in marks.enumerated() {
                let c = rect(i)
                let arabic = m.char.unicodeScalars.first!.properties.generalCategory == .nonspacingMark && !NiqqudChart.isNiqqud(m.char)
                let letter = arabic ? "ب" : !NiqqudChart.isNiqqud(m.char) ? "" : m.char == "\u{05BA}" ? "ו" : "ב"
                put(letter + String(m.char), .systemFont(ofSize: 26), .labelColor, CGRect(x: c.midX, y: c.minY, width: c.width / 2, height: 48))
                put(m.key, .boldSystemFont(ofSize: 13), .systemBlue, CGRect(x: c.minX, y: c.minY, width: c.width / 2, height: 48))
                put(m.name, .systemFont(ofSize: 11), .secondaryLabelColor, CGRect(x: c.minX, y: c.minY + 48, width: c.width, height: 18))
            }
        }
    }

    // MARK: Self-test

    static func selfTest() -> Int32 {
        var fails: Int32 = 0
        func check(_ ok: Bool, _ what: String) {
            print((ok ? "ok    " : "FAIL  ") + what)
            if !ok { fails += 1 }
        }
        var h = Hold()
        func t(_ down: Bool, _ other: Bool, _ now: TimeInterval) -> Bool { h.tick(down, otherKey: other, now: now) }
        let opens = [t(true, false, 0), t(true, false, 0.4), t(true, false, 0.5), t(true, true, 0.6), t(false, false, 0.7)]
        check(opens == [false, false, true, true, false],
              "niqqud chart: opens after half a second of Option, stays while marks are typed, closes on release")
        let quick = [t(true, false, 1), t(true, true, 1.2), t(true, false, 2), t(false, false, 2.1), t(true, false, 2.2), t(true, false, 2.7)]
        check(quick == [false, false, false, false, false, true], "niqqud chart: a key pressed quickly keeps it closed until Option is released")
        h.close()
        check(!t(true, false, 3.5), "niqqud chart: once closed, it stays closed until Option is released")
        let screen = CGRect(x: 0, y: 0, width: 1000, height: 800), size = CGSize(width: 300, height: 200)
        check(origin(caret: CGRect(x: 500, y: 600, width: 1, height: 20), size: size, screen: screen) == CGPoint(x: 350, y: 394)
              && origin(caret: CGRect(x: 990, y: 100, width: 1, height: 20), size: size, screen: screen) == CGPoint(x: 700, y: 126),
              "niqqud chart: under the text cursor, or above it at the bottom of the screen")
        check(withoutNiqqud("\u{05E9}\u{05C1}\u{05B8}\u{05DC}\u{05D5}\u{05B9}\u{05DD}\u{05BE}") == "\u{05E9}\u{05DC}\u{05D5}\u{05DD}\u{05BE}",
              "niqqud: the marks are told from the letters and the maqaf")
        for layout in SmartSwitch.keyboardLayouts(all: true) where isHebrew(layout) {
            let found = marks(layout)
            check(found.isEmpty || found.contains { $0.char == "\u{05B7}" && $0.key.hasSuffix("6") },
                  "niqqud chart: \(found.count) marks read from the keyboard, patah on 6")
            print("      niqqud on \(layout.id): " + found.map { "\($0.name)=\($0.key.replacingOccurrences(of: "\n", with: "+"))" }.joined(separator: ", "))
        }
        for layout in SmartSwitch.keyboardLayouts(all: true) {
            let lang = SmartSwitch.twoLetter(layout.lang)
            guard lang == "ar" || lang == "fr" else { continue }
            let found = marks(layout)
            check(lang == "ar" ? found.count >= 8 && !found.contains { $0.key.isEmpty } : found.contains { $0.char == "œ" && !$0.key.isEmpty },
                  "chart of \(layout.id): " + found.map { "\($0.char.unicodeScalars.map { String($0.value, radix: 16) }.joined())=\($0.key.replacingOccurrences(of: "\n", with: ""))" }.joined(separator: " "))
        }
        return fails
    }
}

extension AppDelegate {
    @objc func chartBoxClicked(_ sender: NSButton) { niqqud.set(sender.tag, on: sender.state == .on) }
}
