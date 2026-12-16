// In a web browser the input source is remembered per website (gmail.com, github.com) instead of for the whole browser,
// like Browsers.cs on Windows. The site is read from the browser's address field with the Accessibility API (the same
// permission Smart switch uses). Websites are kept in the same lists as apps, as "site:" + the host name.

import Cocoa

enum Browsers {
    static let ids: Set<String> = ["com.apple.Safari", "com.google.Chrome", "com.microsoft.edgemac", "org.mozilla.firefox",
                                   "com.brave.Browser", "com.operasoftware.Opera", "com.vivaldi.Vivaldi"]
    static let prefix = "site:"

    static func isSite(_ key: String) -> Bool { key.hasPrefix(prefix) }
    static func host(ofKey key: String) -> String { isSite(key) ? String(key.dropFirst(prefix.count)) : key }

    // "mail.google.com/mail/u/0" -> "mail.google.com", "https://www.github.com/x" -> "github.com". Nil for anything
    // that isn't a web address: the new tab page, browser pages (chrome://settings), a search being typed, localhost.
    static func hostOf(_ text: String) -> String? {
        var t = text.trimmingCharacters(in: .whitespaces)
        if t.isEmpty || t.contains(" ") { return nil }
        if !t.contains("://") { t = "http://" + t }
        guard let url = URL(string: t), let scheme = url.scheme?.lowercased(), scheme == "http" || scheme == "https",
              var host = url.host?.lowercased() else { return nil }
        if host.hasPrefix("www.") { host = String(host.dropFirst(4)) }
        return host.contains(".") ? host : nil
    }

    // Private windows: Edge "InPrivate", Chrome "Incognito", Firefox "Private Browsing", Brave "(Private)". English names
    // only. The title holds the page's title too, so there only the browser's own ending counts.
    static func isPrivateTitle(_ title: String) -> Bool {
        title.contains("[InPrivate]") || title.hasSuffix("(Incognito)") || title.hasSuffix("(Private)") || title.hasSuffix("Private Browsing")
    }

    // A button or label in the browser's toolbar (not the page), like Chrome's "Incognito" profile button.
    static func isPrivateText(_ text: String) -> Bool {
        text.contains("InPrivate") || text.contains("Incognito") || text.contains("Private Browsing")
    }

    // MARK: Accessibility

    static func attribute(_ element: AXUIElement, _ name: String) -> AnyObject? {
        var value: AnyObject?
        return AXUIElementCopyAttributeValue(element, name as CFString, &value) == .success ? value : nil
    }

    static func focusedWindow(_ pid: pid_t) -> AXUIElement? {
        guard let w = attribute(AXUIElementCreateApplication(pid), kAXFocusedWindowAttribute as String) else { return nil }
        return (w as! AXUIElement)
    }

    static func title(_ pid: pid_t) -> String? {
        guard let w = focusedWindow(pid) else { return nil }
        return attribute(w, kAXTitleAttribute as String) as? String
    }

    // The address field found by the last look, to tell whether it has the focus.
    static var addressField: AXUIElement?

    // The front window of a browser: the website it shows (nil if none or it can't be read), and whether it is private.
    // Walks the window's toolbars, not the page; the address field is the first text field.
    static func look(_ pid: pid_t) -> (host: String?, isPrivate: Bool) {
        addressField = nil
        guard let window = focusedWindow(pid) else { return (nil, false) }
        var isPrivate = isPrivateTitle(attribute(window, kAXTitleAttribute as String) as? String ?? "")
        var host: String?
        var queue = [window]
        var i = 0
        while i < queue.count && i < 3000 {
            let e = queue[i]
            i += 1
            let role = attribute(e, kAXRoleAttribute as String) as? String ?? ""
            if role == "AXWebArea" { continue }   // the page itself: its text says nothing about the window
            if role == kAXTextFieldRole as String && addressField == nil {
                addressField = e
                host = hostOf(attribute(e, kAXValueAttribute as String) as? String ?? "")
            }
            if !isPrivate && (role == kAXButtonRole as String || role == kAXStaticTextRole as String) {
                for name in [kAXTitleAttribute, kAXDescriptionAttribute, kAXValueAttribute] {
                    if let s = attribute(e, name as String) as? String, isPrivateText(s) { isPrivate = true }
                }
            }
            if let kids = attribute(e, kAXChildrenAttribute as String) as? [AXUIElement] { queue += kids }
        }
        return (host, isPrivate)
    }

    // Is the typing going into the address field? Checked often while a browser is in front.
    static func inAddressField(_ pid: pid_t) -> Bool {
        guard let field = addressField,
              let focus = attribute(AXUIElementCreateApplication(pid), kAXFocusedUIElementAttribute as String) else { return false }
        return CFEqual(focus, field)
    }

    static func selfTest() -> Int32 {
        var fails: Int32 = 0
        func check(_ ok: Bool, _ what: String) {
            print((ok ? "ok    " : "FAIL  ") + what)
            if !ok { fails += 1 }
        }
        check(hostOf("mail.google.com/mail/u/0") == "mail.google.com", "site: an address without http:// gives its site")
        check(hostOf("https://www.github.com/x?y=1") == "github.com", "site: www. is left out")
        check(hostOf("hello world") == nil, "site: a search typed in the address field is not a site")
        check(hostOf("chrome://settings") == nil && hostOf("edge://newtab") == nil, "site: browser pages are not sites")
        check(hostOf("") == nil && hostOf("localhost:3000") == nil, "site: empty field and localhost are not sites")
        check(isSite(prefix + "gmail.com") && !isSite("com.google.Chrome") && host(ofKey: prefix + "gmail.com") == "gmail.com",
              "site: sites and apps are told apart")
        check(isPrivateTitle("Example - [InPrivate] - Microsoft Edge") && isPrivateTitle("New Tab - Google Chrome (Incognito)") &&
              isPrivateTitle("Mozilla Firefox Private Browsing") && isPrivateTitle("New Tab - Brave (Private)"),
              "private: private windows are recognized by their title")
        check(!isPrivateTitle("Private messages - Gmail") && !isPrivateTitle("Incognito mode explained - Google Chrome"),
              "private: a page with Private or Incognito in its title is not a private window")
        check(isPrivateText("Incognito") && isPrivateText("InPrivate browsing") && !isPrivateText("Personal"),
              "private: the profile button of a private window")
        return fails
    }
}
