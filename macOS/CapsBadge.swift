import Cocoa
import ApplicationServices

// Caps Lock badge: while Caps Lock is on, a small orange "A" sits under the text cursor (or, bigger, at the bottom
// middle of the front window when the app doesn't say where its text cursor is). Turned on or off on the General tab.
// Finding the text cursor needs the Accessibility permission; without it the badge goes to the window.
extension AppDelegate {
    static let capsBadgeKey = "capsBadge"

    @objc func capsBadgeBoxClicked(_ sender: NSButton) {
        capsBadgeOn = sender.state == .on
        UserDefaults.standard.set(capsBadgeOn, forKey: Self.capsBadgeKey)
        log("Caps Lock badge: \(capsBadgeOn ? "on" : "off")")
        updateCapsBadge()
    }

    // Called when Caps Lock or the setting changes.
    func updateCapsBadge() {
        if capsOn && capsBadgeOn {
            if capsBadgeTimer == nil {   // follows the text cursor while it moves
                capsBadgeTimer = Timer.scheduledTimer(timeInterval: 0.1, target: self, selector: #selector(moveCapsBadge),
                                                      userInfo: nil, repeats: true)
            }
            moveCapsBadge()
        } else {
            capsBadgeTimer?.invalidate()
            capsBadgeTimer = nil
            capsBadge?.orderOut(nil)
        }
    }

    @objc func moveCapsBadge() {
        let front = NSWorkspace.shared.frontmostApplication
        let window = front.flatMap { CapsBadge.windowRect($0.processIdentifier) }
        let caret = CapsBadge.place(caret: CapsBadge.caretRect(), window: window)
        let side: CGFloat = caret == nil ? 48 : 24
        let panel = capsBadge ?? CapsBadge.makePanel()
        capsBadge = panel
        guard let at = CapsBadge.origin(caret: caret, window: window, side: side), let primary = NSScreen.screens.first else {
            panel.orderOut(nil)
            return
        }
        let seen = (front?.localizedName ?? "?") + ": " + (caret != nil ? "text cursor (accessibility)"
            : "no text cursor found, big badge at the bottom of the window")
        if seen != capsBadgeSeen { capsBadgeSeen = seen; log("caps badge " + seen) }
        // Accessibility and window positions count down from the top of the main screen; Cocoa counts up from its bottom.
        var frame = NSRect(x: at.x, y: primary.frame.height - at.y - side, width: side, height: side)
        let screen = NSScreen.screens.first { $0.frame.contains(frame.origin) } ?? primary
        let area = screen.visibleFrame
        frame.origin.x = max(area.minX, min(frame.origin.x, area.maxX - side))
        frame.origin.y = max(area.minY, min(frame.origin.y, area.maxY - side))
        if panel.frame != frame { panel.setFrame(frame, display: true) }
        if !panel.isVisible { panel.orderFrontRegardless() }
    }
}

enum CapsBadge {
    // A see-through panel over everything, on every Space, that never takes the focus or a click.
    static func makePanel() -> NSPanel {
        let panel = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 24, height: 24),
                            styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: true)
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = false
        panel.ignoresMouseEvents = true
        panel.level = .statusBar
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .ignoresCycle, .stationary]
        panel.contentView = BadgeView()
        return panel
    }

    final class BadgeView: NSView {
        override func draw(_ dirtyRect: NSRect) {
            let orange = NSColor.systemOrange   // the menu bar icon's Caps Lock orange
            let w = max(2, bounds.width / 12)
            let path = NSBezierPath(roundedRect: bounds.insetBy(dx: w / 2, dy: w / 2),
                                    xRadius: bounds.width / 6, yRadius: bounds.width / 6)
            path.lineWidth = w
            orange.setStroke()
            path.stroke()
            let letter = NSAttributedString(string: "A", attributes: [.font: NSFont.boldSystemFont(ofSize: bounds.height * 0.6),
                                                                      .foregroundColor: orange])
            let size = letter.size()
            letter.draw(at: NSPoint(x: (bounds.width - size.width) / 2, y: (bounds.height - size.height) / 2))
        }
    }

    // The text cursor of the focused text, from the Accessibility permission. Top-left screen coordinates.
    static func caretRect() -> CGRect? {
        guard AXIsProcessTrusted() else { return nil }
        let system = AXUIElementCreateSystemWide()
        AXUIElementSetMessagingTimeout(system, 0.1)   // a busy app must not stall the badge
        defer { AXUIElementSetMessagingTimeout(system, 1) }   // this one is for the whole app: back to the usual (see launch)
        guard let f = Browsers.attribute(system, kAXFocusedUIElementAttribute as String),
              CFGetTypeID(f) == AXUIElementGetTypeID() else { return nil }
        let focus = f as! AXUIElement
        guard let range = Browsers.attribute(focus, kAXSelectedTextRangeAttribute as String) else { return nil }
        var value: AnyObject?
        guard AXUIElementCopyParameterizedAttributeValue(focus, kAXBoundsForRangeParameterizedAttribute as CFString,
                                                         range, &value) == .success,
              let v = value, CFGetTypeID(v) == AXValueGetTypeID() else { return nil }
        var rect = CGRect.zero
        guard AXValueGetValue(v as! AXValue, .cgRect, &rect) else { return nil }
        return rect
    }

    // The front window of an app, from the window list (needs no permission). Top-left screen coordinates.
    static func windowRect(_ pid: pid_t) -> CGRect? {
        guard let list = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID)
                as? [[String: Any]] else { return nil }
        for w in list where (w[kCGWindowOwnerPID as String] as? pid_t) == pid && (w[kCGWindowLayer as String] as? Int) == 0 {
            if let b = w[kCGWindowBounds as String] as? NSDictionary,
               let r = CGRect(dictionaryRepresentation: b as CFDictionary), r.width > 50, r.height > 50 { return r }
        }
        return nil
    }

    // The caret if it can be believed: some apps answer with an empty or made-up spot.
    static func place(caret: CGRect?, window: CGRect?) -> CGRect? {
        guard let c = caret, c.height > 0, c.origin != .zero else { return nil }
        if let w = window, !w.insetBy(dx: -8, dy: -8).contains(CGPoint(x: c.minX, y: c.midY)) { return nil }
        return c
    }

    // Where the badge's top-left corner goes: just under the text cursor, or else at the bottom middle of the window,
    // a little above the bottom edge where chat apps have their message box.
    static func origin(caret: CGRect?, window: CGRect?, side: CGFloat) -> CGPoint? {
        if let c = caret { return CGPoint(x: c.minX, y: c.maxY + 2) }
        if let w = window { return CGPoint(x: w.midX - side / 2, y: w.maxY - side * 3) }
        return nil
    }

    static func selfTest() -> Int32 {
        var fails: Int32 = 0
        func check(_ ok: Bool, _ what: String) {
            print((ok ? "ok    " : "FAIL  ") + what)
            if !ok { fails += 1 }
        }
        let window = CGRect(x: 100, y: 100, width: 800, height: 600)
        let caret = CGRect(x: 300, y: 200, width: 1, height: 18)
        check(place(caret: caret, window: window) == caret, "caps badge: a caret inside the window is used")
        check(place(caret: CGRect(x: 0, y: 0, width: 0, height: 0), window: window) == nil
              && place(caret: CGRect(x: 2000, y: 200, width: 1, height: 18), window: window) == nil,
              "caps badge: an empty caret, or one outside the window, is not")
        check(origin(caret: caret, window: window, side: 24) == CGPoint(x: 300, y: 220), "caps badge: just under the text cursor")
        check(origin(caret: nil, window: window, side: 48) == CGPoint(x: 476, y: 556), "caps badge: no caret, bottom middle of the window")
        check(origin(caret: nil, window: nil, side: 48) == nil, "caps badge: no caret and no window, hidden")
        return fails
    }
}
