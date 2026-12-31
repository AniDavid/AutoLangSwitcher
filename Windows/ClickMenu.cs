using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

// Ctrl + right-click in any program: this app's own menu, at the pointer, for that program. A plain right-click, or one with
// other keys held, is never touched. The mouse hook exists only while the tick box on the General tab is on.
partial class AutoLangSwitcherContext
{
    bool clickMenuOn = true;
    Win32.LowLevelProc clickMenuProc;   // kept in a field so the GC does not collect it
    IntPtr clickMenuHook = IntPtr.Zero;
    readonly ClickGate clickGate = new ClickGate();
    ContextMenuStrip clickMenu;         // the last one opened
    Action refreshSettings;             // reloads the tab shown in the Settings window; null while it is closed

    bool ClickMenuOpen { get { return clickMenu != null && clickMenu.Visible; } }

    // ---------------------------------------------------------------- Setting and hook
    void LoadClickMenu()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(SettingsKey))
                if (k != null) clickMenuOn = Convert.ToInt32(k.GetValue("ClickMenu", 1)) == 1;
        }
        catch (Exception ex) { Log("could not read the Ctrl + right-click setting: " + ex.Message); }
        HookClickMenu();
    }

    void SetClickMenu(bool on)
    {
        clickMenuOn = on;
        try
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(SettingsKey))
                k.SetValue("ClickMenu", on ? 1 : 0, RegistryValueKind.DWord);
        }
        catch (Exception ex) { Log("could not save the Ctrl + right-click setting: " + ex.Message); }
        HookClickMenu();
    }

    // Starts the hook, stops it, or starts it again: the hook set last is asked first, and this one must be asked before
    // smart switch's, which forgets the fix that can be undone on every click it sees.
    void HookClickMenu()
    {
        StopClickMenu();
        if (!clickMenuOn) return;
        clickMenuProc = OnClickMenuHook;
        clickMenuHook = Win32.SetWindowsHookEx(Win32.WH_MOUSE_LL, clickMenuProc, Win32.GetModuleHandle(null), 0);
        if (clickMenuHook == IntPtr.Zero) Log("Ctrl + right-click menu FAILED to start (error " + Marshal.GetLastWin32Error() + ")");
    }

    void StopClickMenu()
    {
        if (clickMenuHook != IntPtr.Zero) Win32.UnhookWindowsHookEx(clickMenuHook);
        clickMenuHook = IntPtr.Zero;
    }

    IntPtr OnClickMenuHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            int msg = wParam.ToInt32();
            if (nCode >= 0 && msg == 0x204)   // right button down
            {
                bool other = paused || Win32.IsDown(0x10) || Win32.IsDown(0x12) || Win32.IsDown(0x5B) || Win32.IsDown(0x5C);
                if (clickGate.Down(Win32.IsDown(0x11), other, HasClickMenu)) return (IntPtr)1;
            }
            else if (nCode >= 0 && msg == 0x205 && clickGate.Up())   // right button up
            {
                ui.Post(delegate { ShowClickMenu(); }, null);
                return (IntPtr)1;
            }
        }
        catch { /* never let a hook callback crash the app */ }
        return Win32.CallNextHookEx(clickMenuHook, nCode, wParam, lParam);
    }

    // Decides which clicks are this app's. No Windows calls, so the self-test can run it.
    class ClickGate
    {
        bool held;   // the button went down for the menu: its release is kept from the program too

        // Returns true to keep the click from the program. `usable` is only asked for a click with Ctrl alone.
        public bool Down(bool ctrl, bool other, Func<bool> usable)
        {
            held = ctrl && !other && usable();
            return held;
        }

        public bool Up()
        {
            bool was = held;
            held = false;
            return was;
        }
    }

    static IntPtr RootAtPointer()
    {
        Point at = Cursor.Position;   // not the hook's own point, which isn't scaled like this program's windows
        return Win32.RootAt(at.X, at.Y);
    }

    // Is the pointer over a program's window: not the taskbar, the desktop, or this app?
    bool HasClickMenu()
    {
        IntPtr root = RootAtPointer();
        if (root == IntPtr.Zero || IsIgnored(root)) return false;
        string exe = Win32.ResolveExe(root);
        return exe != null && (exe != "explorer.exe" || Win32.ClassNameOf(root) == "CabinetWClass");
    }

    // ---------------------------------------------------------------- The menu
    void ShowClickMenu()
    {
        IntPtr root = RootAtPointer();
        if (Win32.RootOf(Win32.GetForegroundWindow()) != root) Win32.BringToFront(root);
        IntPtr hwnd = Win32.GetForegroundWindow();   // a dialog, when the clicked window has one open
        OnForeground(hwnd);
        if (Win32.RootOf(hwnd) != curHwnd || curApp == null) return;

        if (clickMenu != null) clickMenu.Dispose();
        ContextMenuStrip menu = clickMenu = MakeClickMenu(hwnd);
        menu.Closed += delegate(object sender, ToolStripDropDownClosedEventArgs e)
        {
            // After a click elsewhere, the window clicked keeps the focus.
            if (e.CloseReason != ToolStripDropDownCloseReason.ItemClicked && e.CloseReason != ToolStripDropDownCloseReason.Keyboard) return;
            // Posted: the item's own action comes first, and may have opened Settings.
            ui.Post(delegate { if (Form.ActiveForm == null && Win32.GetForegroundWindow() != hwnd) Win32.BringToFront(hwnd); }, null);
        };
        menu.Show(Cursor.Position);
        Win32.BringToFront(menu.Handle);   // so that Esc, the arrow keys and a click outside work
        menu.Focus();
    }

    ContextMenuStrip MakeClickMenu(IntPtr hwnd)
    {
        ContextMenuStrip menu = new ContextMenuStrip();
        // Reading the selection means Ctrl+C, which stops the running command in a terminal: not where smart switch is off.
        bool off = IsOffIn(hwnd);
        LastFix undo = lastFix != null && lastFix.Hwnd == hwnd ? lastFix : null;
        ToolStripMenuItem undoItem;
        if (undo != null)
            undoItem = new ToolStripMenuItem("Undo fix: put \"" + Shorten(undo.Back).Replace("&", "&&") + "\" back", null,
                delegate { WhenInFront(hwnd, delegate { UndoFromMenu(undo); }); });
        else
            undoItem = new ToolStripMenuItem("Undo fix of the selected word", null,
                delegate { WhenInFront(hwnd, delegate { WithSafety(hwnd, delegate(bool safe) { UndoSelected(hwnd, safe); }); }); });
        undoItem.Enabled = undo != null || (recentFixes.Count > 0 && !off);
        menu.Items.Add(undoItem);

        ToolStripMenuItem fixItem = new ToolStripMenuItem("Fix selected text", null,
            delegate { WhenInFront(hwnd, delegate { WithSafety(hwnd, delegate(bool safe) { FixSelection(hwnd, safe, false); }); }); });
        ToolStripMenuItem addItem = new ToolStripMenuItem("Add selected word to My words", null,
            delegate { WhenInFront(hwnd, delegate { WithSafety(hwnd, delegate(bool safe) { AddSelectedWord(hwnd, safe); }); }); });
        fixItem.Enabled = addItem.Enabled = !off;
        menu.Items.Add(fixItem);
        menu.Items.Add(addItem);
        menu.Items.Add(new ToolStripSeparator());

        ToolStripMenuItem langs = new ToolStripMenuItem("Switch language");
        IntPtr now = expected != IntPtr.Zero ? expected : Win32.LayoutOf(hwnd);
        foreach (IntPtr hkl in Win32.Layouts())
        {
            IntPtr choice = hkl;
            ToolStripMenuItem item = new ToolStripMenuItem(LayoutLabel(hkl), null, delegate { WhenInFront(hwnd, delegate { SwitchFromMenu(hwnd, choice); }); });
            item.Checked = hkl == now;
            langs.DropDownItems.Add(item);
        }
        menu.Items.Add(langs);

        string key = curSite ?? curApp;
        ToolStripMenuItem here = new ToolStripMenuItem(DisplayName(key).Replace("&", "&&"));
        here.DropDown = AppMenu(new List<string> { key }, Browsers.IsSite(key), delegate { if (refreshSettings != null) refreshSettings(); });
        menu.Items.Add(here);
        menu.Items.Add(AppKeysMenu());
        return menu;
    }

    static string Shorten(string text)
    {
        text = text.Trim();
        return text.Length > 30 ? text.Substring(0, 30) + "..." : text;
    }

    // ---------------------------------------------------------------- What the items do
    // Runs `then` once the program has the focus back, or not at all.
    void WhenInFront(IntPtr hwnd, Action then)
    {
        int start = Environment.TickCount;
        Timer wait = new Timer();
        wait.Interval = 30;
        wait.Tick += delegate
        {
            bool front = Win32.GetForegroundWindow() == hwnd;
            if (!front && Environment.TickCount - start < 500) return;
            wait.Stop();
            wait.Dispose();
            if (front) then();
            else Log("menu: " + curApp + " did not get the focus back, nothing done");
        };
        wait.Start();
    }

    // `then` gets false in a password field, whose text must not be read.
    void WithSafety(IntPtr hwnd, Action<bool> then)
    {
        System.Threading.Tasks.Task<bool> field = InPasswordField(hwnd);
        WhenKnown(field, delegate { then(IsSafe(field)); });
    }

    // The last fix made, and what was typed after it. It can be undone as long as the text before the cursor is known to end
    // with both: a click, Enter, an arrow or a shortcut in that window ends it.
    class LastFix
    {
        public const int Most = 200;   // characters to erase and type again
        public readonly IntPtr Hwnd, BackLayout;
        public readonly string Back, Text;   // the words as they were, and as fixed
        public readonly bool Learn;          // made by itself: undone words go on the never-change list
        public string After = "";

        public LastFix(IntPtr hwnd, string back, string text, IntPtr backLayout, bool learn)
        {
            Hwnd = hwnd;
            Back = back;
            Text = text;
            BackLayout = backLayout;
            Learn = learn;
        }

        // A key typed after it ('\b' for Backspace, '\0' for one that types nothing). False: the text isn't known any more.
        public bool Typed(char c)
        {
            if (c == '\b')
            {
                if (After == "") return false;
                After = After.Substring(0, After.Length - 1);
                return true;
            }
            if (char.IsControl(c) || After.Length >= Most) return false;
            After += c;
            return true;
        }
    }

    // Called for every key the user presses, except Shift, Ctrl and the like.
    void TrackLastFix(uint vk, uint sc)
    {
        IntPtr fg = Win32.GetForegroundWindow();
        if (lastFix == null || fg != lastFix.Hwnd) return;
        bool ctrl = Win32.IsDown(0x11), alt = Win32.IsDown(0x12), altGr = Win32.IsDown(0xA5);
        if (vk == 0x09 && alt && !ctrl) return;   // Alt+Tab
        char c = Win32.IsDown(0x5B) || Win32.IsDown(0x5C) || (!altGr && (ctrl || alt)) ? '\0' :
            vk == VK_BACK ? '\b' : vk == VK_SPACE ? ' ' :
            Win32.CharOf(vk, sc, Win32.IsDown(0x10), altGr, Control.IsKeyLocked(Keys.CapsLock), Win32.LayoutOf(fg));
        if (!lastFix.Typed(c)) lastFix = null;
    }

    void UndoFromMenu(LastFix fix)
    {
        if (fix == null || lastFix != fix) return;   // clicked meanwhile
        lastFix = null;
        fixText = null;
        keyCount++;   // also cancels a word check still waiting to run
        EndRun();
        int error;
        // After typing on, the language in use now is the right one.
        if (fix.After == "") Win32.RequestLayout(fix.Hwnd, fix.BackLayout, out error);
        Win32.Retype(fix.Text.Length + fix.After.Length, fix.Back + fix.After);
        if (fix.Learn) NeverChange(fix.Back);
        Log("smart switch " + curExe + ": fix undone from the menu" + (fix.Learn ? ", those words are on the never-change list now" : ""));
    }

    void NeverChange(string words)
    {
        keepWords.UnionWith(KeepWordsOf(words));
        SaveKeepWords();
        if (refreshSettings != null) refreshSettings();
    }

    void RememberFix(LastFix fix)
    {
        recentFixes.Insert(0, fix);
        if (recentFixes.Count > 50) recentFixes.RemoveAt(50);
    }

    // It isn't known where the last fix is (a click, another window...): the user has selected the word to put back.
    void UndoSelected(IntPtr hwnd, bool safe)
    {
        if (!safe || Win32.GetForegroundWindow() != hwnd) return;
        CopySelection(delegate(string text, DataObject saved, Action restore)
        {
            bool learn;
            string back = Unfixed(recentFixes, text ?? "", out learn);
            if (back == null || Win32.GetForegroundWindow() != hwnd)
            {
                restore();
                if (back == null) Note("Select a word that was fixed (double-click it), then choose Undo fix.");
                return;
            }
            if (!PasteOver(back, saved)) return;
            if (learn) NeverChange(back);
            Log("smart switch " + curExe + ": fix of the selected text undone from the menu" + (learn ? ", those words are on the never-change list now" : ""));
        });
    }

    // What a fixed text, or one word of it, was before; null if it isn't one. Spaces around it stay (Word selects the one after).
    static string Unfixed(List<LastFix> fixes, string selected, out bool learn)
    {
        learn = false;
        string text = selected.Trim();
        if (text == "") return null;
        foreach (LastFix fix in fixes)
        {
            string back = fix.Text.Trim() == text ? fix.Back.Trim() : null;
            string[] now = fix.Text.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string[] before = fix.Back.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; back == null && i < now.Length && now.Length == before.Length; i++)
            {
                string bare = now[i].TrimEnd(WordEnders.ToCharArray()), ender = now[i].Substring(bare.Length);
                if (now[i] == text) back = before[i];
                else if (bare == text && before[i].EndsWith(ender)) back = before[i].Substring(0, before[i].Length - ender.Length);
            }
            if (back == null) continue;
            learn = fix.Learn;
            int start = selected.IndexOf(text);
            return selected.Substring(0, start) + back + selected.Substring(start + text.Length);
        }
        return null;
    }

    // The language picked is the user's choice: Poll remembers it like any other switch.
    void SwitchFromMenu(IntPtr hwnd, IntPtr hkl)
    {
        expected = IntPtr.Zero;   // an automatic switch still being checked must not undo it
        failedLayout = IntPtr.Zero;
        ignoreUntil = Environment.TickCount + 300;   // not before the program has switched
        int error;
        if (!Win32.RequestLayout(hwnd, hkl, out error)) Log("menu: PostMessage failed (error " + error + ")");
    }

    void AddSelectedWord(IntPtr hwnd, bool safe)
    {
        if (!safe || Win32.GetForegroundWindow() != hwnd) return;
        CopySelection(delegate(string text, DataObject saved, Action restore)
        {
            restore();
            string word = OneWord(text);
            if (word == null) { Note("Select one word first, then choose Add selected word."); return; }
            bool added = myWords.Add(word);
            if (added) SaveMyWords();
            if (refreshSettings != null) refreshSettings();
            Note("\"" + word + "\" " + (added ? "was added to My words." : "is already in My words."));
        });
    }

    // The single word in a selection, without the punctuation around it; null for none, or more than one.
    static string OneWord(string text)
    {
        string word = (text ?? "").Trim((WordEnders + " \t\r\n\u00A0\"()\u200E\u200F").ToCharArray());
        if (word.Length == 0 || word.Length > 50 || word.IndexOf(',') >= 0) return null;   // My words is split at commas
        bool letter = false;
        foreach (char c in word)
        {
            if (char.IsWhiteSpace(c)) return null;
            letter |= char.IsLetter(c);
        }
        return letter ? word : null;
    }

    bool noteBalloon;   // the balloon on screen only tells something: a click on it does nothing

    void Note(string text)
    {
        updateBalloon = false;
        noteBalloon = true;
        tray.ShowBalloonTip(4000, Title, text, ToolTipIcon.Info);
    }

    static void ClickMenuSelfTest(Action<bool, string> check)
    {
        ClickGate g = new ClickGate();
        Func<bool> yes = delegate { return true; }, no = delegate { return false; };
        check(g.Down(true, false, yes) && g.Up() && !g.Up(), "menu: Ctrl + right-click opens it once, and the program sees neither press nor release");
        check(!g.Down(false, false, yes) && !g.Up(), "menu: a plain right-click is left alone");
        check(!g.Down(true, true, yes) && !g.Up(), "menu: with Shift, Alt or Windows held, or paused, the click is left alone");
        check(!g.Down(true, false, no) && !g.Up(), "menu: a click on the taskbar or desktop is left alone");
        check(!g.Down(false, false, delegate { throw new Exception(); }), "menu: a plain right-click doesn't even look at the window");
        string shai = "\u05E9\u05D9", tsahal = "\u05E6\u05D4\"\u05DC";
        check(OneWord(shai + ", ") == shai && OneWord("(hello).") == "hello" && OneWord(tsahal) == tsahal, "menu: the selected word, without the punctuation around it");
        check(OneWord(null) == null && OneWord("") == null && OneWord("two words") == null && OneWord("a,b") == null && OneWord("123") == null,
            "menu: nothing, several words or a number is not a word to add");
        LastFix fix = new LastFix(IntPtr.Zero, "akuo ", "x ", IntPtr.Zero, true);
        bool known = fix.Typed('a') && fix.Typed('b') && fix.Typed('\b') && fix.Typed(' ');
        check(known && fix.After == "a ", "undo: what was typed after the fix is kept, Backspace too");
        check(!fix.Typed('\r') && !fix.Typed('\0') && !new LastFix(IntPtr.Zero, "a", "b", IntPtr.Zero, true).Typed('\b'),
            "undo: not after Enter, an arrow, or erasing into the fixed word");
        bool learn;
        List<LastFix> fixes = new List<LastFix> { new LastFix(IntPtr.Zero, "vhh akuo, ", "HI SHALOM, ", IntPtr.Zero, true), new LastFix(IntPtr.Zero, "ch, ", "BYT ", IntPtr.Zero, false) };
        check(Unfixed(fixes, "SHALOM", out learn) == "akuo" && learn && Unfixed(fixes, "HI ", out learn) == "vhh " &&
            Unfixed(fixes, "HI SHALOM,", out learn) == "vhh akuo,", "undo: a selected word that was fixed becomes what was typed");
        check(Unfixed(fixes, "BYT", out learn) == "ch," && !learn && Unfixed(fixes, "other", out learn) == null && Unfixed(fixes, " ", out learn) == null,
            "undo: a comma key that was a letter comes back, and other words are left alone");
        HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "kept", "removed", "added" };
        string[] shown = { "kept", "removed" };
        check(string.Join(" ", AddedSince(set, shown).ToArray()) == "added", "My words: a word added while the Words tab is open isn't lost");
    }
}
