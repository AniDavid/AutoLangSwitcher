using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

// Smart Keyboard Auto Switch: notices a word typed with the wrong keyboard language (e.g. "akuo" when
// Hebrew was meant) and suggests the fix or makes it. Off by default; while it is off no keyboard hook
// is installed. Typed letters stay in memory until the word ends: never saved, never logged. The only
// words saved are the ones on the never-change list (KeepFile), which the user can see and edit.
partial class AutoLangSwitcherContext
{
    const string SettingsKey = @"Software\AutoLangSwitcher";
    const int MinLetters = 1;
    const uint VK_BACK = 0x08, VK_RETURN = 0x0D, VK_SPACE = 0x20;
    const string WordEnders = ".,?!:;";   // punctuation that ends a word like Space does

    const int HookBudget = 150;   // ms a fix may take inside the keyboard hook (Windows gives up at about 300)
    const int LookBack = 3;   // earlier words of the same run that a fix may also change
    const int No = 0, Ambiguous = 1, Clear = 2;   // is a word typed in the wrong language?

    struct Stroke { public uint Vk, Sc; public bool Shift, AltGr, Caps; public char Quote; }   // Quote: see IsQuote
    struct TypedWord { public Stroke[] Keys; public IntPtr Layout; public Task<bool> Secret; }   // Secret: see InPasswordField

    // Keys the user can pick to apply (or undo) a fix. Only swallowed while a fix is waiting.
    class FixKey
    {
        public readonly string Name; public readonly uint Vk; public readonly bool CtrlShift;
        public FixKey(string name, uint vk, bool ctrlShift) { Name = name; Vk = vk; CtrlShift = ctrlShift; }
    }
    static readonly FixKey[] FixKeys =
    {
        new FixKey("Pause/Break", 0x13, false),
        new FixKey("Scroll Lock", 0x91, false),
        new FixKey("Insert", 0x2D, false),
        new FixKey("Ctrl+Shift+Z", 0x5A, true),
    };

    static readonly string KeepFile = Path.Combine(DataDir, "never-change.txt");
    static readonly string MyWordsFile = Path.Combine(DataDir, "my-words.txt");
    // The user's own dictionary: real words the system dictionary doesn't know (slang, names). They are left alone,
    // and fixed when typed on the wrong keyboard.
    static readonly HashSet<string> myWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    // Programs where smart switch stays off (exe names). Code editors and terminals by default: there,
    // keys may be commands (Vim), auto-complete changes the text, and Enter runs things.
    static readonly string OffFile = Path.Combine(DataDir, "smart-switch-off.txt");
    static readonly string[] DefaultOffApps =
    {
        "code.exe", "cursor.exe", "windsurf.exe", "devenv.exe", "idea64.exe", "pycharm64.exe", "rider64.exe",
        "webstorm64.exe", "clion64.exe", "goland64.exe", "phpstorm64.exe", "rubymine64.exe", "datagrip64.exe",
        "studio64.exe", "notepad++.exe", "sublime_text.exe", "vim.exe", "gvim.exe", "windowsterminal.exe",
        "cmd.exe", "powershell.exe", "pwsh.exe", "conhost.exe", "openconsole.exe", "putty.exe", "mintty.exe",
        "wezterm-gui.exe", "alacritty.exe",
    };
    readonly HashSet<string> offApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    IntPtr offHwnd = IntPtr.Zero;   // the window offHere was worked out for
    bool offHere;

    bool smartOn, smartAuto;
    int fixKey;   // index into FixKeys
    Win32.LowLevelProc keyProc, mouseProc;   // kept in fields so the GC does not collect them
    IntPtr keyHook = IntPtr.Zero, mouseHook = IntPtr.Zero;
    SynchronizationContext ui;
    List<Stroke> word = new List<Stroke>();
    Task<bool> secret;   // is `word` typed into a password field?
    // The words before it, separated by single spaces with nothing else typed in between ("a run").
    List<TypedWord> history = new List<TypedWord>();
    IntPtr wordHwnd = IntPtr.Zero;
    // The word and run of the window typed in before this one, kept for when the user comes back to it.
    List<Stroke> savedWord = new List<Stroke>();
    List<TypedWord> savedHistory = new List<TypedWord>();
    IntPtr savedHwnd = IntPtr.Zero;
    int keyCount = 0;   // key presses so far; a change means the user typed on after a word ended
    int hookDeadline;   // a fix made inside the hook after this tick count is dropped
    readonly HashSet<string> warmLangs = new HashSet<string>();   // languages whose dictionary is loaded

    // The fix for the last word, waiting for the fix key (suggest mode), or the undo of a fix just made.
    string fixText, fixBack;
    IntPtr fixHwnd, fixLayout, fixBackLayout;
    int fixErase, fixUntil;
    // For Undo in the Ctrl + right-click menu (ClickMenu.cs): the last fix while it is known where it is, and the latest ones.
    LastFix lastFix;
    readonly List<LastFix> recentFixes = new List<LastFix>();   // newest first; never saved
    // The last word ended (and what ended it), for the fix key when no fix is waiting ("force fix").
    TypedWord lastWord;
    string lastEnder;
    IntPtr lastHwnd;
    bool hasLastWord, fixForced;
    bool marked;   // the word being typed has niqqud: the rest of it is not checked
    bool fixIsUndo, fixCapsOff, fixOpenEnd;   // fixOpenEnd: ended with punctuation, a Space may follow
    // Words never to change: the ones whose fix the user undid, plus any the user added.
    readonly HashSet<string> keepWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    string FixKeyName { get { return FixKeys[fixKey].Name; } }

    // ---------------------------------------------------------------- Settings
    void LoadSmartSettings()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(SettingsKey))
                if (k != null)
                {
                    smartOn = Convert.ToInt32(k.GetValue("SmartSwitch", 0)) == 1;
                    smartAuto = Convert.ToInt32(k.GetValue("SmartSwitchAuto", 0)) == 1;
                    fixKey = Math.Max(0, Math.Min(FixKeys.Length - 1, Convert.ToInt32(k.GetValue("SmartSwitchKey", 0))));
                }
        }
        catch { }
        try
        {
            SetKeepWords(SavedFile.Read(KeepFile) ?? "", false);
        }
        catch (Exception ex) { Log("could not read the never-change list: " + ex.Message); }
        try
        {
            SetMyWords(SavedFile.Read(MyWordsFile) ?? "", false);
        }
        catch (Exception ex) { Log("could not read My words: " + ex.Message); }
        try
        {
            string off = SavedFile.Read(OffFile);
            if (off != null) SetOffApps(off, false);
            else foreach (string exe in DefaultOffApps) offApps.Add(exe);
        }
        catch (Exception ex)
        {
            Log("could not read the list of programs where smart switch is off: " + ex.Message);
            foreach (string exe in DefaultOffApps) offApps.Add(exe);
        }
        tray.BalloonTipClicked += delegate { if (!noteBalloon) ApplyFix(); };
        if (smartOn) StartSmart();
    }

    void SetSmart(bool on, bool auto, int key)
    {
        smartAuto = auto;
        fixKey = key;
        if (on != smartOn)
        {
            smartOn = on;
            if (on) StartSmart(); else StopSmart();
        }
        try
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(SettingsKey))
            {
                k.SetValue("SmartSwitch", smartOn ? 1 : 0, RegistryValueKind.DWord);
                k.SetValue("SmartSwitchAuto", smartAuto ? 1 : 0, RegistryValueKind.DWord);
                k.SetValue("SmartSwitchKey", fixKey, RegistryValueKind.DWord);
            }
        }
        catch (Exception ex) { Log("could not save the Smart Keyboard Auto Switch setting: " + ex.Message); }
    }

    // The never-change list as text, one word per line.
    string KeepWordsText() { return WordsText(keepWords); }

    static string WordsText(IEnumerable<string> set)
    {
        List<string> words = new List<string>(set);
        words.Sort(StringComparer.OrdinalIgnoreCase);
        return string.Join("\r\n", words.ToArray());
    }

    // Replaces the user's own dictionary with the words in `text`.
    void SetMyWords(string text, bool save)
    {
        myWords.Clear();
        foreach (string w in text.Split(new char[] { ' ', ',', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            myWords.Add(w);
        if (save) SaveMyWords();
    }

    void SaveMyWords()
    {
        try
        {
            SavedFile.Write(MyWordsFile, WordsText(myWords) + "\r\n");
        }
        catch (Exception ex) { Log("could not save My words: " + ex.Message); }
    }

    // Replaces the list with the words in `text` (separated by spaces or new lines).
    void SetKeepWords(string text, bool save)
    {
        keepWords.Clear();
        keepWords.UnionWith(KeepWordsOf(text));
        if (save) SaveKeepWords();
    }

    // Commas are part of a word: words are listed as typed, and the comma key is a letter on the Hebrew keyboard. Only at
    // the end they are dropped (see IsKept).
    static List<string> KeepWordsOf(string text)
    {
        List<string> words = new List<string>();
        foreach (string w in text.Split(new char[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string bare = w.TrimEnd(WordEnders.ToCharArray());
            if (bare != "") words.Add(bare);
        }
        return words;
    }

    // The programs where smart switch is off, one exe name per line.
    string OffAppsText()
    {
        List<string> apps = new List<string>(offApps);
        apps.Sort(StringComparer.OrdinalIgnoreCase);
        return string.Join("\r\n", apps.ToArray());
    }

    void SetOffApps(string text, bool save)
    {
        offApps.Clear();
        offApps.UnionWith(OffAppsOf(text));
        offHwnd = IntPtr.Zero;   // work it out again
        if (save) SaveOffApps();
    }

    // One per line (or separated by commas). A name can have spaces: "My Editor.exe".
    static List<string> OffAppsOf(string text)
    {
        List<string> apps = new List<string>();
        foreach (string line in text.Split(',', '\r', '\n', '\t'))
        {
            string a = line.Trim();
            if (a != "") apps.Add(a.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? a : a + ".exe");
        }
        return apps;
    }

    // Turns smart switch off (or back on) in these programs, as picked on the Apps tab.
    void SetAppsOff(IEnumerable<string> exes, bool off)
    {
        foreach (string exe in exes)
            if (off) offApps.Add(exe); else offApps.Remove(exe);
        offHwnd = IntPtr.Zero;
        SaveOffApps();
    }

    void SaveOffApps()
    {
        try
        {
            SavedFile.Write(OffFile, OffAppsText() + "\r\n");
        }
        catch (Exception ex) { Log("could not save the list of programs where smart switch is off: " + ex.Message); }
    }

    // Is smart switch off in the program that owns `fg`? Worked out once per window.
    bool IsOffIn(IntPtr fg)
    {
        if (fg == offHwnd) return offHere;
        offHwnd = fg;
        string exe = Win32.ResolveExe(fg);
        offHere = exe != null && offApps.Contains(exe);
        if (offHere) Log("smart switch is off in " + exe + " (Smart switch off tab)");
        return offHere;
    }

    // The settings box's text, plus words added to the list (by an undo) since the box showed `shown`.
    void MergeKeepWords(string text, ICollection<string> shown)
    {
        List<string> added = AddedSince(keepWords, shown);
        SetKeepWords(text, false);
        keepWords.UnionWith(added);
        SaveKeepWords();
    }

    // The same for My words (added from the Ctrl + right-click menu).
    void MergeMyWords(string text, ICollection<string> shown)
    {
        List<string> added = AddedSince(myWords, shown);
        SetMyWords(text, false);
        myWords.UnionWith(added);
        SaveMyWords();
    }

    static List<string> AddedSince(IEnumerable<string> words, ICollection<string> shown)
    {
        List<string> added = new List<string>();
        foreach (string w in words) if (!shown.Contains(w)) added.Add(w);
        return added;
    }

    // Is the typed word on the never-change list? Undone words are saved without a trailing comma or
    // period, but those keys may still be in the word (on a Hebrew/English PC they are Hebrew letters).
    bool IsKept(string typed)
    {
        return keepWords.Contains(typed) || keepWords.Contains(typed.TrimEnd(WordEnders.ToCharArray()));
    }

    // True once every installed language's dictionary is loaded. Loading one can take long, so it never
    // happens inside the hook: the missing ones are loaded right after it returns.
    bool SpellersReady()
    {
        bool ready = true;
        foreach (IntPtr hkl in Win32.Layouts())
        {
            string lang = LangOf(hkl);
            if (warmLangs.Contains(lang)) continue;
            ready = false;
            ui.Post(delegate { Speller.Check(lang, "a"); warmLangs.Add(lang); }, null);
        }
        return ready;
    }

    void SaveKeepWords()
    {
        try
        {
            SavedFile.Write(KeepFile, KeepWordsText() + "\r\n");
        }
        catch (Exception ex) { Log("could not save the never-change list: " + ex.Message); }
    }

    void StartSmart()
    {
        if (keyHook != IntPtr.Zero) return;
        keyProc = OnKeyHook;
        keyHook = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, keyProc, Win32.GetModuleHandle(null), 0);
        mouseProc = OnMouseHook;
        mouseHook = Win32.SetWindowsHookEx(Win32.WH_MOUSE_LL, mouseProc, Win32.GetModuleHandle(null), 0);
        Log(keyHook != IntPtr.Zero ? "smart switch on" :
            "smart switch FAILED to start (error " + Marshal.GetLastWin32Error() + ")");
        SpellersReady();   // load the dictionaries soon: a word ended with Enter is checked inside the hook
        // The hook set last is asked first, and app keys must be: they may hold back a key this one would count as typed.
        if (appKeyHook != IntPtr.Zero) { StopAppKeys(); HookAppKeys(); }
        if (clickMenuHook != IntPtr.Zero) HookClickMenu();
    }

    void StopSmart()
    {
        if (keyHook == IntPtr.Zero) return;
        Win32.UnhookWindowsHookEx(keyHook);
        keyHook = IntPtr.Zero;
        if (mouseHook != IntPtr.Zero) Win32.UnhookWindowsHookEx(mouseHook);
        mouseHook = IntPtr.Zero;
        word.Clear();
        history.Clear();
        fixText = null;
        lastFix = null;   // the typing after it isn't seen any more
        Log("smart switch off");
    }

    // ---------------------------------------------------------------- Typing
    IntPtr OnKeyHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            int msg = wParam.ToInt32();
            if (nCode >= 0 && (msg == 0x100 || msg == 0x104))   // WM_KEYDOWN, WM_SYSKEYDOWN
            {
                Win32.KBDLLHOOKSTRUCT k = (Win32.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Win32.KBDLLHOOKSTRUCT));
                if ((k.flags & Win32.LLKHF_INJECTED) == 0) { if (OnKey(k.vkCode, k.scanCode)) return (IntPtr)1; }
                else if (k.dwExtraInfo != Win32.Marker && !IsModifier(k.vkCode))
                {
                    // Typed by another program (a text expander, a macro): the word no longer matches the screen.
                    keyCount++;
                    fixText = null;
                    lastFix = null;
                    EndRun();
                }
            }
        }
        catch { /* never let a hook callback crash the app */ }
        return Win32.CallNextHookEx(keyHook, nCode, wParam, lParam);
    }

    // A click in the window being typed in may move the cursor: the typed words are no longer just
    // before it, so forget them and any pending fix (which would erase the wrong text). Clicks elsewhere,
    // like on the suggestion balloon, keep the fix.
    IntPtr OnMouseHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            int msg = wParam.ToInt32();
            if (nCode >= 0 && (msg == 0x201 || msg == 0x204 || msg == 0x207))   // left, right, middle button down
            {
                IntPtr root = Win32.RootAt(Marshal.ReadInt32(lParam, 0), Marshal.ReadInt32(lParam, 4));
                // Choosing from this app's own menu doesn't move the program's cursor.
                bool ownMenu = ClickMenuOpen && Win32.ProcessIdOf(root) == ownPid;
                // A click into the window being typed in, even from another window, may move its cursor.
                if (!ownMenu && lastFix != null && root == Win32.RootOf(lastFix.Hwnd)) lastFix = null;
                if (ownMenu) { }
                else if (root == Win32.RootOf(Win32.GetForegroundWindow()) || (wordHwnd != IntPtr.Zero && root == Win32.RootOf(wordHwnd)))
                {
                    keyCount++;   // also cancels a word check still waiting to run
                    fixText = null;
                    EndRun();
                }
                else if (savedHwnd != IntPtr.Zero && root == Win32.RootOf(savedHwnd))
                {
                    savedHwnd = IntPtr.Zero;   // a click back into the window left may move its cursor
                    savedWord = new List<Stroke>();
                    savedHistory = new List<TypedWord>();
                }
            }
        }
        catch { /* never let a hook callback crash the app */ }
        return Win32.CallNextHookEx(mouseHook, nCode, wParam, lParam);
    }

    // Is the typing going into a password field? Newer programs and web pages only say so through UI Automation, which can be
    // slow, so it is asked on another thread as the first word starts. Until the answer is in, the word is left alone.
    static Task<bool> InPasswordField(IntPtr hwnd)
    {
        return Task.Run(() => Win32.IsPasswordBox(hwnd) || Win32.IsPasswordFocused());
    }

    static bool IsSafe(Task<bool> secret)
    {
        return secret != null && secret.Status == TaskStatus.RanToCompletion && !secret.Result;
    }

    // Runs `then` on this thread once it is known.
    void WhenKnown(Task<bool> secret, Action then)
    {
        secret.ContinueWith(t => ui.Post(delegate { then(); }, null));
    }

    bool IsFixKey(uint vk)
    {
        FixKey k = FixKeys[fixKey];
        return vk == k.Vk && (!k.CtrlShift || (Win32.IsDown(0x11) && Win32.IsDown(0x10)));
    }

    // Returns true to swallow the key: the fix key when it applies a fix, or Enter when a fix comes first.
    bool OnKey(uint vk, uint sc)
    {
        if (ClickMenuOpen) return false;   // arrows and Esc in this app's own menu
        // A program on the off list: its keys are left alone and don't touch the word of other windows.
        if (IsOffIn(Win32.GetForegroundWindow())) return false;
        if (IsFixKey(vk))
        {
            if (fixText != null && (Elapsed(fixUntil) || Win32.GetForegroundWindow() != fixHwnd)) fixText = null;   // too late for it
            if (fixText != null)
            {
                ui.Post(delegate { ApplyFix(); }, null);
                return true;
            }
            // No fix waiting: convert the word just typed anyway ("tbh" typed for the Hebrew word for "I": real in both languages).
            IntPtr fgNow = Win32.GetForegroundWindow();
            if (smartOn && !paused && ((word.Count > 0 && fgNow == wordHwnd) || (word.Count == 0 && hasLastWord && fgNow == lastHwnd)))
            {
                TypedWord w = word.Count > 0 ? TakeWord(fgNow) : lastWord;
                string ender = word.Count > 0 ? "" : lastEnder;
                WhenKnown(w.Secret, delegate { ForceFix(w, ender, fgNow); });
                return true;
            }
            // Nothing typed just now (selecting with the mouse, Shift+arrows or Ctrl+A clears that): change the
            // selected text, if any (SelectionFix.cs). The key is held back, and sent on when nothing is selected.
            if (smartOn && !paused)
            {
                Task<bool> field = InPasswordField(fgNow);
                WhenKnown(field, delegate { FixSelection(fgNow, IsSafe(field)); });
                return true;
            }
        }
        if (IsModifier(vk)) return false;
        keyCount++;
        TrackLastFix(vk, sc);
        if (vk == VK_SPACE && fixText != null && fixOpenEnd && !fixIsUndo && !paused &&
            Win32.GetForegroundWindow() == fixHwnd)
        {
            // "akuo," then Space: the suggestion stays, and the fix keeps the Space.
            fixText += " ";
            fixBack += " ";
            fixErase++;
            fixOpenEnd = false;
            EndRun();
            return false;
        }
        fixText = null;   // typing on: the suggestion no longer applies
        IntPtr fg = Win32.GetForegroundWindow();
        bool altGr = Win32.IsDown(0xA5);   // right Alt, which Windows also reports as Ctrl+Alt
        if (vk == 0x09 && Win32.IsDown(0x12) && !Win32.IsDown(0x11)) return false;   // Alt+Tab doesn't touch the text
        if (paused || Win32.IsDown(0x5B) || Win32.IsDown(0x5C) || (!altGr && (Win32.IsDown(0x11) || Win32.IsDown(0x12))))
        {
            EndRun();   // paused, or a shortcut: not part of a word
            return false;
        }
        if (fg != wordHwnd)
        {
            // Back in the window typed in just before (Alt+Tab, the taskbar): carry on with its word.
            List<Stroke> w = word;
            List<TypedWord> h = history;
            bool back = savedHwnd != IntPtr.Zero && fg == savedHwnd;
            word = back ? savedWord : new List<Stroke>();
            history = back ? savedHistory : new List<TypedWord>();
            savedWord = w;
            savedHistory = h;
            savedHwnd = wordHwnd;
            wordHwnd = fg;
            marked = false;
            secret = back ? InPasswordField(fg) : null;
        }
        if (vk == VK_BACK)
        {
            if (word.Count > 0) word.RemoveAt(word.Count - 1);
            else
            {
                history.Clear();   // editing an earlier word: the run no longer matches the screen
                hasLastWord = false;
            }
            return false;
        }
        if (vk == VK_SPACE)
        {
            EndWord(fg, " ");
            return false;
        }
        if (vk == VK_RETURN)
        {
            // Fix-automatically mode checks the word before Enter goes through (it may send a message):
            // right here in the hook, so nothing typed after Enter can come first. Not Shift+Enter (a new
            // line in chat apps), which the retyped plain Enter would turn into Send.
            bool swallow = false;
            if (smartAuto && word.Count >= MinLetters && !Win32.IsDown(0x10) && SpellersReady())
            {
                hookDeadline = Environment.TickCount + HookBudget;
                swallow = CheckWord(TakeWord(fg), history.ToArray(), fg, keyCount, "", (ushort)VK_RETURN);
            }
            EndRun();
            return swallow;   // when fixed, the retyping ends with a new Enter
        }
        Stroke s = new Stroke();
        s.Vk = vk;
        s.Sc = sc;
        s.Shift = Win32.IsDown(0x10);
        s.AltGr = altGr;
        s.Caps = Control.IsKeyLocked(Keys.CapsLock);
        char c = CharOf(s, Win32.LayoutOf(fg));
        if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark && altGr)
        {
            // Niqqud: the word is in the right language, and no dictionary has it with its marks.
            EndRun();
            marked = true;
            return false;
        }
        // A key belongs to the word if it is a letter in any installed layout: in English the
        // Hebrew letter tav is the comma key, for example.
        bool letter = false;
        foreach (IntPtr hkl in Win32.Layouts())
            if (char.IsLetter(CharOf(s, hkl))) { letter = true; break; }
        if (letter)
        {
            if (marked) return false;
            if (secret == null || (word.Count == 0 && history.Count == 0)) secret = InPasswordField(fg);
            word.Add(s);
            return false;
        }
        // A quote mark right after a letter may be inside a Hebrew acronym (see IsAcronym), so it stays in the word.
        if (IsQuote(c) && word.Count > 0 && FindLayout("he") != IntPtr.Zero)
        {
            if (word.Exists(delegate(Stroke k) { return k.Quote != '\0'; })) EndWord(fg, c.ToString());   // a closing quote
            else
            {
                s.Quote = c;
                word.Add(s);
            }
            return false;
        }
        if (c != '\0' && WordEnders.IndexOf(c) >= 0) EndWord(fg, c.ToString());
        else EndRun();   // Tab, arrows, digits... end it without a check
        return false;
    }

    // Letters after a quote mark that don't make the word a Hebrew acronym: the word starts after the quote.
    void SplitAtQuote(IntPtr layout)
    {
        int quote = word.FindIndex(delegate(Stroke k) { return k.Quote != '\0'; });
        if (quote < 0) return;
        // Comma and period keys at the end may be punctuation after the acronym.
        int end = word.Count;
        while (end > quote + 1 && WordEnders.IndexOf(CharOf(word[end - 1], layout)) >= 0) end--;
        if (end - quote - 1 < 2 || LooksAcronym(word.ToArray(), layout) || LooksAcronym(word.GetRange(0, end).ToArray(), layout)) return;
        word.RemoveRange(0, quote + 1);
        history.Clear();
    }

    // The word ended with Space or punctuation (`ender`, already typed): check it once the hook returns.
    void EndWord(IntPtr fg, string ender)
    {
        if (word.Count < MinLetters)
        {
            EndRun();   // two spaces in a row, or punctuation after a space
            return;
        }
        TypedWord w = TakeWord(fg);
        lastWord = w;
        lastEnder = ender;
        lastHwnd = fg;
        hasLastWord = true;
        TypedWord[] before = history.ToArray();
        int count = keyCount;
        WhenKnown(w.Secret, delegate { CheckWord(w, before, fg, count, ender, 0); });
        word.Clear();
        // Punctuation ends the run too, also when its key went into the word as a letter ("akuo,").
        char last = CharOf(w.Keys[w.Keys.Length - 1], w.Layout);
        if (ender != " " || IsQuote(last) || (last != '\0' && WordEnders.IndexOf(last) >= 0))
        {
            history.Clear();
            return;
        }
        history.Add(w);
        if (history.Count > LookBack) history.RemoveAt(0);
    }

    TypedWord TakeWord(IntPtr fg)
    {
        SplitAtQuote(Win32.LayoutOf(fg));
        TypedWord w = new TypedWord();
        w.Keys = word.ToArray();
        w.Layout = Win32.LayoutOf(fg);
        w.Secret = secret;
        return w;
    }

    void EndRun()
    {
        word.Clear();
        history.Clear();
        hasLastWord = false;
        marked = false;
    }

    static bool IsModifier(uint vk)
    {
        return vk == 0x10 || vk == 0x11 || vk == 0x12 || (vk >= 0xA0 && vk <= 0xA5) ||
            vk == 0x5B || vk == 0x5C || vk == 0x14;   // Shift, Ctrl, Alt, Win, Caps Lock
    }

    // `before`: the earlier words of the same run, oldest first. `ender`: what was typed after the word
    // (" ", punctuation, or "" for Enter, which `thenKey` then types after the fix).
    // Returns true if it fixed the words right away.
    bool CheckWord(TypedWord current, TypedWord[] before, IntPtr hwnd, int count, string ender, ushort thenKey)
    {
        if (!smartOn || count != keyCount || Win32.GetForegroundWindow() != hwnd || !IsSafe(current.Secret)) return false;
        IntPtr layout = current.Layout;
        string lang = LangOf(layout);
        string cur = TextOf(current.Keys, layout);
        if (cur != null && !IsKept(cur) && IsCapsLockSlip(current.Keys, cur))
        {
            Log("smart switch " + curExe + ": word typed with Caps Lock on" + (smartAuto ? ", fixed" : ", suggested (" + FixKeyName + ")"));
            return OfferFix(SwapCase(cur) + ender, cur + ender, layout, layout, hwnd, ender, thenKey, true,
                "Caps Lock was on? Press " + FixKeyName + " to fix the word and turn Caps Lock off.", false);
        }
        // "AKUO" on the Hebrew keyboard: with Caps Lock on it types English capitals, and shalom was meant.
        string uncapped = cur == null || IsKept(cur) ? null : CapsLockMeant(current.Keys, layout, cur);
        if (uncapped != null)
        {
            Log("smart switch " + curExe + ": word typed with Caps Lock on, meant in " + Win32.LayoutName(layout) +
                (smartAuto ? ", fixed" : ", suggested (" + FixKeyName + ")"));
            return OfferFix(uncapped + ender, cur + ender, layout, layout, hwnd, ender, thenKey, true,
                "Caps Lock was on? Press " + FixKeyName + " to fix the word and turn Caps Lock off.", false);
        }
        // The end of the run, current word last. A word typed with another layout, or one on the
        // never-change list, cuts it.
        List<Stroke[]> run = new List<Stroke[]>();
        List<string> typedWords = new List<string>();
        List<TypedWord> all = new List<TypedWord>(before);
        all.Add(current);
        foreach (TypedWord w in all)
        {
            string t = w.Layout == layout ? TextOf(w.Keys, layout) : null;
            if (t == null || IsKept(t)) { run.Clear(); typedWords.Clear(); continue; }
            run.Add(w.Keys);
            typedWords.Add(t);
        }
        if (run.Count == 0) return false;   // the current word itself can't be checked
        string[] typed = typedWords.ToArray();
        // Caps Lock on by mistake: some layouts (Hebrew) type English capitals with it, so "AKUO" is "AKUO" there
        // too. A second pass reads the keys as if Caps Lock were off, and that fix also turns it off.
        bool anyCaps = run.Exists(delegate(Stroke[] keys) { return Array.Exists(keys, delegate(Stroke s) { return s.Caps; }); });
        for (int pass = 0; pass < (anyCaps ? 2 : 1); pass++)
        foreach (IntPtr other in Win32.Layouts())
        {
            string olang = LangOf(other);
            if (olang == lang) continue;
            bool capsOff = pass == 1;
            string[] meant = new string[run.Count];
            for (int i = 0; i < run.Count; i++) meant[i] = TextOf(capsOff ? WithoutCaps(run[i]) : run[i], other);
            int first = FixStart(typed, lang, meant, olang);
            if (first < 0) continue;

            string typedRun = string.Join(" ", typed, first, typed.Length - first);
            string meantRun = string.Join(" ", meant, first, meant.Length - first);
            int words = typed.Length - first;
            string what = words == 1 ? "word" : words + " words";
            Log("smart switch " + curExe + ": last " + what + " looked like " + Win32.LayoutName(other) +
                (capsOff ? " with Caps Lock off" : "") + (smartAuto ? ", fixed" : ", suggested (" + FixKeyName + ")"));
            return OfferFix(meantRun + ender, typedRun + ender, other, layout, hwnd, ender, thenKey, capsOff,
                "Typed in the wrong language? Press " + FixKeyName + " to change the last " + what + " to " +
                Win32.LayoutName(other) + (capsOff ? " and turn Caps Lock off." : "."), false);
        }
        // "hwebserver" (the webserver), "serverim" (servers): an English word with a Hebrew prefix or ending,
        // all typed on the Hebrew keyboard.
        IntPtr restLayout = IntPtr.Zero;
        string glued = cur == null || IsKept(cur) ? null : GluedMeant(current.Keys, layout, cur, out restLayout);
        if (glued != null)
        {
            Log("smart switch " + curExe + ": word with a prefix or ending looked like " + Win32.LayoutName(restLayout) +
                (smartAuto ? ", fixed" : ", suggested (" + FixKeyName + ")"));
            return OfferFix(glued + ender, cur + ender, layout, layout, hwnd, ender, thenKey, false,
                "Typed in the wrong language? Press " + FixKeyName + " to change the word to " +
                Win32.LayoutName(restLayout) + ", keeping its prefix or ending.", false);
        }
        // "akuo,": on a Hebrew/English PC the comma key is also the Hebrew letter tav, so it went into
        // the word. Try again with it as punctuation.
        Stroke[] k = current.Keys;
        char lastChar = k.Length > MinLetters ? CharOf(k[k.Length - 1], layout) : '\0';
        if (lastChar != '\0' && WordEnders.IndexOf(lastChar) >= 0)
        {
            TypedWord shorter = new TypedWord();
            shorter.Keys = new Stroke[k.Length - 1];
            Array.Copy(k, shorter.Keys, k.Length - 1);
            shorter.Layout = layout;
            shorter.Secret = current.Secret;
            return CheckWord(shorter, before, hwnd, count, lastChar + ender, thenKey);
        }
        return false;
    }

    // Makes the fix (fix-automatically mode) or offers it. Returns true if it was made.
    bool OfferFix(string text, string back, IntPtr layout, IntPtr backLayout, IntPtr hwnd, string ender,
                  ushort thenKey, bool capsOff, string suggestion, bool force)
    {
        fixForced = force;
        fixText = text;
        fixBack = back;
        fixErase = back.Length;   // the words and what was typed after them
        fixHwnd = hwnd;
        fixLayout = layout;
        fixBackLayout = backLayout;
        fixIsUndo = false;
        fixCapsOff = capsOff;
        fixOpenEnd = ender.Length == 1 && ender != " " && thenKey == 0;
        fixUntil = Environment.TickCount + 10000;
        if (smartAuto || force) return ApplyFix(thenKey);
        updateBalloon = noteBalloon = false;   // a click on this one makes the fix, not the update
        tray.ShowBalloonTip(10000, Title, suggestion, ToolTipIcon.Info);
        return false;
    }

    // `thenKey`: a key to press after the retyped text (Enter held back by the hook), or 0.
    bool ApplyFix(ushort thenKey = 0)
    {
        string text = fixText;
        fixText = null;
        if (text == null || Elapsed(fixUntil) || Win32.GetForegroundWindow() != fixHwnd) return false;
        if (thenKey != 0 && Environment.TickCount - hookDeadline > 0)
        {
            // Windows may already have let the Enter through: a fix now would send a second message.
            Log("smart switch " + curExe + ": the check took too long, word left alone");
            return false;
        }
        int error;
        if (fixLayout != fixBackLayout)
            Win32.RequestLayout(fixHwnd, fixLayout, out error);   // Poll then remembers it like a manual switch
        List<ushort> after = new List<ushort>();
        if (fixCapsOff && !fixIsUndo && Control.IsKeyLocked(Keys.CapsLock)) after.Add(0x14);   // Caps Lock off
        if (thenKey != 0) after.Add(thenKey);
        Win32.Retype(fixErase, text, after.ToArray());
        history.Clear();   // the screen now differs from what was typed
        word.Clear();
        hasLastWord = false;
        lastFix = null;
        if (!fixIsUndo)
        {
            LastFix made = new LastFix(fixHwnd, fixBack, text, fixBackLayout);
            RememberFix(made);
            if (thenKey == 0) lastFix = made;
        }
        if (fixIsUndo && fixForced)
        {
            Log("smart switch " + curExe + ": fix undone");
            return true;
        }
        if (fixIsUndo)
        {
            keepWords.UnionWith(KeepWordsOf(text));
            SaveKeepWords();
            Log("smart switch " + curExe + ": fix undone, those words are on the never-change list now");
            return true;
        }
        if (thenKey != 0) return true;   // after Enter there is nothing left to undo on this line
        // The fix key again, before typing anything else, puts the word back.
        fixIsUndo = true;
        fixOpenEnd = false;
        fixErase = text.Length;
        fixText = fixBack;
        IntPtr fixedLayout = fixLayout;
        fixLayout = fixBackLayout;
        fixBackLayout = fixedLayout;
        fixUntil = Environment.TickCount + 10000;
        return true;
    }

    // The fix key with no fix waiting: change the word to the other keyboard language, even though it
    // looked right (a real word in both). With more than two languages, one where it is a real word wins.
    void ForceFix(TypedWord w, string ender, IntPtr hwnd)
    {
        if (!smartOn || Win32.GetForegroundWindow() != hwnd || !IsSafe(w.Secret)) return;
        Stroke[] keys = w.Keys;
        char last = CharOf(keys[keys.Length - 1], w.Layout);
        if (keys.Length > 1 && last != '\0' && WordEnders.IndexOf(last) >= 0 && !LooksAcronym(keys, w.Layout))
        {
            // "akuo," with the comma key: keep the comma as it is
            Array.Resize(ref keys, keys.Length - 1);
            ender = last + ender;
        }
        string typed = TextOf(keys, w.Layout);
        if (typed == null) return;
        IntPtr best = IntPtr.Zero;
        string bestText = null;
        foreach (IntPtr other in Win32.Layouts())
        {
            if (LangOf(other) == LangOf(w.Layout)) continue;
            string t = TextOf(keys, other);
            if (t == null) continue;
            if (bestText == null || (IsWord(LangOf(other), t) == true && IsWord(LangOf(best), bestText) != true))
            {
                best = other;
                bestText = t;
            }
        }
        if (bestText == null) return;
        Log("smart switch " + curExe + ": " + FixKeyName + " pressed, last word changed to " + Win32.LayoutName(best));
        OfferFix(bestText + ender, typed + ender, best, w.Layout, hwnd, ender, 0, false, null, true);
    }

    // The word as meant when Caps Lock was on by mistake and changed the letters themselves, not just their case
    // (Windows' Hebrew keyboard types English capitals with it): what the same keys give without Caps Lock, if that
    // is a real word and what was typed isn't. Otherwise null.
    static string CapsLockMeant(Stroke[] keys, IntPtr layout, string typed)
    {
        if (keys.Length < MinLetters || !Array.Exists(keys, delegate(Stroke s) { return s.Caps; })) return null;
        string plain = TextOf(WithoutCaps(keys), layout);
        if (plain == null || string.Equals(plain, typed, StringComparison.OrdinalIgnoreCase)) return null;   // only the case changed
        string lang = LangOf(layout);
        return IsWord(lang, plain) == true && IsWord(lang, typed) != true ? plain : null;
    }

    // Letters a language glues to the front of a word: Hebrew's and, the, in, as, to, from, that.
    static readonly Dictionary<string, string> PrefixLetters = new Dictionary<string, string>
    {
        { "he", "והבכלמש" },
    };

    // Endings a language glues to the end of a word: Hebrew's plurals -im and -ot.
    static readonly Dictionary<string, string[]> SuffixEndings = new Dictionary<string, string[]>
    {
        { "he", new string[] { "ים", "ות" } },
    };

    // A word of another language typed on this keyboard with this language's prefix letters (up to 3) and/or
    // ending glued on ("hwebserver", "serverim"): the prefix and ending as typed, the middle as meant, if the
    // middle is a real word and the whole isn't. Otherwise null.
    static string GluedMeant(Stroke[] keys, IntPtr layout, string typed, out IntPtr restLayout)
    {
        restLayout = IntPtr.Zero;
        string lang = LangOf(layout), two = TwoLetter(lang), prefixes;
        if (!PrefixLetters.TryGetValue(two, out prefixes) || keys.Length != typed.Length || IsWord(lang, typed) == true) return null;
        List<string> suffixes = new List<string>();
        suffixes.Add("");
        string[] endings;
        if (SuffixEndings.TryGetValue(two, out endings)) suffixes.AddRange(endings);
        for (int p = 0; p <= 3; p++)
        {
            if (p > 0 && (p > typed.Length || prefixes.IndexOf(typed[p - 1]) < 0)) break;
            foreach (string s in suffixes)
            {
                int len = keys.Length - p - s.Length;
                if ((p == 0 && s.Length == 0) || len < 3 || !typed.EndsWith(s, StringComparison.Ordinal)) continue;
                Stroke[] middle = new Stroke[len];
                Array.Copy(keys, p, middle, 0, len);
                foreach (IntPtr other in Win32.Layouts())
                {
                    string olang = LangOf(other);
                    if (TwoLetter(olang) == two) continue;
                    string meant = TextOf(middle, other);
                    if (!IsWrongLanguage(typed.Substring(p, len), lang, meant, olang)) continue;
                    restLayout = other;
                    return typed.Substring(0, p) + meant + s;
                }
            }
        }
        return null;
    }

    static Stroke[] WithoutCaps(Stroke[] keys)
    {
        Stroke[] plain = (Stroke[])keys.Clone();
        for (int i = 0; i < plain.Length; i++) plain[i].Caps = false;
        return plain;
    }

    // "hELLO": typed with Caps Lock on, holding Shift for the first letter, as when Caps Lock was hit by mistake.
    static bool IsCapsLockSlip(Stroke[] keys, string w)
    {
        if (keys.Length < 2 || !keys[0].Caps || !keys[0].Shift || !char.IsLower(w[0])) return false;
        for (int i = 1; i < keys.Length; i++)
            if (!keys[i].Caps || keys[i].Shift || !char.IsUpper(w[i])) return false;
        return true;
    }

    static string SwapCase(string w)
    {
        char[] c = w.ToCharArray();
        for (int i = 0; i < c.Length; i++)
            c[i] = char.IsUpper(c[i]) ? char.ToLowerInvariant(c[i]) : char.ToUpperInvariant(c[i]);
        return new string(c);
    }

    // ---------------------------------------------------------------- Deciding
    // A run of words, current word last, as typed and as the same keys give in another layout.
    // Returns the index of the first word to change, or -1 to leave the run alone.
    //  - A word that is gibberish here but a real word there ("akuo" / shalom) is Clear.
    //  - A real word in both languages ("do" / gam) is Ambiguous: it is changed only together with a
    //    Clear word next to it, and not when a word that is real only here comes before it
    //    ("I went to akuo": "to" stays English, like "went").
    static int FixStart(string[] typed, string lang, string[] meant, string otherLang)
    {
        int last = typed.Length - 1;
        int verdict = Judge(typed[last], lang, meant[last], otherLang);
        if (verdict == No) return -1;
        int first = last, firstClear = verdict == Clear ? last : -1;
        bool stoppedByWord = false;
        for (int i = last - 1; i >= 0; i--)
        {
            int v = Judge(typed[i], lang, meant[i], otherLang);
            if (v == No) { stoppedByWord = true; break; }
            first = i;
            if (v == Clear) firstClear = i;
        }
        if (firstClear < 0) return -1;   // only ambiguous words: no evidence
        return stoppedByWord ? firstClear : first;
    }

    static bool IsWrongLanguage(string typed, string lang, string meant, string otherLang)
    {
        return Judge(typed, lang, meant, otherLang) == Clear;
    }

    // typed: the word as it came out; meant: the same keys in another layout.
    static int Judge(string typed, string lang, string meant, string otherLang)
    {
        if (typed == null || meant == null) return No;
        if (TwoLetter(otherLang) == "he" && IsAcronym(typed, lang, meant)) return Clear;
        foreach (char c in meant) if (!char.IsLetter(c)) return No;
        string bare = typed.Trim(',', '.', ';', '\'', '"', '/', '[', ']', '`');
        if (IsWord(otherLang, meant) != true) return No;
        bool? here = IsWord(lang, bare);
        if (here == true) return Ambiguous;
        if (here == null) return No;
        if (myWords.Contains(meant)) return Clear;   // the user's own word: letter statistics don't get a say
        // Second opinion: a typed word that still looks normal for its language is probably a name
        // or slang missing from the dictionary, so leave it alone.
        // (Not for 1-2 letters, where letter statistics say little.)
        string a = TwoLetter(lang), b = TwoLetter(otherLang);
        bool looksNormal = bare.Length >= 3 && LetterStats.Has(a) && LetterStats.Has(b) &&
            LetterStats.Margin(b, meant) >= LetterStats.Margin(a, bare);
        return looksNormal ? No : Clear;
    }

    // The quote mark in Hebrew acronyms: the plain one, or the Hebrew gershayim.
    static bool IsQuote(char c) { return c == '"' || c == '\u05F4'; }

    // What may follow an acronym's last letter: -i, -it, -im, -ot and the like, as in the words for
    // "female manager" (mankalit) and "reports" (dochot).
    static readonly HashSet<string> AcronymEndings = new HashSet<string>(new string[]
    {
        "", "\u05D9", "\u05D9\u05EA", "\u05D9\u05DD", "\u05D5\u05EA", "\u05D9\u05D9\u05DD", "\u05D9\u05D5\u05EA",
        "\u05E0\u05D9\u05E7", "\u05E0\u05D9\u05E7\u05D9\u05DD",
    });

    // The shape of a Hebrew acronym: Hebrew letters, a quote mark, one letter and maybe an ending ('mv"k' for Tzahal).
    // Not when what follows the quote is punctuation here ('Dana",': the comma key is the Hebrew letter tav).
    static bool IsAcronymShape(string typed, string meant)
    {
        if (typed == null || meant == null || typed.Length != meant.Length) return false;
        int quote = meant.IndexOfAny(new char[] { '"', '\u05F4' });
        if (quote < 1 || quote > meant.Length - 2 || !IsQuote(typed[quote]) || !char.IsLetter(typed[quote + 1])) return false;
        for (int i = 0; i < meant.Length; i++)
            if (i != quote && (meant[i] < '\u05D0' || meant[i] > '\u05EA')) return false;
        return AcronymEndings.Contains(meant.Substring(quote + 2));
    }

    static bool LooksAcronym(Stroke[] keys, IntPtr layout)
    {
        IntPtr he = FindLayout("he");
        return he != IntPtr.Zero && IsAcronymShape(TextOf(keys, layout), TextOf(keys, he));
    }

    // A Hebrew acronym typed on another keyboard. No dictionary is asked, as few acronyms are in one. Typed on the
    // Hebrew keyboard it is left alone: with the quote mark in it, it is no word of another language.
    // Not when the part before the quote is a real word here ('said"I': a missing space).
    static bool IsAcronym(string typed, string lang, string meant)
    {
        if (!IsAcronymShape(typed, meant)) return false;
        int quote = typed.IndexOfAny(new char[] { '"', '\u05F4' });
        return quote < 3 || IsWord(lang, typed.Substring(0, quote)) != true;   // 'gu"s' is a lawyer: short ones prove nothing
    }

    // Acronyms and chat abbreviations people type in lower case, and "i". Windows' dictionary doesn't know
    // most of them, and letter statistics can't tell them from gibberish ("cmd" looks no more English than "akt").
    static readonly HashSet<string> Abbreviations = new HashSet<string>(
        ("i ok js ts ai ui ux vs tv pc os ip id pm am db hr pr qa eu uk " +
         "api sdk cli gui url uri http https html css json xml yaml sql cmd exe dll msi pdf docx xlsx pptx csv txt " +
         "zip usb ssd hdd cpu gpu ram rom ios wifi vpn dns tcp udp ssh ftp smtp git npm nuget sudo bash apt dev prod " +
         "ceo cto cfo faq diy asap btw fyi imo imho idk lol omg thx pls plz brb afk etc aka").Split(' '));

    // Real 1-2 letter words, for languages whose dictionary accepts almost any one or two letters
    // (Windows' Hebrew dictionary accepts single letters). Longer words go to the dictionary.
    static readonly Dictionary<string, HashSet<string>> ShortWords = new Dictionary<string, HashSet<string>>
    {
        { "en", new HashSet<string>(("a i ad ah am an as at be by do eh ex go ha he hi hm if in is it me mr ms my no of oh " +
            "ok on or ox pi so to uh um up us we ya ye yo").Split(' ')) },
        { "he", new HashSet<string>("\u05E9\u05DC \u05D0\u05EA \u05D6\u05D4 \u05D6\u05D5 \u05DC\u05D0 \u05DB\u05DF \u05DE\u05D4 \u05DE\u05D9 \u05E2\u05DC \u05D0\u05DD \u05D2\u05DD \u05E8\u05E7 \u05E2\u05DD \u05D9\u05E9 \u05D0\u05D6 \u05D3\u05D9 \u05D4\u05DD \u05D4\u05DF \u05DC\u05D9 \u05DC\u05D5 \u05DC\u05DA \u05DC\u05D4 \u05D1\u05D5 \u05D1\u05D4 \u05D1\u05D9 \u05E4\u05D4 \u05E9\u05DD \u05DB\u05DC \u05D0\u05DA \u05DB\u05D9 \u05E0\u05D0 \u05D0\u05DC \u05D0\u05E3 \u05E2\u05D3 \u05D0\u05D9 \u05D0\u05D5 \u05D1\u05DF \u05D1\u05EA \u05D0\u05D1 \u05D0\u05D7 \u05D9\u05D3 \u05E4\u05D9 \u05D7\u05D9 \u05E7\u05D5 \u05E6\u05D5 \u05D2\u05DF \u05D3\u05D2 \u05D7\u05D2 \u05E2\u05E5 \u05D2\u05D1 \u05D7\u05DD \u05E7\u05E8 \u05E8\u05E2 \u05E2\u05D6 \u05D0\u05E9 \u05D9\u05DD \u05D7\u05DF \u05D2\u05DC \u05E8\u05D1 \u05D4\u05E8 \u05DB\u05E3 \u05D3\u05E3 \u05E1\u05DC \u05D2\u05E8 \u05DE\u05E1 \u05EA\u05DF \u05E7\u05D7 \u05E9\u05D1 \u05E8\u05D3 \u05E6\u05D0 \u05D1\u05D0 \u05D6\u05D6 \u05E0\u05E2 \u05DB\u05DA \u05D0\u05D4 \u05D3\u05DD \u05E9\u05DF \u05DC\u05D1 \u05E2\u05D8 \u05E6\u05D1 \u05EA\u05D4 \u05E1\u05D1 \u05D4\u05D9 \u05D9\u05D5 \u05E9\u05D9 \u05E6\u05D3 \u05D7\u05D3 \u05E6\u05E8 \u05D4\u05D3 \u05E4\u05E8 \u05D0\u05D3 \u05E9\u05D3 \u05E0\u05D8 \u05D5\u05D9 \u05E4\u05DF".Split(' ')) },
    };

    // Names that no dictionary has and that would be changed. With their capital: "jo" may be the Hebrew word for hot.
    // (The last one is Adel, in Hebrew.)
    static readonly HashSet<string> Names = new HashSet<string>("Di Jo Vi \u05D0\u05D3\u05DC".Split(' '));

    // True or false, or null when there is neither a Windows dictionary nor letter statistics.
    static bool? IsWord(string lang, string w)
    {
        if (w.Length == 0) return false;
        foreach (char c in w) if (!char.IsLetter(c)) return false;
        if (Abbreviations.Contains(w.ToLowerInvariant()) || myWords.Contains(w) || Names.Contains(w)) return true;
        HashSet<string> shortWords;
        if (ShortWords.TryGetValue(TwoLetter(lang), out shortWords) && w.Length <= MaxLength(shortWords))
            return shortWords.Contains(w.ToLowerInvariant());
        // The spell checker accepts any word in capitals ("AKUO", typed with Caps Lock on), so those are checked in
        // lower case; real acronyms ("API") are then found with their capitals below.
        string asked = w.ToUpperInvariant() == w && w.ToLowerInvariant() != w ? w.ToLowerInvariant() : w;
        bool? dict = Speller.Check(lang, asked);
        // Dictionaries list acronyms and names only with their capitals: "API", "London".
        // Not for 1-2 letters: almost every pair of capitals is some code ("AK" is Alaska).
        if (dict == false && w.Length >= 3 && Speller.KnownWithOtherCase(lang, asked)) dict = true;
        if (dict != null) return dict;
        string two = TwoLetter(lang);
        if (LetterStats.Has(two)) return LetterStats.Margin(two, w) <= 0;
        return null;
    }

    static int MaxLength(HashSet<string> words)
    {
        int max = 0;
        foreach (string w in words) max = Math.Max(max, w.Length);
        return max;
    }

    static char CharOf(Stroke s, IntPtr hkl)
    {
        if (s.Quote != '\0') return s.Quote;   // not always on the same key: British keyboards have it on 2
        return Win32.CharOf(s.Vk, s.Sc, s.Shift, s.AltGr, s.Caps, hkl);
    }

    static string TextOf(Stroke[] keys, IntPtr hkl)
    {
        char[] text = new char[keys.Length];
        for (int i = 0; i < keys.Length; i++)
            if ((text[i] = CharOf(keys[i], hkl)) == '\0') return null;
        return new string(text);
    }

    static string LangOf(IntPtr hkl)
    {
        try { return CultureInfo.GetCultureInfo((int)(hkl.ToInt64() & 0xFFFF)).Name; }
        catch { return ""; }
    }

    static string TwoLetter(string lang)
    {
        int dash = lang.IndexOf('-');
        return dash > 0 ? lang.Substring(0, dash) : lang;
    }

    // ---------------------------------------------------------------- Self-test (AutoLangSwitcher.exe --selftest)
    public static int SmartSelfTest(TextWriter o)
    {
        int fails = 0;
        Action<bool, string> check = delegate(bool ok, string what)
        {
            o.WriteLine((ok ? "ok    " : "FAIL  ") + what);
            if (!ok) fails++;
        };

        string shalom = new string(new char[] { (char)0x5E9, (char)0x5DC, (char)0x5D5, (char)0x5DD });
        if (Speller.Check("en-US", "hello") != null)
        {
            check(Speller.Check("en-US", "hello") == true, "English dictionary knows 'hello'");
            check(Speller.Check("en-US", "akuo") == false, "English dictionary rejects 'akuo'");
        }
        if (Speller.Check("he-IL", shalom) != null)
            check(Speller.Check("he-IL", shalom) == true, "Hebrew dictionary knows shalom");

        foreach (string lang in LetterStats.Languages)
        {
            int good = 0;
            string[] samples = LetterStats.Samples(lang);
            foreach (string w in samples) if (LetterStats.Margin(lang, w) <= 0) good++;
            check(good >= samples.Length * 9 / 10, lang + " letter statistics accept " + good + "/" + samples.Length + " common words");
        }

        UpdateSelfTest(check);
        RuleSelfTest(check);
        Browsers.SelfTest(check);
        WelcomeSelfTest(check);
        WhatsNewSelfTest(check);
        AppKeysSelfTest(check);
        ClickMenuSelfTest(check);
        SavedFile.SelfTest(check);
        Startup.SelfTest(check);
        HelpSelfTest(check);
        List<string> off = OffAppsOf("My Editor.exe\r\n  vim \r\na.exe, b\r\n\r\n"), keep = KeepWordsOf(",usv akt,\r\nabc, d;e\r\n,\r\n");
        check(string.Join("|", off.ToArray()) == "My Editor.exe|vim.exe|a.exe|b.exe", "smart switch off list: names with spaces stay whole");
        check(string.Join("|", keep.ToArray()) == ",usv|akt|abc|d;e", "never-change list: words with the comma key stay whole");
        foreach (IntPtr hkl in Win32.Layouts())
            foreach (IntPtr other in Win32.Layouts())
                if (hkl != other) check(LayoutLabel(hkl) != LayoutLabel(other), "keyboards have their own names: " + LayoutLabel(hkl) + ", " + LayoutLabel(other));

        IntPtr en = FindLayout("en"), he = FindLayout("he");
        if (en == IntPtr.Zero || he == IntPtr.Zero)
        {
            o.WriteLine("skip  English/Hebrew typing tests: both keyboard layouts must be installed");
            return fails;
        }
        Stroke[] akuo = KeysOf("akuo", en);
        check(TextOf(akuo, he) == shalom, "keys a-k-u-o on the Hebrew layout give shalom");
        // AZERTY sends VK_A from the key where QWERTY has Q; on Hebrew that key is '/', not shin.
        Stroke azertyA = KeysOf("a", en)[0];
        azertyA.Sc = KeysOf("q", en)[0].Sc;
        check(CharOf(azertyA, he) == '/', "keys are converted by position, so AZERTY and other layouts work");
        SelectionSelfTest(check, en, he);
        NiqqudSelfTest(check, he);
        // Shift on the Hebrew keyboard types English capitals: "Hello" typed there comes out as H + Hebrew letters.
        string hello = TextOf(KeysOf("Hello", en), he);
        check(hello != null && hello[0] == 'H' && hello.Substring(1) == TextOf(KeysOf("ello", en), he),
            "'Hello' typed on the Hebrew keyboard gives an English H and Hebrew letters");
        check(IsWrongLanguage(hello, LangOf(he), "Hello", LangOf(en)), "that is detected as English typed on Hebrew");
        check(IsWrongLanguage("akuo", LangOf(en), shalom, LangOf(he)), "'akuo' is detected as Hebrew typed on English");
        check(IsWrongLanguage(TextOf(KeysOf("i", en), he), LangOf(he), "i", LangOf(en)), "'i' typed on the Hebrew keyboard is caught");
        foreach (string w in new string[] { "hello", "api", "london", "json", "cmd" })
            check(!IsWrongLanguage(w, LangOf(en), TextOf(KeysOf(w, en), he), LangOf(he)), "'" + w + "' is left alone");
        foreach (string w in new string[] { "ah", "ms", "js", "mr", "vs", "pr", "ts", "as", "by", "uh", "pi", "tsk" })
            check(!IsWrongLanguage(TextOf(KeysOf(w, en), he), LangOf(he), w, LangOf(en)), "the Hebrew word or name on the keys '" + w + "' is left alone");
        foreach (string w in new string[] { "Di", "Jo", "Vi" })
            check(!IsWrongLanguage(w, LangOf(en), TextOf(KeysOf(w.ToLowerInvariant(), en), he), LangOf(he)), "the name '" + w + "' is left alone");
        check(IsWrongLanguage("jo", LangOf(en), TextOf(KeysOf("jo", en), he), LangOf(he)), "'jo' is caught as the Hebrew word for hot");
        RunCheck(check, he, en, TextOf(KeysOf("as", en), he) + " " + TextOf(KeysOf("hello", en), he), 0, "'as hello' typed on the Hebrew keyboard: 'as' is changed with hello");
        // Runs of words: { words as meant in Hebrew/English, expected first word to change (-1: none) }
        RunCheck(check, en, he, "do akuo", 0, "'do akuo': 'do' (gam) is changed together with shalom");
        RunCheck(check, en, he, "went to akuo", 2, "'went to akuo': 'to' stays English like 'went'");
        RunCheck(check, en, he, "akuo do", 0, "'akuo do': ambiguous 'do' after shalom is changed with it");
        RunCheck(check, en, he, "to do so", -1, "'to do so': all ambiguous, left alone");
        RunCheck(check, en, he, "hello world", -1, "'hello world' is left alone");
        RunCheck(check, en, he, "akuo tbh", 0, "'akuo tbh': 'tbh' (the Hebrew word for I) is changed with shalom");
        // Hebrew acronyms, given as typed on the English keyboard.
        Func<string, IntPtr, string> acronym = delegate(string keys, IntPtr hkl)
        {
            Stroke[] k = KeysOf(keys, en);
            for (int i = 0; i < k.Length; i++) if (IsQuote(keys[i])) k[i].Quote = keys[i];
            return TextOf(k, hkl);
        };
        string tzahal = "\u05E6\u05D4\"\u05DC";
        check(acronym("mv\"k", he) == tzahal, "keys m-v-quote-k on the Hebrew layout give the acronym Tzahal");
        foreach (string w in new string[] { "mv\"k", "s\"r", "g\"h", "trv\"c", ",b\"l", "MV\"K", "nbf\"kh,", "su\"ju,", "hu\"rho", "mv\"kh" })
            check(IsWrongLanguage(w, LangOf(en), acronym(w.ToLowerInvariant(), he), LangOf(he)), "'" + w + "' is caught as a Hebrew acronym");
        foreach (string w in new string[] { "said\"i", "hello\"", "hello\",", "dana\",", "dana\".", "mv\"kkk" })
            check(!IsWrongLanguage(w, LangOf(en), acronym(w, he), LangOf(he)), "'" + w + "' is not taken for a Hebrew acronym");
        IntPtr acronymRest;
        check(!IsWrongLanguage(tzahal, LangOf(he), "mv\"k", LangOf(en)) &&
            GluedMeant(KeysOf("mv\"k", en), he, tzahal, out acronymRest) == null, "an acronym typed on the Hebrew keyboard is left alone");
        // "hELLO": Caps Lock on, Shift held for the first letter.
        Stroke[] slip = KeysOf("hello", en);
        for (int i = 0; i < slip.Length; i++) slip[i].Caps = true;
        slip[0].Shift = true;
        check(IsCapsLockSlip(slip, "hELLO") && SwapCase("hELLO") == "Hello", "'hELLO' is a Caps Lock slip, fixed to 'Hello'");
        check(!IsCapsLockSlip(KeysOf("Hello", en), "Hello"), "'Hello' typed normally is not a Caps Lock slip");
        slip[0].Shift = false;
        check(!IsCapsLockSlip(slip, "HELLO"), "'HELLO' typed with Caps Lock on purpose is left alone");
        // "AKUO": Caps Lock on, English keyboard, Hebrew meant. Read without Caps Lock, the keys are shalom.
        Stroke[] capsAkuo = KeysOf("akuo", en);
        for (int i = 0; i < capsAkuo.Length; i++) capsAkuo[i].Caps = true;
        check(TextOf(WithoutCaps(capsAkuo), he) == shalom && IsWrongLanguage(TextOf(capsAkuo, en), LangOf(en), shalom, LangOf(he)),
            "'AKUO' typed with Caps Lock on is caught as shalom");
        Stroke[] capsOnHebrew = KeysOf("akuo", en);   // the same keys, typed with the Hebrew keyboard
        for (int i = 0; i < capsOnHebrew.Length; i++) capsOnHebrew[i].Caps = true;
        string typedOnHebrew = TextOf(capsOnHebrew, he);
        check(typedOnHebrew == shalom || CapsLockMeant(capsOnHebrew, he, typedOnHebrew) == shalom,
            "'AKUO' typed on the Hebrew keyboard with Caps Lock on is fixed to shalom");
        check(CapsLockMeant(capsAkuo, en, "AKUO") == null && CapsLockMeant(KeysOf("HELLO", en), en, "HELLO") == null,
            "on the English keyboard, Caps Lock only changes case, so nothing to fix there");
        if (Speller.Check("en-US", "hello") != null)
            check(IsWord("en-US", "API") == true && IsWord("en-US", "HELLO") == true && IsWord("en-US", "AKUO") == false,
                "words in capitals: 'API' and 'HELLO' are English, 'AKUO' isn't");
        check(IsWrongLanguage("vh", LangOf(en), TextOf(KeysOf("vh", en), he), LangOf(he)), "'vh' is caught as the Hebrew greeting hei");
        // An English word with a Hebrew prefix or ending, all typed on the Hebrew keyboard: only the English part changes.
        // Given the keys as on the English keyboard.
        Func<string, string> glued = delegate(string keys)
        {
            IntPtr ignored;
            return GluedMeant(KeysOf(keys, en), he, TextOf(KeysOf(keys, en), he), out ignored);
        };
        string hei = "ה", im = "ים";
        // Needs the Hebrew dictionary: by letter statistics alone, 'server' on the Hebrew keys could be Hebrew.
        if (Speller.Check("he-IL", shalom) == true)
        {
            check(glued("vserver") == hei + "server", "'hserver' (the server) typed on the Hebrew keyboard: the prefix stays, 'server' is fixed");
            check(glued("serverho") == "server" + im, "'serverim' (servers): the ending stays, 'server' is fixed");
            check(glued("vserverho") == hei + "server" + im, "'hserverim' (the servers): prefix and ending stay");
            if (IsWord("en-US", "webserver") == true)
                check(glued("vwebserver") == hei + "webserver", "'hwebserver' (the webserver) is fixed too");
        }
        IntPtr restLayout;
        check(glued("akuo") == null && GluedMeant(KeysOf("hello", en), en, "hello", out restLayout) == null,
            "Hebrew words and English words are not split into a prefix, word and ending");
        List<string> split = new List<string>();
        foreach (string w in LetterStats.Samples("he"))
        {
            Stroke[] keys = KeysOf(w, he);
            if (keys != null && GluedMeant(keys, he, w, out restLayout) != null) split.Add(w);
        }
        check(split.Count == 0, "common Hebrew words are left whole" + (split.Count > 0 ? ": split " + string.Join(" ", split.ToArray()) : ""));
        // Slang missing from the dictionary: once in My words, it's fixed when typed on the wrong keyboard.
        string slang = TextOf(KeysOf("dfdfd", en), he);
        bool fixedBefore = IsWrongLanguage("dfdfd", LangOf(en), slang, LangOf(he));
        myWords.Add(slang);
        check(!fixedBefore && IsWrongLanguage("dfdfd", LangOf(en), slang, LangOf(he)) && !IsWrongLanguage(slang, LangOf(he), "dfdfd", LangOf(en)),
            "a made-up Hebrew word in My words is fixed when typed on the English keyboard");
        myWords.Remove(slang);
        CrossCheck(o, check, "he", he, en);
        CrossCheck(o, check, "en", en, he);
        return fails;
    }

    // `text` is typed on `typedHkl`; FixStart must say which word the fix starts at.
    static void RunCheck(Action<bool, string> check, IntPtr typedHkl, IntPtr otherHkl, string text, int expected, string what)
    {
        string[] typed = text.Split(' ');
        string[] meant = new string[typed.Length];
        for (int i = 0; i < typed.Length; i++) meant[i] = TextOf(KeysOf(typed[i], typedHkl), otherHkl);
        check(FixStart(typed, LangOf(typedHkl), meant, LangOf(otherHkl)) == expected, what);
    }

    // Common words of `lang` typed with the other layout must be detected.
    static void CrossCheck(TextWriter o, Action<bool, string> check, string lang, IntPtr meantHkl, IntPtr typedHkl)
    {
        int found = 0, total = 0;
        foreach (string w in LetterStats.Samples(lang))
        {
            Stroke[] keys = KeysOf(w, meantHkl);
            if (keys == null) continue;
            total++;
            if (IsWrongLanguage(TextOf(keys, typedHkl), LangOf(typedHkl), w, LangOf(meantHkl))) found++;
        }
        check(found >= total * 7 / 10, lang + " words typed on the wrong layout detected: " + found + "/" + total);
    }

    static IntPtr FindLayout(string twoLetter)
    {
        foreach (IntPtr hkl in Win32.Layouts())
            if (TwoLetter(LangOf(hkl)) == twoLetter) return hkl;
        return IntPtr.Zero;
    }

    static Stroke[] KeysOf(string text, IntPtr hkl)
    {
        Stroke[] keys = new Stroke[text.Length];
        for (int i = 0; i < text.Length; i++)
        {
            short r = Win32.VkKeyScanEx(text[i], hkl);
            if (r == -1) return null;
            keys[i].Vk = (uint)(r & 0xFF);
            keys[i].Sc = Win32.MapVirtualKeyEx(keys[i].Vk, 0, hkl);
            keys[i].Shift = (r & 0x100) != 0;
            keys[i].AltGr = (r & 0x600) == 0x600;
        }
        return keys;
    }
}
