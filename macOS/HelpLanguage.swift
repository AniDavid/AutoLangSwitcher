import Cocoa

// The Help tab in the user's own language. The translations are the download site's (docs/lang/<code>.json, copied into the
// app's Resources by build.sh): each English piece of text and its translation as HTML. See docs/lang.js, which does the
// same on the site.
extension AppDelegate {
    static let helpLanguageKey = "helpLanguage"
    static let aiNote = "Sorry in advance: this translation was written by AI and may contain mistakes. Found one? Please tell us."

    // English, then the languages of the enabled input sources that have a translation.
    static func helpLanguages() -> [String] {
        var langs = ["en"]
        for layout in SmartSwitch.keyboardLayouts() {
            let lang = SmartSwitch.twoLetter(layout.lang)
            if !langs.contains(lang), helpTexts(lang) != nil { langs.append(lang) }
        }
        return langs
    }

    // The language chosen last time, or the first time the user's own.
    static func pickHelpLanguage(_ saved: String?, _ langs: [String]) -> String {
        if let saved = saved, langs.contains(saved) { return saved }
        return langs.count > 1 ? langs[1] : langs[0]
    }

    static func helpTexts(_ lang: String) -> [String: String]? {
        guard !lang.isEmpty, let url = Bundle.main.url(forResource: lang, withExtension: "json"),
              let data = try? Data(contentsOf: url) else { return nil }
        return (try? JSONSerialization.jsonObject(with: data)) as? [String: String]
    }

    static func plainText(_ html: String) -> String {
        let bare = html.replacingOccurrences(of: "<[^>]+>", with: "", options: .regularExpression)
        let text = CFXMLCreateStringByUnescapingEntities(nil, bare as CFString, nil) as String? ?? bare
        return text.replacingOccurrences(of: "\\s+", with: " ", options: .regularExpression).trimmingCharacters(in: .whitespaces)
    }

    // helpHTML in another language, and the texts that have no translation (for example because the English changed).
    static func translateHelp(_ html: String, _ texts: [String: String], rtl: Bool) -> (html: String, missing: [String]) {
        // The innermost pieces of text.
        let block = "<(h1|h2|p|li|td|div)\\b([^>]*)>((?:(?!</?(?:h1|h2|p|li|td|div|ul|ol|table)\\b).)*)</\\1>"
        guard let regex = try? NSRegularExpression(pattern: block, options: .dotMatchesLineSeparators) else { return (html, [html]) }
        let source = html as NSString
        var out = "", missing: [String] = [], end = 0
        for m in regex.matches(in: html, options: [], range: NSRange(location: 0, length: source.length)) {
            let tag = source.substring(with: m.range(at: 1)), english = plainText(source.substring(with: m.range(at: 3)))
            out += source.substring(with: NSRange(location: end, length: m.range.location - end))
            end = m.range.location + m.range.length
            if let to = texts[english] {
                out += "<" + tag + source.substring(with: m.range(at: 2)) + ">" + to + "</" + tag + ">"
            } else {
                out += source.substring(with: m.range)
                if english != "AutoLangSwitcher", english.range(of: "[a-z]{3}", options: .regularExpression) != nil { missing.append(english) }
            }
        }
        out += source.substring(from: end)
        if let note = texts[aiNote] { out = out.replacingOccurrences(of: "<body>", with: "<body>\n<p class='lead'>" + note + "</p>") }
        if rtl {
            out = out.replacingOccurrences(of: "<html>", with: "<html dir='rtl'>")
                .replacingOccurrences(of: "<b>(?=[A-Za-z])", with: "<b dir='ltr'>", options: .regularExpression)   // English button names
        }
        return (out, missing)
    }

    func helpTab() -> NSView {
        let (scroll, text) = makeTextView()
        text.drawsBackground = true
        text.backgroundColor = .white   // the page has its own colors, also in dark mode
        text.textContainerInset = NSSize(width: 8, height: 8)
        helpText = text
        let lang = Self.pickHelpLanguage(UserDefaults.standard.string(forKey: Self.helpLanguageKey), helpLangs)
        showHelp(in: lang)
        let content = page(scroll, [])
        if helpLangs.count == 1 { return content }

        let names = helpLangs.map { code -> String in Locale(identifier: code).localizedString(forLanguageCode: code)?.capitalized ?? code }
        let choice = NSSegmentedControl(labels: names, trackingMode: .selectOne, target: self, action: #selector(chooseHelpLanguage(_:)))
        choice.selectedSegment = helpLangs.firstIndex(of: lang) ?? 0
        choice.setAccessibilityLabel("Help language")
        let v = NSView(frame: content.frame)
        for sub in [choice, content] {
            sub.translatesAutoresizingMaskIntoConstraints = false
            v.addSubview(sub)
        }
        NSLayoutConstraint.activate([
            choice.topAnchor.constraint(equalTo: v.topAnchor, constant: 12),
            choice.centerXAnchor.constraint(equalTo: v.centerXAnchor),
            content.topAnchor.constraint(equalTo: choice.bottomAnchor),
            content.leadingAnchor.constraint(equalTo: v.leadingAnchor),
            content.trailingAnchor.constraint(equalTo: v.trailingAnchor),
            content.bottomAnchor.constraint(equalTo: v.bottomAnchor),
        ])
        return v
    }

    @objc func chooseHelpLanguage(_ sender: NSSegmentedControl) {
        let lang = helpLangs[sender.selectedSegment]
        UserDefaults.standard.set(lang, forKey: Self.helpLanguageKey)
        showHelp(in: lang)
    }

    func showHelp(in lang: String) {
        guard let text = helpText, let content = Self.helpPage(fixKey: SmartSwitch.fixKeys[smart.fixKey].name, lang: lang) else { return }
        text.textStorage?.setAttributedString(content)
        text.scroll(.zero)
    }

    static func helpSelfTest() -> Int32 {
        var fails: Int32 = 0
        func check(_ ok: Bool, _ what: String) {
            print((ok ? "ok    " : "FAIL  ") + what)
            if !ok { fails += 1 }
        }
        let two = ["en", "he", "ru"]
        check(pickHelpLanguage(nil, two) == "he" && pickHelpLanguage("en", two) == "en" && pickHelpLanguage("fr", two) == "he"
                && pickHelpLanguage("he", ["en"]) == "en", "Help opens in the second language, then in the one chosen last")
        let (html, missing) = translateHelp("<html><body><p class='x'>One\n <b>two</b> &#x5D0; &gt;</p><li>three</li>", ["One two \u{05D0} >": "<b>Four</b>"], rtl: true)
        check(html == "<html dir='rtl'><body><p class='x'><b dir='ltr'>Four</b></p><li>three</li>" && missing == ["three"],
              "Help texts are translated, and one without a translation stays English")
        // The files are only there when run from an app bundle (as the GitHub build does).
        for lang in ["he", "ru", "ar", "fr", "es"] {
            guard let texts = helpTexts(lang) else {
                print("skip  Help in '\(lang)': no translations next to this copy")
                continue
            }
            let key = "<kbd>" + SmartSwitch.fixKeys[0].name + "</kbd>"
            let (page, missing) = translateHelp(helpHTML.replacingOccurrences(of: "{FIXKEY}", with: SmartSwitch.fixKeys[0].name), texts, rtl: false)
            check(missing.isEmpty, "Help in '\(lang)': every text is translated" + (missing.first.map { ", not: " + $0 } ?? ""))
            check(texts[aiNote] != nil && page.components(separatedBy: key).count == 3, "Help in '\(lang)' names the fix key")
        }
        return fails
    }
}
