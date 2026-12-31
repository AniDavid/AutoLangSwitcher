using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

// Niqqud chart: hold Alt on a Hebrew keyboard and a chart shows every niqqud mark and its key. With Right Alt Windows itself
// types the marks (after the letter). With Left Alt a key would be the program's shortcut, so while the chart is open this
// catches the chart's keys and types the marks: the keyboard hook exists only then. The program is told that Alt was let go
// as the chart opens, or it would show its menu or (Office) the ribbon's letters. A click types a mark with either Alt.
// The same chart, with Left Alt only, shows the vowel marks on Arabic keyboards (which have them on Shift) and on French
// ones the characters they can't type, such as É and œ (Right Alt types @ and # there).
partial class AutoLangSwitcherContext
{
    // The languages with a chart, the settings that turn each on, and the tick boxes' text.
    static readonly string[,] Charts = {
        { "he", "Niqqud", "Show the niqqud chart while Alt is held on the Hebrew keyboard" },
        { "ar", "ChartArabic", "Show the vowel marks chart while left Alt is held on the Arabic keyboard" },
        { "fr", "ChartFrench", "Show the chart of É, œ, «... while left Alt is held on the French keyboard" },
    };
    readonly HashSet<string> chartsOn = new HashSet<string>(new string[] { "he", "ar", "fr" });
    NiqqudChart niqqudChart;
    readonly Timer niqqudTimer = new Timer();
    readonly NiqqudHold niqqudHold = new NiqqudHold();
    List<NiqqudMark> niqqudMarks;    // the ones in the open chart
    Win32.LowLevelProc niqqudProc;   // kept in a field so the GC does not collect it
    IntPtr niqqudHook = IntPtr.Zero;
    uint niqqudKeyDown;              // scan code of the caught key still held down
    bool niqqudAlt;                  // Left Alt is held, as far as the user is concerned
    IntPtr niqqudFront, niqqudLayout;   // the window and keyboard the chart was opened for

    void LoadNiqqudSetting()
    {
        for (int i = 0; i < Charts.GetLength(0); i++)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(SettingsKey))
                    if (k != null && Convert.ToInt32(k.GetValue(Charts[i, 1], 1)) != 1) chartsOn.Remove(Charts[i, 0]);
            }
            catch (Exception ex) { Log("could not read the chart setting " + Charts[i, 1] + ": " + ex.Message); }
        }
        niqqudTimer.Interval = 50;
        niqqudTimer.Tick += delegate { NiqqudTick(); };
        niqqudTimer.Enabled = chartsOn.Count > 0;
    }

    void SetChart(int i, bool on)
    {
        if (on) chartsOn.Add(Charts[i, 0]);
        else chartsOn.Remove(Charts[i, 0]);
        try
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(SettingsKey))
                k.SetValue(Charts[i, 1], on ? 1 : 0, RegistryValueKind.DWord);
        }
        catch (Exception ex) { Log("could not save the chart setting " + Charts[i, 1] + ": " + ex.Message); }
        niqqudTimer.Enabled = chartsOn.Count > 0;
        if (!on) CloseNiqqud();
    }

    void CloseNiqqud()
    {
        if (niqqudHook != IntPtr.Zero) Win32.UnhookWindowsHookEx(niqqudHook);
        niqqudHook = IntPtr.Zero;
        if (niqqudChart != null) niqqudChart.Hide();
    }

    void NiqqudTick()
    {
        if (niqqudHook != IntPtr.Zero)
        {
            // Open with Left Alt. Another window (also the lock screen, where letting go of Alt isn't seen) closes it.
            IntPtr now = Win32.GetForegroundWindow();
            if (niqqudAlt && !paused && now == niqqudFront && Win32.LayoutOf(now) == niqqudLayout) return;
            niqqudHold.Close();
            CloseNiqqud();
            return;
        }
        bool left = !Win32.IsDown(0xA5) && Win32.IsDown(0xA4) && !Win32.IsDown(0x11);
        bool down = !paused && (left || Win32.IsDown(0xA5));
        IntPtr front = down ? Win32.GetForegroundWindow() : IntPtr.Zero;
        IntPtr hkl = down ? Win32.LayoutOf(front) : IntPtr.Zero;
        string lang = down ? TwoLetter(LangOf(hkl)) : "";
        bool open = niqqudHold.Tick(chartsOn.Contains(lang) && (left || lang == "he"), down && (AnyKeyDown() || (left && Win32.IsDown(0x10))), Environment.TickCount);
        bool shown = niqqudChart != null && niqqudChart.Visible;
        if (open == shown) return;
        if (!open) { CloseNiqqud(); return; }
        niqqudMarks = ChartMarks(hkl);
        if (niqqudMarks.Count == 0)   // the older Hebrew keyboard, or a French one that types them all
        {
            niqqudHold.Close();
            return;
        }
        if (niqqudChart == null)
        {
            niqqudChart = new NiqqudChart();
            niqqudChart.Picked += delegate(char mark)
            {
                Log("chart: mark clicked, typed into " + (Win32.ResolveExe(Win32.GetForegroundWindow()) ?? "?"));
                TypeNiqqud(mark);
            };
        }
        niqqudChart.SetMarks(niqqudMarks, lang != "fr");
        Rectangle caret, window;
        if (Win32.CaretRect(out caret) == null)
        {
            // No text cursor known (WhatsApp): near the bottom of the window, above where chat programs have their message box.
            if (!Win32.WindowRect(front, out window)) return;
            caret = new Rectangle(window.Left + window.Width / 2, window.Bottom - niqqudChart.Height - 120, 0, 0);
        }
        niqqudChart.Location = NiqqudPlace(caret, niqqudChart.Size, Screen.FromRectangle(caret).WorkingArea);
        if (left && !CatchNiqqudKeys(front, hkl)) return;
        niqqudChart.Show();
    }

    bool CatchNiqqudKeys(IntPtr front, IntPtr hkl)
    {
        niqqudKeyDown = 0;
        niqqudAlt = true;
        niqqudFront = front;
        niqqudLayout = hkl;
        niqqudProc = OnNiqqudHook;
        niqqudHook = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, niqqudProc, Win32.GetModuleHandle(null), 0);
        if (niqqudHook == IntPtr.Zero) Log("niqqud chart: left Alt FAILED to start");
        else if (Win32.IsDown(0xA4) && Win32.ReleaseAlt()) return true;
        niqqudHold.Close();   // let go just now
        CloseNiqqud();
        return false;
    }

    void TypeNiqqud(char mark)
    {
        Win32.Retype(0, mark.ToString());   // lets go of Right Alt first, which also closes the chart
        keyCount++;   // also cancels a word check still waiting to run
        fixText = null;
        lastFix = null;
        EndRun();
        marked = !char.IsPunctuation(mark);   // a word may start after «
    }

    IntPtr OnNiqqudHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0)
            {
                Win32.KBDLLHOOKSTRUCT k = (Win32.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Win32.KBDLLHOOKSTRUCT));
                bool up = (k.flags & 0x80) != 0;
                if (k.dwExtraInfo != Win32.Marker && OnNiqqudKey(k.vkCode, k.scanCode, (k.flags & 1) != 0, up)) return (IntPtr)1;
            }
        }
        catch { /* never let a hook callback crash the app */ }
        return Win32.CallNextHookEx(niqqudHook, nCode, wParam, lParam);
    }

    // A key while the chart is open with Left Alt. Returns true to keep it from the program.
    bool OnNiqqudKey(uint vk, uint sc, bool extended, bool up)
    {
        if (!niqqudAlt) return false;   // about to close
        if (vk == 0xA4)
        {
            if (up) niqqudAlt = false;
            return true;   // the program has been told already
        }
        if (up)
        {
            if (sc != niqqudKeyDown || sc == 0) return false;
            niqqudKeyDown = 0;
            return true;
        }
        if (IsModifier(vk)) return false;
        if (sc == niqqudKeyDown) return true;   // held down: one mark is enough
        bool shortcut = Win32.IsDown(0x11) || Win32.IsDown(0x5B) || Win32.IsDown(0x5C);
        char mark = shortcut ? '\0' : NiqqudOf(niqqudMarks, sc, Win32.IsDown(0x10));
        if (mark == '\0')
        {
            niqqudAlt = false;   // Alt+Tab, Alt+F4...: the program's key, with Alt held again
            return Win32.PressWithAlt(vk, sc, extended);
        }
        niqqudKeyDown = sc;
        TypeNiqqud(mark);
        return true;
    }

    static char NiqqudOf(List<NiqqudMark> marks, uint sc, bool shift)
    {
        // Arabic: Shift is how the keyboard itself types the mark; with Alt it isn't needed.
        foreach (NiqqudMark m in marks) if (m.Sc == sc && (m.Shift == shift || IsArabicMark(m.Mark))) return m.Mark;
        return '\0';
    }

    // Under the text cursor, or above it when there is no room below.
    static Point NiqqudPlace(Rectangle caret, Size size, Rectangle screen)
    {
        int y = caret.Bottom + 6;
        if (y + size.Height > screen.Bottom) y = caret.Top - size.Height - 6;
        return new Point(Math.Max(screen.Left, Math.Min(caret.Left - size.Width / 2, screen.Right - size.Width)), Math.Max(screen.Top, y));
    }

    // A key other than Shift, Ctrl, Alt and Caps Lock, or a mouse button.
    static bool AnyKeyDown()
    {
        for (int vk = 1; vk < 0xE7; vk++)
            if ((!IsModifier((uint)vk) || vk == 0x5B || vk == 0x5C) && Win32.IsDown(vk)) return true;
        return false;
    }

    // Hebrew niqqud and cantillation marks (not the maqaf and other punctuation between them).
    static bool IsNiqqud(char c)
    {
        return c >= '\u0591' && c <= '\u05C7' && CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark;
    }

    static bool IsArabicMark(char c)
    {
        return (c >= '\u064B' && c <= '\u0652') || c == '\u0670';
    }

    const string ArabicNames = "\u064Eفتحة|\u064Fضمة|\u0650كسرة|\u0652سكون|\u064Bتنوين فتح|\u064Cتنوين ضم|\u064Dتنوين كسر|\u0651شدة|\u0670ألف خنجرية";

    // The character, the one whose key types it in the chart, and its name.
    const string FrenchNames = "ÉéE aigu|ÈèE grave|ÀàA grave|ÇçC cédille|ÙùU grave|œoe dans l’o|ŒOe dans l’o|æae dans l’a|ÆAe dans l’a|«<ouvrant|»>fermant";

    // The chart of a keyboard; empty if it needs none.
    static List<NiqqudMark> ChartMarks(IntPtr hkl)
    {
        string lang = TwoLetter(LangOf(hkl));
        return lang == "he" ? NiqqudMarks(hkl) : lang == "ar" ? ReadMarks(hkl, false, IsArabicMark, ArabicNames) : lang == "fr" ? FrenchMarks(hkl) : new List<NiqqudMark>();
    }

    // Whether an installed keyboard of this language has a chart.
    static bool HasChart(string lang)
    {
        return Array.Exists(Win32.Layouts(), delegate(IntPtr hkl) { return TwoLetter(LangOf(hkl)) == lang && ChartMarks(hkl).Count > 0; });
    }

    // Only what the keyboard has no key for: the newer French keyboards type all of these themselves. Skipped too when
    // there is no key to put it on (Canadian: è is typed with an accent key, which also gives È).
    static List<NiqqudMark> FrenchMarks(IntPtr hkl)
    {
        List<NiqqudMark> marks = new List<NiqqudMark>();
        foreach (string s in FrenchNames.Split('|'))
        {
            Stroke? k = KeyOf(s[1], hkl);
            if (k == null || k.Value.AltGr || KeyOf(s[0], hkl) != null) continue;
            Stroke key = k.Value;
            marks.Add(new NiqqudMark { Mark = s[0], Name = s.Substring(2), Sc = key.Sc, Shift = key.Shift,
                Key = (key.Shift ? "Shift\n" : "") + KeyLabel(key.Vk, Win32.CharOf(key.Vk, key.Sc, false, false, false, hkl)) });
        }
        return marks;
    }

    // The marks in the chart's order, with their names. The key is usually the first letter of the name.
    const string NiqqudNames = "\u05B8קמץ|\u05B7פתח|\u05B5צירי|\u05B6סגול|\u05B4חיריק|\u05B9חולם|\u05BBקובוץ|\u05B0שווא|\u05BCדגש|" +
        "\u05C1שין ימנית|\u05C2שין שמאלית|\u05B2חטף פתח|\u05B1חטף סגול|\u05B3חטף קמץ|\u05BAחולם חסר|\u05C7קמץ קטן|\u05BDמתג|\u05BFרפה";

    static List<NiqqudMark> NiqqudMarks(IntPtr hkl)
    {
        List<NiqqudMark> marks = ReadMarks(hkl, true, IsNiqqud, NiqqudNames);
        if (marks.Count < 5) marks.Clear();   // the older Hebrew keyboard has a single one: not worth a chart
        return marks;
    }

    // The marks a keyboard types, alone or with Shift, and with or without Right Alt.
    static List<NiqqudMark> ReadMarks(IntPtr hkl, bool altGr, Predicate<char> isMark, string names)
    {
        Dictionary<char, NiqqudMark> keys = new Dictionary<char, NiqqudMark>();
        foreach (bool shift in new bool[] { false, true })
            for (uint sc = 2; sc <= 0x35; sc++)
            {
                uint vk = Win32.MapVirtualKeyEx(sc, 3, hkl);
                char c = vk == 0 ? '\0' : Win32.CharOf(vk, sc, shift, altGr, false, hkl);
                if (isMark(c) && !keys.ContainsKey(c))
                    keys[c] = new NiqqudMark { Mark = c, Sc = sc, Shift = shift, Key = (shift ? "Shift\n" : "") + KeyLabel(vk, Win32.CharOf(vk, sc, false, false, false, hkl)) };
            }
        List<NiqqudMark> marks = new List<NiqqudMark>();
        foreach (string s in names.Split('|'))
            if (keys.ContainsKey(s[0]))
            {
                keys[s[0]].Name = s.Substring(1);
                marks.Add(keys[s[0]]);
            }
        return marks;
    }

    // What is printed on the key: its letter, or else its English one (the Hebrew keyboard types "/" with Q).
    static string KeyLabel(uint vk, char typed)
    {
        if (char.IsLetter(typed)) return typed < 128 ? char.ToUpperInvariant(typed).ToString() : typed.ToString();
        if ((vk >= 'A' && vk <= 'Z') || (vk >= '0' && vk <= '9')) return ((char)vk).ToString();
        return vk == 0xDB ? "[" : vk == 0xDD ? "]" : vk == 0xDC ? "\\" : typed.ToString();   // [ and ] type each other
    }

    static void NiqqudSelfTest(Action<bool, string> check, IntPtr he)
    {
        NiqqudHold h = new NiqqudHold();
        check(!h.Tick(true, false, 0) && !h.Tick(true, false, 400) && h.Tick(true, false, 500) && h.Tick(true, true, 600) && !h.Tick(false, false, 700),
            "niqqud chart: opens after half a second of Right Alt, stays while marks are typed, closes on release");
        check(!h.Tick(true, false, 1000) && !h.Tick(true, true, 1200) && !h.Tick(true, false, 2000) && !h.Tick(false, false, 2100) &&
            !h.Tick(true, false, 2200) && h.Tick(true, false, 2700), "niqqud chart: a key pressed quickly keeps it closed until Right Alt is released");
        h.Close();
        check(!h.Tick(true, false, 3500) && !h.Tick(false, false, 3600) && !h.Tick(true, false, 3700) && h.Tick(true, false, 4200),
            "niqqud chart: closed by another key (Alt+Tab), it stays closed until Alt is released");
        Rectangle screen = new Rectangle(0, 0, 1000, 800);
        Size size = new Size(300, 200);
        check(NiqqudPlace(new Rectangle(500, 100, 1, 20), size, screen) == new Point(350, 126) &&
            NiqqudPlace(new Rectangle(990, 700, 1, 20), size, screen) == new Point(700, 494), "niqqud chart: under the text cursor, or above it at the bottom of the screen");
        check(IsNiqqud('\u05B8') && IsNiqqud('\u05C1') && !IsNiqqud('\u05BE') && !IsNiqqud('\u05E9') && !IsNiqqud('\0'), "niqqud: marks are told from letters and the maqaf");
        List<NiqqudMark> marks = NiqqudMarks(he);
        if (marks.Count > 0)   // not the older Hebrew keyboard
        {
            uint qof = KeysOf("\u05E7", he)[0].Sc, vav = KeysOf("\u05D5", he)[0].Sc, tab = 0x0F;
            check(NiqqudOf(marks, qof, false) == '\u05B8' && NiqqudOf(marks, vav, false) == '\u05B9' && NiqqudOf(marks, vav, true) == '\u05BA' &&
                NiqqudOf(marks, qof, true) == '\0' && NiqqudOf(marks, tab, false) == '\0', "niqqud chart: left Alt types the same marks, other keys go to the program");
            check(marks.Exists(delegate(NiqqudMark m) { return m.Mark == '\u05B7' && m.Key == "פ"; }) && marks.Exists(delegate(NiqqudMark m) { return m.Mark == '\u05C1' && m.Key == "W"; }),
                "niqqud chart: " + marks.Count + " marks read from the Hebrew keyboard, patah on pe and the shin dot on W");
        }
    }

    // On a PC without these keyboards (the GitHub build machine), loads them for this session.
    public static int ChartSelfTest(System.IO.TextWriter o)
    {
        int fails = 0;
        foreach (string t in new string[] { "00000401 8 101", "00010401 8 102", "00020401 8 102 AZERTY", "0000040C 11 legacy AZERTY", "0000080C 11 Belgian", "0001040C 0 standard AZERTY", "0002040C 0 BEPO", "0000100C 10 Swiss", "00001009 4 Canadian" })
        {
            string[] p = t.Split(new char[] { ' ' }, 3);
            IntPtr hkl = Win32.LoadKeyboardLayout(p[0], 0x80);   // KLF_NOTELLSHELL
            // The Canadian keyboard, loaded this way, counts as English; for a French user Windows lists it under French.
            List<NiqqudMark> marks = p[0] == "00001009" ? FrenchMarks(hkl) : ChartMarks(hkl);
            string list = "";
            foreach (NiqqudMark m in marks) list += " " + ((int)m.Mark).ToString("X4") + "=" + m.Sc.ToString("X2") + (m.Shift ? "+Shift" : "");
            bool ok = marks.Count == int.Parse(p[1]);
            if (ok && p[0].EndsWith("0401")) ok = NiqqudOf(marks, 0x10, false) == '\u064E' && NiqqudOf(marks, 0x10, true) == '\u064E' && NiqqudOf(marks, 0x0F, false) == '\0';
            if (ok && p[0] == "0000040C") ok = NiqqudOf(marks, 0x03, false) == 'É' && NiqqudOf(marks, 0x18, false) == 'œ' && NiqqudOf(marks, 0x18, true) == 'Œ' && NiqqudOf(marks, 0x56, false) == '«';
            o.WriteLine((ok ? "ok    " : "FAIL  ") + "chart of " + LangOf(hkl) + " " + p[2] + ": " + marks.Count + list);
            if (!ok) fails++;
        }
        return fails;
    }
}

class NiqqudMark { public char Mark; public string Name, Key; public uint Sc; public bool Shift; }

// Decides from the state of Alt whether the chart is open.
class NiqqudHold
{
    bool held, open, spoiled;
    int since;

    // Closed until Alt is released.
    public void Close() { open = false; spoiled = true; }

    public bool Tick(bool down, bool otherKey, int now)
    {
        if (!down) return held = open = spoiled = false;
        if (!held) { held = true; since = now; }
        if (!open && otherKey) spoiled = true;   // already typing a mark (or another shortcut): no chart needed
        if (!spoiled && unchecked(now - since) >= 500) open = true;
        return open;
    }
}

// The chart window: topmost, never takes focus. A click picks a mark.
class NiqqudChart : Form
{
    const int CellW = 84, CellH = 74, Gap = 8;
    int columns = 6;
    bool rightToLeft;
    readonly float scale;
    List<NiqqudMark> marks = new List<NiqqudMark>();
    public event Action<char> Picked;

    public NiqqudChart()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = Color.White;
        Cursor = Cursors.Hand;
        using (Graphics g = CreateGraphics()) scale = g.DpiX / 96f;
    }

    public void SetMarks(List<NiqqudMark> value, bool rtl)
    {
        marks = value;
        rightToLeft = rtl;
        columns = marks.Count <= 8 ? 4 : 6;
        int rows = (marks.Count + columns - 1) / columns;
        Size = new Size((int)((columns * CellW + 2 * Gap) * scale), (int)((rows * CellH + 2 * Gap) * scale));
        Invalidate();
    }

    RectangleF Cell(int i)
    {
        int column = rightToLeft ? columns - 1 - i % columns : i % columns;
        return new RectangleF((Gap + column * CellW) * scale, (Gap + i / columns * CellH) * scale, CellW * scale, CellH * scale);
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= 0x80 | 0x08000000;   // WS_EX_TOOLWINDOW (no Alt+Tab) | WS_EX_NOACTIVATE
            return cp;
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; }   // WM_MOUSEACTIVATE: MA_NOACTIVATE
        base.WndProc(ref m);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        for (int i = 0; i < marks.Count; i++)
            if (e.Button == MouseButtons.Left && Cell(i).Contains(e.Location)) { Picked(marks[i].Mark); return; }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
        using (Font big = new Font("Segoe UI", 26 * scale, GraphicsUnit.Pixel))
        using (Font key = new Font("Segoe UI", 13 * scale, FontStyle.Bold, GraphicsUnit.Pixel))
        using (Font small = new Font("Segoe UI", 11 * scale, GraphicsUnit.Pixel))
        using (Pen border = new Pen(Color.FromArgb(150, 150, 150)))
        using (Brush blue = new SolidBrush(Color.FromArgb(26, 95, 180)))
        using (Brush gray = new SolidBrush(Color.FromArgb(90, 90, 90)))
        using (StringFormat mid = new StringFormat())
        {
            mid.Alignment = mid.LineAlignment = StringAlignment.Center;
            mid.FormatFlags = StringFormatFlags.NoWrap;
            g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
            for (int i = 0; i < marks.Count; i++)
            {
                NiqqudMark m = marks[i];
                RectangleF c = Cell(i);
                // The shin and sin dots only go on a shin.
                string letter = char.GetUnicodeCategory(m.Mark) != UnicodeCategory.NonSpacingMark ? "" : m.Mark >= '\u0600' ? "ب" : m.Mark == '\u05C1' || m.Mark == '\u05C2' ? "ש" : m.Mark == '\u05BA' ? "ו" : "ב";
                g.DrawString(letter + m.Mark, big, Brushes.Black, new RectangleF(c.X + c.Width / 2, c.Y, c.Width / 2, 48 * scale), mid);
                g.DrawString(m.Key, key, blue, new RectangleF(c.X, c.Y, c.Width / 2, 48 * scale), mid);
                g.DrawString(m.Name, small, gray, new RectangleF(c.X, c.Y + 48 * scale, c.Width, 18 * scale), mid);
            }
        }
    }
}
