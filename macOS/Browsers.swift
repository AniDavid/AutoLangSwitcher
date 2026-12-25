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

    // What browsers call their private windows, in lower case (Browsers.cs has the same list). Edge says InPrivate in every
    // language. shortcut: the main languages, from the browsers' own translations as known; another needs its words added here.
    static let privateNames = [
        "incognito", "private browsing", "private",                                   // English; Italian, Polish and Dutch Chrome
        "\u{5D2}\u{5DC}\u{5D9}\u{5E9}\u{5D4} \u{5D1}\u{5E1}\u{5EA}\u{5E8}", "\u{5D2}\u{5DC}\u{5D9}\u{5E9}\u{5D4} \u{5E4}\u{5E8}\u{5D8}\u{5D9}\u{5EA}",   // Hebrew
        "инкогнито", "приватный просмотр", "анонімний", "приватний перегляд",         // Russian, Ukrainian
        "\u{627}\u{644}\u{62A}\u{635}\u{641}\u{62D} \u{627}\u{644}\u{645}\u{62A}\u{62E}\u{641}\u{64A}", "\u{627}\u{644}\u{62A}\u{635}\u{641}\u{62D} \u{627}\u{644}\u{62E}\u{627}\u{635}",   // Arabic
        "\u{62A}\u{635}\u{641}\u{62D} \u{62E}\u{627}\u{635}",
        "navigation privée", "incógnito", "navegación privada",                       // French, Spanish
        "inkognito", "privater modus", "privates fenster",                            // German
        "navigazione anonima", "navigazione in incognito", "navigazione privata",     // Italian
        "anônima", "anónima", "navegação privativa", "navegação privada",             // Portuguese
        "tryb prywatny", "privénavigatie", "gizli", "gizli gezinti",                  // Polish, Dutch, Turkish
        "シークレット", "プライベートブラウジング", "시크릿", "无痕模式", "隐私浏览", "無痕",   // Japanese, Korean, Chinese
    ]

    // The title starts with the page's own title, so only the browser's ending counts: "... - Google Chrome (Incognito)",
    // "... (Private)", "... Mozilla Firefox Private Browsing"; and Edge's "... - [InPrivate] - Microsoft Edge".
    static func isPrivateTitle(_ title: String) -> Bool {
        if title.contains("[InPrivate]") { return true }
        // Without the invisible direction marks that may end a Hebrew or Arabic title.
        let end = title.trimmingCharacters(in: CharacterSet(charactersIn: " \u{200E}\u{200F}\u{202C}\u{2069}")).lowercased()
        // "Private" and "Gizli" alone are everyday words: only in brackets.
        return privateNames.contains { end.hasSuffix("(\($0))") || ($0.contains(" ") && end.hasSuffix($0)) }
    }

    // A button or label in the browser's toolbar (not the page), like Chrome's "Incognito" profile button.
    static func isPrivateText(_ text: String) -> Bool {
        let t = text.lowercased()
        return t.contains("inprivate") || privateNames.contains { $0 != "private" && $0 != "gizli" && t.contains($0) }
    }

    // The log without the names of websites, to paste into a public report: "site1", "site2"...
    static func hideSites(_ log: String) -> String {
        guard let sites = try? NSRegularExpression(pattern: prefix + "[^\\s:,]+") else { return "" }
        let text = log as NSString
        var seen: [String] = [], out = "", at = 0
        for m in sites.matches(in: log, range: NSRange(location: 0, length: text.length)) {
            let name = text.substring(with: m.range)
            if !seen.contains(name) { seen.append(name) }
            out += text.substring(with: NSRange(location: at, length: m.range.location - at)) + "site\(seen.firstIndex(of: name)! + 1)"
            at = m.range.location + m.range.length
        }
        return out + text.substring(from: at)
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
        check(isPrivateTitle("x - Google Chrome (\u{5D2}\u{5DC}\u{5D9}\u{5E9}\u{5D4} \u{5D1}\u{5E1}\u{5EA}\u{5E8})\u{200F}") &&
              isPrivateTitle("x \u{2014} Navigation priv\u{E9}e") && isPrivateText("Inkognito"), "private: also in other languages")
        check(!isPrivateTitle("What is Private") && !isPrivateTitle("Inkognito - Google Chrome"),
              "private: the same words in a page's title don't count")
        check(hideSites("focus site:mail.google.com: x\nfocus site:github.com: y\nauto switch site:mail.google.com: com.google.Chrome") ==
              "focus site1: x\nfocus site2: y\nauto switch site1: com.google.Chrome", "log: websites' names are left out of the copy")
        return fails
    }
}
