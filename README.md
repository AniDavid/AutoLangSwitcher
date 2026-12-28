# AutoLangSwitcher

**Windows: [Download the installer](https://github.com/AniDavid/AutoLangSwitcher/releases/latest/download/AutoLangSwitcher.msi)** or run `winget install AniDavid.AutoLangSwitcher` · **macOS: [Download the DMG](https://github.com/AniDavid/AutoLangSwitcher/releases/download/v1.7.0/AutoLangSwitcher-1.7.0.dmg)** ([how to install](#macos)) · **[Download page](https://anidavid.github.io/AutoLangSwitcher/)**

## Why

If you write in more than one language, you probably use a different keyboard language in different programs: your own language in WhatsApp or Word, English in your code editor or terminal. Windows and macOS both use one keyboard language for all programs by default. Every time you switch programs you have to check the language and switch it, and you often only notice after typing a line of gibberish.

AutoLangSwitcher fixes this. It runs quietly in the background and remembers the last keyboard language you used in each program. When you switch back to that program, it switches the keyboard back for you.

By default it does not read what you type; it only restores each program's language. You can also turn on **Smart Keyboard Auto Switch**, which fixes words typed in the wrong language (see below).

## How to use

There's nothing to set up. Use your computer as usual:

- Set the language you want in a program. AutoLangSwitcher remembers it.
- When you come back to that program later, even after a restart, its language comes back automatically.
- To change a program's language, just switch it again. The new choice replaces the old one.

It remembers by program, not by window. In a web browser on Windows (Edge, Chrome, Firefox, Brave, Opera, Vivaldi) it remembers by website instead, so gmail.com and github.com can each have their own language in every tab (listed on the **Sites** tab). The address bar, the new tab page and websites you haven't used yet get the browser's own language. Nothing is remembered from private windows (InPrivate, Incognito, Private Browsing). The list of websites stays on your PC; to turn the feature off, untick **Remember the language per website in browsers** on the **General** tab. The Mac version does the same (Safari too), using the Accessibility permission to read the address field.

**Language rules** (optional): to give a program a fixed language instead of the last one you used, choose one in its **Start in** or **Locked to** column on the **Apps** tab of the Settings window:

- **Lock to** a language: the program gets it every time it comes to the front. You can still switch while you're in it, but that isn't remembered. For example, lock VS Code to English so a comment written in another language doesn't stick.
- **Start in** a language: the program gets it when it's opened after being closed; while it runs, your switches are remembered as usual. For example, WhatsApp always opens in your own language.
- **Both**: a program can have both, for example Outlook opens in your own language and is English every time you come back to it. **None** removes a rule.

![The Apps tab: each program with its language, Start in and Locked to dropdowns, and a Smart switch tick box](Windows/Help/help-apps.png)

The **Help** tab in the Settings window (or **Help** in the tray menu) is a full user manual with pictures. It is also online, in six languages: [Windows](https://anidavid.github.io/AutoLangSwitcher/help.html), [Mac](https://anidavid.github.io/AutoLangSwitcher/help-mac.html).

---

## Windows

**Install**

1. Unzip and copy the `Windows` folder somewhere you'll keep it, for example `C:\Tools\AutoLangSwitcher`.
2. Double-click `build.bat`. It builds `AutoLangSwitcher.exe` with tools already included in Windows and starts it. Nothing extra needs to be installed.
3. Click **Yes** when Windows asks for admin rights. AutoLangSwitcher needs them to switch the keyboard in programs that run as administrator.
4. The first time it starts, a **Welcome** window asks for the main settings: **Start with Windows**, **Check for updates once a day** and **Smart Keyboard Auto Switch**. Upgrades keep your settings, so it shows only once. You can change them later on the **General** tab (double-click the blue keyboard icon with the green arrow in the tray).

**Or use winget:** `winget install AniDavid.AutoLangSwitcher` (and `winget upgrade AniDavid.AutoLangSwitcher` for new versions). If Windows says that `winget` is not recognized, use the installer below: it's the same app. To get winget, install or update **App Installer** from the Microsoft Store, then open a new terminal window.

**Or use the installer:** download [AutoLangSwitcher.msi](https://github.com/AniDavid/AutoLangSwitcher/releases/latest/download/AutoLangSwitcher.msi) from the [latest release](https://github.com/AniDavid/AutoLangSwitcher/releases/latest) and run it. It installs to `C:\Program Files\AutoLangSwitcher`, adds a Start menu shortcut and starts the app, which shows the Welcome window on a new install. Uninstall it from **Settings → Apps**; this also turns off **Start with Windows**. Your remembered programs in `%APPDATA%` are kept. The installer isn't digitally signed, so Windows shows a SmartScreen warning: click **More info → Run anyway**.

Developers can also open `AutoLangSwitcher.sln` in Visual Studio. It builds a .NET Framework 4.8 version (nothing to install) and a .NET 10 version (needs the .NET 10 Desktop Runtime). `AutoLangSwitcher.exe --selftest` runs the built-in checks (GitHub runs them on every push, for Windows and macOS), `--screenshots <folder>` retakes the Help pictures with example programs, `--help-page docs\help.html` writes the [Help page](https://anidavid.github.io/AutoLangSwitcher/help.html) of the download site (run it after changing the Help text or pictures, and update its translations in `docs/lang`: a changed text shows in English until then), and `--welcome` shows the first-start Welcome window again (with your current settings).

**Tray menu** (right-click the icon)

| Item | What it does |
|---|---|
| **Settings...** | Opens the Settings window (double-clicking the icon does the same). |
| **Help** | Opens the Settings window on the **Help** tab: a user manual with pictures. |
| **Pause** | Temporarily stops switching languages (and the app keys). |
| **App keys** | The F keys you set to open apps. Click one to open its app, or **Change...** to choose apps. |
| **Check for updates...** | Asks GitHub for the latest version. If there's a newer one, the tray icon gets a red dot and the item changes to **Install version X...**, which upgrades it with winget and starts it again (Windows asks for permission). A copy built with `build.bat`, or a PC without winget, gets the download page instead. It also checks once a day by itself (untick **Check for updates once a day** on the **General** tab to stop that). |
| **About AutoLangSwitcher** | Shows the version, credits and a link to the download page. |
| **Exit** | Closes AutoLangSwitcher. |

While **Caps Lock** is on, the tray keyboard turns orange and shows a capital **A**, and a small orange **A** appears under the text cursor. In programs that don't say where their text cursor is (WhatsApp, for example), a bigger one shows at the bottom middle of the window instead. To hide it, untick **Show an orange A next to the text cursor while Caps Lock is on** on the **General** tab.

**Settings window**

| Tab | What it shows |
|---|---|
| **Apps** | Each remembered program, by name, with its language. Pick a language in the **Start in** and **Locked to** columns, and tick or untick **Smart switch** to turn Smart Keyboard Auto Switch on or off there. **Right-click** a program to forget it, or select several (Ctrl+click) and right-click to change them together. **Remove all** forgets every program. |
| **General** | **Pause**, **Start with Windows**, **Check for updates once a day**, the Caps Lock badge at the text cursor, the niqqud, Arabic and French charts, **Smart Keyboard Auto Switch** (mode and fix key), and whether AutoLangSwitcher is running as administrator. |
| **Smart switch off** | The programs where Smart Keyboard Auto Switch stays off, one exe name per line. Code editors and terminals are on it to start with. |
| **Words** | **My words**: slang, names and other real words the dictionary doesn't know, in any of your languages (one list, each word in its own letters), so they are left alone and fixed when typed on the wrong keyboard. Below it, **Never change these words**: words to leave exactly as typed. |
| **App keys** | The app each of F1 to F12 opens when you hold it. |
| **Settings file** | The saved list, exactly as stored on disk. |
| **Log** | What AutoLangSwitcher has been doing. Useful if something doesn't work: **Copy all** (website names are left out) and paste it into an issue. |
| **What's new** | What changed in this version, and the history of earlier versions. |
| **Help** | A short user manual and how AutoLangSwitcher works. |

**App keys** (Windows and macOS, none set by default): hold one of F1 to F12 for half a second to open an app, or bring it to the front if it's already open. A quick press works as usual, so F5 still refreshes. Choose the apps on the **App keys** tab, or turn the feature off there. Other keys, and combinations like Alt+F4, are never touched.

**Niqqud chart** (Windows and macOS, on by default): hold Alt (left or right) for half a second on the Hebrew keyboard to see every niqqud mark and its key. Type the letter, then press the mark's key with Alt still held, or click the mark. If you know the key, right Alt and the key work right away, without waiting for the chart: ק kamatz, פ patah, צ tsere, ס segol, ח hiriq, ש sheva, ו holam, ד dagesh, `\` kubutz. Turn it off on the **General** tab. On Windows it needs the keyboard called Hebrew (Standard); the older Hebrew keyboard has no niqqud on Right Alt. On macOS hold Option instead; clicking a mark needs the **Accessibility** permission.

**Arabic and French charts** (Windows and macOS): the same chart for the Arabic vowel marks, and for French characters that are hard to find on the keyboard, such as É, À, œ and «. Hold the left Alt (Option on a Mac). People who write Arabic or French haven't tried these yet: if something is wrong, please [open an issue](https://github.com/AniDavid/AutoLangSwitcher/issues).

**Smart Keyboard Auto Switch** (Windows and macOS, off by default; turn it on in **Settings → General**)

Typed "ghbdtn" when you meant "привет", or "akuo" when you meant "שלום"? When you finish a word (with Space, punctuation like `, . ? !`, or Enter), AutoLangSwitcher checks whether the same keys make a real word in another of your installed keyboard languages. If they do, it either suggests the fix (press the **fix key** within 10 seconds to retype the word) or fixes it automatically, whichever you choose. It also switches the keyboard to that language.

![The Words tab: My words above the never-change list](Windows/Help/help-words.png)

- The fix key is **Pause/Break** by default; on the General tab you can choose Scroll Lock, Insert or Ctrl+Shift+Z instead.
- In **Fix automatically** mode, a word ended with Enter is fixed before the Enter goes through, so a chat message is sent already fixed. (In suggest mode, words ended with Enter aren't checked, because the message would already be sent. Shift+Enter, a new line in chat apps, is left alone on Windows.)

- It checks words with the spelling dictionaries built into Windows, plus built-in letter statistics for English, Hebrew, Russian, Ukrainian, Arabic, Greek, French, German, Italian and Spanish. Only your installed keyboard languages are used, and nothing is downloaded.
- Short words that are real in both languages are decided by context: up to 3 earlier words are fixed together with a clearly wrong word. For example, with English and Hebrew keyboards, "do" is also the Hebrew word "גם" on the same keys: "do akuo" becomes "גם שלום", while "I went to akuo" keeps its English "to".
- Words that aren't in any dictionary, like names, are left alone. If it changes a word you didn't want changed, press the fix key right away to put it back. That word goes on the **Never change these words** list on the **Words** tab, where you can also add or remove words yourself. Slang or a name the dictionary doesn't know goes in **My words**, on the same tab: it's left alone, and fixed when you type it on the wrong keyboard, just like a dictionary word. My words is one list for all your keyboard languages: write each word in its own language's letters, for example "yeet" for English, "סבבה" (sababa) for Hebrew and "норм" (norm) for Russian.
- Hebrew acronyms are recognized by their shape: a few letters, a quote mark and one last letter, with or without an ending (מנכ"לית, דו"חות). Typed on the Hebrew keyboard, צה"ל is left alone; typed on the English one ("mv"k"), it is changed to Hebrew. (Not when the part before the quote mark is an English word of three letters or more.)
- For Hebrew: an English word with a Hebrew prefix or plural ending glued on, like "הwebserver" (the webserver) or "serverים" (servers) typed all on the Hebrew keyboard, is fixed too: only the English part changes, and the keyboard stays in Hebrew. (This needs a Hebrew spelling dictionary, which Windows has; without one, the Hebrew-looking letters may pass as Hebrew.)
- A word that is real in both languages (for example "tbh", typed when you meant the Hebrew "אני") looks right, so nothing is suggested. Press the fix key right after it anyway (before typing anything else) to change it to your other keyboard language; press it again to put it back.
- Noticed only after a whole sentence or paragraph? Select it and press the fix key: the selection is changed to your other keyboard language, and the keyboard switches too. Your clipboard is kept. With nothing selected, the key does what it normally does in that program. On macOS the same is in the right-click menu of selected text: **Services → Fix Keyboard Language**, which works even with Smart Keyboard Auto Switch off.
- It stays off in code editors and terminals (VS Code, Visual Studio, JetBrains IDEs, Xcode, Windows Terminal, PowerShell, Terminal, iTerm and others), where keys can be commands and auto-complete changes the text. You can edit that list on the **Smart switch off** tab, or untick **Smart switch** on the **Apps** tab.
- Typed "hELLO" because Caps Lock was on by mistake? It's fixed to "Hello" (or suggested) and Caps Lock is turned off. (Windows only: on a Mac, Shift with Caps Lock still types capitals.)
- To work, it has to read your typing. The letters of the last few words stay in memory only while you type: nothing is logged or sent, and the only things saved are the never-change list and My words. While the feature is off, AutoLangSwitcher doesn't read your typing at all.
- Some antivirus programs are suspicious of any app that reads typing. If yours complains, turn the feature off.
- **On macOS** the fix key is **Control+Option+Z** by default (Macs have no Pause/Break key; you can choose Control+Option+X, Control+Option+F or F13), the suggestion appears next to the menu bar icon, and macOS asks you to allow AutoLangSwitcher under System Settings → Privacy & Security → **Accessibility**. After rebuilding the app, macOS may ask again: remove the old entry and allow the new one.

If you clicked **No** at the admin prompt, it won't be able to switch programs that run as administrator. Use **Restart as administrator** in the tray menu or on the **General** tab. Settings are saved in `%APPDATA%\AutoLangSwitcher`: `layouts.txt` (the programs and their languages), `language-rules.txt`, `program-names.txt`, `never-change.txt`, `my-words.txt` and `smart-switch-off.txt`.

---

## macOS

> **Note:** I don't have a Mac, so the macOS version has had little testing. Remembering and restoring the language per app was checked on one Mac; the per-website feature and Smart Keyboard Auto Switch have not been tried on a real Mac yet. If you find a problem, please [open an issue](https://github.com/AniDavid/AutoLangSwitcher/issues).

Requires macOS 11 (Big Sur) or later.

**Install**

1. Download [AutoLangSwitcher-1.7.0.dmg](https://github.com/AniDavid/AutoLangSwitcher/releases/download/v1.7.0/AutoLangSwitcher-1.7.0.dmg). It works on both Apple Silicon and Intel Macs.
2. Open it and drag **AutoLangSwitcher** onto the **Applications** folder.
3. Open AutoLangSwitcher from Applications. The app isn't signed with an Apple developer account, so macOS may block it the first time. If it does, close the message, go to System Settings → Privacy & Security, scroll down and click **Open Anyway**.
4. A keyboard icon with a small arrow badge appears in the menu bar. On a new install it also starts when you log in; to turn that off, click the icon, choose **Settings…**, and untick **Start at Login** on the **General** tab.

**Don't see the icon?** If the menu bar is full, macOS hides the icons that don't fit, especially on a MacBook with a notch. Quit a few other menu bar apps to make room, then hold ⌘ and drag the AutoLangSwitcher icon to the right so it stays visible.

**Permissions:** remembering the language per app needs no permission. Remembering it per website in browsers, the Caps Lock badge at the text cursor (without the permission it shows at the bottom of the window), **Smart Keyboard Auto Switch** (described in the Windows section) the **App keys** and clicking a character in the niqqud, Arabic or French chart need the **Accessibility** permission. macOS asks for it; allow AutoLangSwitcher under System Settings → Privacy & Security → **Accessibility**.

**Or build it from source**

1. Download the source code, unzip it and open Terminal in the `macOS` folder. One way is to type `cd `, drag the folder into the Terminal window, and press Return.
2. Run:
   ```
   ./build.sh
   ```
   If it says the Swift compiler is missing, run `xcode-select --install`, accept the download, and run `./build.sh` again.
3. The app is installed in the Applications folder inside your home folder (`~/Applications`) and starts automatically. If you also installed it from the DMG, delete that copy from Applications so you don't have two.

**Menu bar menu**

| Item | What it does |
|---|---|
| **Settings…** | Opens the Settings window. |
| **Help** | Opens the Settings window on the **Help** tab. |
| **Pause** | Temporarily stops switching (and the app keys). |
| **App keys** | The F keys you set to open apps. Click one to open its app, or **Change…** to choose apps. |
| **Check for Updates…** | Asks GitHub for the latest version. If there's a newer one, the menu bar icon gets a red dot and the item changes to **Download Version X…**. It also checks once a day by itself (untick **Check for updates once a day** on the **General** tab to stop that). |
| **About AutoLangSwitcher** | Shows the version, credits and a link to the download page. |
| **Quit AutoLangSwitcher** | Closes it. |

While **Caps Lock** is on, the menu bar keyboard turns orange and shows a capital **A**.

The **Settings** window has the same tabs as on Windows: **Apps** (Start in and Locked to popups, a **Smart** tick box, right-click to forget), **General** (**Pause**, **Start at Login** and **Smart Keyboard Auto Switch**), **Smart switch off** (the apps where smart switch stays off, by bundle id; `com.jetbrains.*` matches a family), **Words** (My words and the never-change list), **App keys** (the app each of F1 to F12 opens when you hold it; hold fn too if your F keys change the brightness and volume), **Saved list** (the remembered list; macOS keeps it in the app's preferences instead of a file), **Log** and **Help**.

**Tip:** Turn off macOS's own **"Automatically switch to a document's input source"** setting so the two don't fight. It's in System Settings → Keyboard → Text Input → Input Sources → Edit.

---

## License

[MIT](LICENSE)
