using System;
using System.Windows.Forms;

// The fix key with text selected (and nothing just typed): the selection is changed to the other keyboard
// language, as if its keys had been typed there. The text is read with Ctrl+C and put back with Ctrl+V; the
// clipboard's own content is restored afterwards. Nothing selected: the key goes on to the program as usual.
partial class AutoLangSwitcherContext
{
    // `safe`: not in a password field. `pressed`: with the fix key, which goes on to the program when nothing is selected.
    void FixSelection(IntPtr hwnd, bool safe, bool pressed = true)
    {
        FixKey key = FixKeys[fixKey];
        string how = pressed ? FixKeyName + " pressed" : "menu";
        if (Win32.GetForegroundWindow() != hwnd || !safe)
        {
            if (pressed) Win32.Tap(key.Vk, key.CtrlShift);
            return;
        }
        CopySelection(delegate(string text, DataObject saved, Action restore)
        {
            IntPtr from = IntPtr.Zero, to = IntPtr.Zero;
            string changed = string.IsNullOrEmpty(text) ? null : ConvertSelection(text, Win32.LayoutOf(hwnd), out from, out to);
            if (changed == null || Win32.GetForegroundWindow() != hwnd)
            {
                restore();
                if (!string.IsNullOrEmpty(text)) Log("smart switch " + curExe + ": " + how + ", nothing in the selected text to change");
                else if (pressed) Win32.Tap(key.Vk, key.CtrlShift);   // nothing selected
                return;
            }
            if (!PasteFix(hwnd, text, changed, saved, true)) return;
            int error;
            Win32.RequestLayout(hwnd, to, out error);   // carry on typing in the language the text is in now
            Log("smart switch " + curExe + ": " + how + ", selected text (" + text.Length + " characters) changed to " + Win32.LayoutName(to));
        });
    }

    // PasteOver, for a change that Undo fix in the menu can take back. `remember`: also later, with the word selected.
    bool PasteFix(IntPtr hwnd, string text, string changed, DataObject saved, bool remember)
    {
        if (!PasteOver(changed, saved)) return false;
        // Undone by erasing: not over line breaks, where programs differ, and only while the typing is followed.
        LastFix made = new LastFix(hwnd, text, changed, Win32.LayoutOf(hwnd));
        bool simple = text.Length <= LastFix.Most && text.IndexOfAny(new char[] { '\r', '\n', '\t' }) < 0;
        if (simple && remember) RememberFix(made);
        lastFix = simple && keyHook != IntPtr.Zero ? made : null;
        return true;
    }

    // Puts `text` in the place of the selection with Ctrl+V, then `saved` back on the clipboard. False if it couldn't.
    bool PasteOver(string text, DataObject saved)
    {
        try { Clipboard.SetText(text); }
        catch (Exception ex)
        {
            Log("smart switch " + curExe + ": could not use the clipboard: " + ex.Message);
            RestoreClipboard(saved);
            return false;
        }
        uint ours = Win32.GetClipboardSequenceNumber();
        Win32.CtrlKey(0x56);   // Ctrl+V
        Timer later = new Timer();
        later.Interval = 500;   // after the program has pasted
        later.Tick += delegate
        {
            later.Stop();
            later.Dispose();
            if (Win32.GetClipboardSequenceNumber() == ours) RestoreClipboard(saved);   // else something newer was copied
        };
        later.Start();
        return true;
    }

    // Reads the selected text with Ctrl+C: null when nothing is selected. `then` also gets the clipboard as it was, and
    // an action that puts it back.
    void CopySelection(Action<string, DataObject, Action> then)
    {
        DataObject saved = SaveClipboard();
        if (saved == null)
        {
            Log("smart switch " + curExe + ": the clipboard is in use by another program, selected text left alone");
            return;
        }
        uint seq = Win32.GetClipboardSequenceNumber();
        Win32.CtrlKey(0x43);   // Ctrl+C
        int start = Environment.TickCount;
        Timer wait = new Timer();
        wait.Interval = 30;
        wait.Tick += delegate
        {
            string text = null;
            if (Win32.GetClipboardSequenceNumber() != seq)
                try { if (Clipboard.ContainsText()) text = Clipboard.GetText(); } catch { }
            if (text == null && Environment.TickCount - start < 500) return;   // the program hasn't copied yet
            wait.Stop();
            wait.Dispose();
            then(text, saved, delegate { if (Win32.GetClipboardSequenceNumber() != seq) RestoreClipboard(saved); });
        };
        wait.Start();
    }

    // A copy of every format on the clipboard that can be read (text, pictures, files...). Null if it can't be opened.
    static DataObject SaveClipboard()
    {
        DataObject saved = new DataObject();
        try
        {
            IDataObject d = Clipboard.GetDataObject();
            if (d != null)
                foreach (string f in d.GetFormats(false))
                    try
                    {
                        object o = d.GetData(f, false);
                        if (o != null) saved.SetData(f, false, o);
                    }
                    catch { }
        }
        catch { return null; }
        return saved;
    }

    static void RestoreClipboard(DataObject saved)
    {
        try
        {
            if (saved.GetFormats().Length > 0) Clipboard.SetDataObject(saved, true, 5, 50);
            else Clipboard.Clear();
        }
        catch { }
    }

    // The text as it comes out when its keys are typed on another installed layout. `from` is the layout that can
    // type most of its letters (the window's own on a tie); `to` the one giving the most real words. Null if
    // nothing changes.
    static string ConvertSelection(string text, IntPtr current, out IntPtr from, out IntPtr to)
    {
        from = to = IntPtr.Zero;
        IntPtr[] layouts = Win32.Layouts();
        int most = 0;
        foreach (IntPtr hkl in layouts)
        {
            int n = 0;
            foreach (char c in text.Length > 1000 ? text.Substring(0, 1000) : text) if (char.IsLetter(c) && KeyOf(c, hkl) != null) n++;
            if (n > most || (n == most && n > 0 && hkl == current)) { most = n; from = hkl; }
        }
        if (most == 0) return null;
        string best = null;
        int bestWords = -1;
        foreach (IntPtr hkl in layouts)
        {
            if (LangOf(hkl) == LangOf(from)) continue;
            string t = TypedOn(text, from, hkl);
            int words = 0, left = 50;   // the first words tell the language; a long text would take seconds
            foreach (string w in t.Split(new char[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                if (left-- <= 0) break;
                else if (IsWord(LangOf(hkl), w.Trim(WordEnders.ToCharArray())) == true) words++;
            if (words > bestWords) { best = t; bestWords = words; to = hkl; }
        }
        return best == null || best == text ? null : best;
    }

    static string TypedOn(string text, IntPtr from, IntPtr to)
    {
        // Niqqud marks have no place on the letters of another language.
        if (TwoLetter(LangOf(from)) == "he") text = string.Concat(Array.FindAll(text.ToCharArray(), delegate(char c) { return !IsNiqqud(c); }));
        char[] result = text.ToCharArray();
        for (int i = 0; i < result.Length; i++)
        {
            if (char.IsWhiteSpace(result[i])) continue;
            Stroke? k = KeyOf(result[i], from);
            if (k == null) continue;   // not on that keyboard: kept as it is
            char c = CharOf(k.Value, to);
            if (c != '\0') result[i] = c;
        }
        return new string(result);
    }

    // The key (and Shift or AltGr) that types `c` on a layout, or null.
    static Stroke? KeyOf(char c, IntPtr hkl)
    {
        Stroke[] keys = KeysOf(c.ToString(), hkl);
        if (keys == null || CharOf(keys[0], hkl) != c) return null;
        return keys[0];
    }

    static void SelectionSelfTest(Action<bool, string> check, IntPtr en, IntPtr he)
    {
        IntPtr from, to;
        string shalom = "\u05E9\u05DC\u05D5\u05DD";
        check(ConvertSelection("akuo", en, out from, out to) == shalom && to == he, "selected 'akuo' becomes shalom");
        string meant = ConvertSelection("hello world", en, out from, out to);
        check(meant != null && ConvertSelection(meant, he, out from, out to) == "hello world" && to == en,
            "selected English typed on the Hebrew keyboard becomes English again");
        check(ConvertSelection("akuo\r\n\takuo", he, out from, out to) == shalom + "\r\n\t" + shalom,
            "line breaks and tabs are kept, and the layout is found from the letters");
        check(ConvertSelection("\u05D9\u05E7\u05B8\u05DA\u05BC\u05DA\u05DD", he, out from, out to) == "hello", "niqqud marks are dropped when the selection becomes English");
        check(ConvertSelection("123 !?", en, out from, out to) == null, "a selection without letters is left alone");
    }
}
