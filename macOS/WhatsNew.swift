import Cocoa

// The What's new tab, and the window with the same page that opens once after an update: the latest version's changes, then the history. Newest first; add an entry with each release.
// Mac changes only (the Windows app has its own). NSAttributedString reads simple HTML and CSS only.
extension AppDelegate {
    // Remembers the version, so the window opens only once. Not on a new install: nothing is new there.
    func showWhatsNewOnce(newInstall: Bool) {
        guard appVersion != "0", Self.isNewer(appVersion, UserDefaults.standard.string(forKey: "whatsNewShown") ?? "0") else { return }
        UserDefaults.standard.set(appVersion, forKey: "whatsNewShown")
        if !newInstall { DispatchQueue.main.asyncAfter(deadline: .now() + 0.5) { [weak self] in self?.showWhatsNew() } }
    }

    func showWhatsNew() {
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 580, height: 420),
                              styleMask: [.titled, .closable, .resizable], backing: .buffered, defer: false)
        window.title = "AutoLangSwitcher was updated"
        window.minSize = NSSize(width: 360, height: 260)
        window.isReleasedWhenClosed = false   // kept in whatsNewWindow
        let ok = NSButton(title: "OK", target: window, action: #selector(NSWindow.performClose(_:)))
        ok.keyEquivalent = "\r"
        window.contentView = richTab(Self.richPage(Self.whatsNewHTML), [ok])
        window.center()
        whatsNewWindow = window
        NSApp.activate(ignoringOtherApps: true)   // menu bar apps are in the background
        window.makeKeyAndOrderFront(nil)
        log("what's new in \(appVersion) shown")
    }

    static let whatsNewHTML = """
        <html><head><meta charset='utf-8'><style>
        body { font-family: -apple-system, 'Helvetica Neue', sans-serif; font-size: 13px; color: #222; }
        h1 { font-size: 20px; color: #1a5fb4; margin: 0 0 4px; }
        h2 { font-size: 15px; color: #1a5fb4; margin: 18px 0 4px; }
        .date { color: #777; font-weight: normal; font-size: 12px; }
        li { margin: 2px 0; }
        </style></head><body>

        <h1>What's new in 1.8.0</h1>
        <ul>
        <li><b>Hebrew acronyms</b> are recognized by Smart Keyboard Auto Switch: <b>mv&quot;k</b> typed on the English keyboard becomes
        <b>צה&quot;ל</b>, and acronyms typed on the Hebrew keyboard are left alone. Endings work too, as in מנכ&quot;לית and דו&quot;חות.</li>
        <li>More short Hebrew words and names, such as שי, are left alone.</li>
        <li><b>About</b> has a link to the download page.</li>
        </ul>

        <h1>Version history</h1>

        <h2>1.7.0 <span class='date'>December 27, 2026</span></h2>
        <ul>
        <li><b>Niqqud chart:</b> hold <b>Option</b> for half a second on the Hebrew keyboard to see every niqqud mark and its key.
        Press the key, or click the mark (a click needs the Accessibility permission). Turn it off on the <b>General</b> tab.</li>
        <li><b>Arabic and French charts:</b> the same for the Arabic vowel marks and for French characters that aren't printed on the keys, such
        as É and œ. These two are new: please tell us if something is wrong.</li>
        </ul>

        <h2>1.6.3 <span class='date'>December 25, 2026</span></h2>
        <ul>
        <li><b>App keys:</b> hold one of F1 to F12 (with fn, if your F keys change the brightness and volume) for half a second to open an
        app, or bring it to the front if it is already open. A quick press works as usual. Choose the apps on the new <b>App keys</b> tab;
        <b>App keys</b> in the menu bar menu lists them. Needs the Accessibility permission.</li>
        <li><b>Check for Updates…</b> in the menu bar menu, and once a day by itself (turn it off on the <b>General</b> tab). When a newer
        version is available, the menu bar icon gets a red dot until you update.</li>
        <li>Bug fixes.</li>
        </ul>

        <h2>1.6.2 <span class='date'>December 22, 2026</span></h2>
        <ul>
        <li><b>Fix selected text:</b> select text typed in the wrong input source (a sentence or a whole paragraph) and press the fix
        key: it is changed to your other input source, which is selected too. Your clipboard is kept. With nothing selected, the key works
        as usual in that app. Needs Smart Keyboard Auto Switch on.</li>
        <li>The same in the right-click menu of selected text: <b>Services &gt; Fix Keyboard Language</b>. It works even with Smart Keyboard
        Auto Switch off.</li>
        </ul>

        <h2>1.6.1 <span class='date'>December 17, 2026</span></h2>
        <ul>
        <li><b>Caps Lock badge:</b> while Caps Lock is on, an orange <b>A</b> appears under the text cursor (a bigger one at the bottom of
        the window in apps that don't say where their text cursor is). Finding the text cursor needs the Accessibility permission.
        Turn it off on the <b>General</b> tab.</li>
        <li><b>What's new</b> tab.</li>
        <li>Opening the app replaces an older copy that is still running, and Start at Login follows the copy in use.</li>
        </ul>

        <h2>1.6.0 <span class='date'>December 16, 2026</span></h2>
        <ul>
        <li><b>Websites in browsers:</b> in Safari, Chrome, Edge, Firefox, Brave, Opera and Vivaldi the input source is remembered per
        website, not for the whole browser. Needs the Accessibility permission.</li>
        <li><b>Sites</b> tab: your websites with <b>Start in</b> and <b>Locked to</b> rules. The address field, the new tab page and new
        websites get the browser's own input source. Nothing is remembered from private windows.</li>
        <li>Turn it off on the <b>General</b> tab.</li>
        <li>A ready-made app to download (a DMG), for Apple Silicon and Intel Macs. A new install starts at login.</li>
        </ul>

        <h2>1.5.0 <span class='date'>December 14, 2026</span></h2>
        <ul><li>Builds and runs on macOS 11 Big Sur and older Intel Macs (Swift 5.4).</li></ul>

        <h2>1.4.4 <span class='date'>December 3, 2026</span></h2>
        <ul><li>Words tab and Help: <b>My words</b> is one list for all your input sources; write each word in its own language's letters.</li></ul>

        <h2>1.4.3 <span class='date'>December 1, 2026</span></h2>
        <ul><li>Help uses examples in several languages: AutoLangSwitcher works with any input sources.</li></ul>

        <h2>1.4.0 <span class='date'>November 30, 2026</span></h2>
        <ul>
        <li><b>My words:</b> slang, names and other words the dictionary doesn't know are left alone, and fixed when typed in the wrong input source.</li>
        <li>Hebrew prefixes and plural endings on English words are fixed too (only the English part changes).</li>
        <li>New <b>Words</b> tab for My words and the never-change list.</li>
        </ul>

        <h2>1.3.1 <span class='date'>November 21, 2026</span></h2>
        <ul><li>Words typed with Caps Lock on in the wrong input source are fixed, and Caps Lock is turned off.</li></ul>

        <h2>1.3.0 <span class='date'>November 21, 2026</span></h2>
        <ul>
        <li><b>Language rules:</b> <b>Locked to</b> gives an app the same input source every time it comes to the front; <b>Start in</b> gives it one when it opens.</li>
        <li>A clearer <b>Apps</b> tab: apps by name, with popups for the rules and a Smart switch tick box.</li>
        <li><b>Help</b> in the menu bar menu, and the Help tab became a full manual with pictures.</li>
        </ul>

        <h2>1.2.1 <span class='date'>November 19, 2026</span></h2>
        <ul><li>Smart switch stays off in code editors and terminals; the list is on the new <b>Smart switch off</b> tab.</li></ul>

        <h2>1.2.0 <span class='date'>November 18, 2026</span></h2>
        <ul>
        <li>Words followed by punctuation are checked too, and Return is handled.</li>
        <li>Choose your fix key; the same key undoes a fix. A fix you undo goes on the never-change list.</li>
        <li>Works with any keyboard layout (AZERTY, QWERTZ, Dvorak...).</li>
        </ul>

        <h2>1.1.0 <span class='date'>November 18, 2026</span></h2>
        <ul><li><b>Smart Keyboard Auto Switch:</b> words typed in the wrong input source are suggested for fixing, or fixed automatically. Off by default.</li></ul>

        <h2>1.0.3 <span class='date'>November 15, 2026</span></h2>
        <ul><li>The menu bar icon turns orange and shows a capital A while Caps Lock is on.</li></ul>

        <h2>1.0.2 <span class='date'>November 15, 2026</span></h2>
        <ul><li>The <b>Settings</b> window, with the same tabs as on Windows.</li></ul>

        <h2>1.0.0 <span class='date'>November 13, 2026</span></h2>
        <ul><li>First release: remembers the input source of each app and switches back to it.</li></ul>

        </body></html>
        """
}
