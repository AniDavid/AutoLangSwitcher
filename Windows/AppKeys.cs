using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

// App keys: hold one of F1 to F12 to open an app (or bring it to the front). A quick press works as usual: the key is
// kept back while it is down, and sent on when it is released early. Only keys the user has set are touched, and the
// keyboard hook exists only while there is one.
partial class AutoLangSwitcherContext
{
    const int HoldMs = 500;
    const uint VK_F1 = 0x70;
    // Not a field: this file is compiled first, so DataDir would still be null.
    static string AppKeysFile { get { return Path.Combine(DataDir, "app-keys.txt"); } }

    // An app of the Start menu: its id in the shell's Apps folder, and its exe ("" for Store apps).
    class AppItem
    {
        public string Id = "", Exe = "", Name = "";
        public override string ToString() { return Name; }   // what the dropdowns show
    }

    bool appKeysOn = true;                          // the tick box on the App keys tab
    readonly AppItem[] appKeys = new AppItem[12];   // F1 to F12, null when not set
    List<AppItem> startMenuApps;                    // read when the App keys tab is first shown
    readonly HoldKey holdKey = new HoldKey();
    readonly Timer holdTimer = new Timer();
    Win32.LowLevelProc appKeyProc;   // kept in a field so the GC does not collect it
    IntPtr appKeyHook = IntPtr.Zero;

    // ---------------------------------------------------------------- Saved keys
    void LoadAppKeys()
    {
        holdTimer.Interval = HoldMs;
        holdTimer.Tick += delegate
        {
            holdTimer.Stop();
            uint vk = holdKey.Held();
            if (vk != 0) OpenApp(appKeys[vk - VK_F1], "F" + (vk - VK_F1 + 1) + " held");
        };
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(SettingsKey))
                if (k != null) appKeysOn = Convert.ToInt32(k.GetValue("AppKeys", 1)) == 1;
        }
        catch (Exception ex) { Log("could not read the app keys setting: " + ex.Message); }
        try { ParseAppKeys(SavedFile.Read(AppKeysFile) ?? "", appKeys); }
        catch (Exception ex) { Log("could not read the app keys: " + ex.Message); }
        HookAppKeys();
    }

    // Off: no key is touched, and the chosen apps are kept for when it is turned back on.
    void SetAppKeysOn(bool on)
    {
        appKeysOn = on;
        try
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(SettingsKey))
                k.SetValue("AppKeys", on ? 1 : 0, RegistryValueKind.DWord);
        }
        catch (Exception ex) { Log("could not save the app keys setting: " + ex.Message); }
        HookAppKeys();
    }

    void SetAppKey(int i, AppItem app)
    {
        appKeys[i] = app;
        try { SavedFile.Write(AppKeysFile, AppKeysText(appKeys)); }
        catch (Exception ex) { Log("could not save the app keys: " + ex.Message); }
        HookAppKeys();
    }

    // One "F9 = id | exe | name" per line.
    static string AppKeysText(AppItem[] keys)
    {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < keys.Length; i++)
            if (keys[i] != null) sb.Append("F" + (i + 1) + " = " + keys[i].Id + " | " + keys[i].Exe + " | " + keys[i].Name + "\r\n");
        return sb.ToString();
    }

    static void ParseAppKeys(string text, AppItem[] keys)
    {
        foreach (string line in text.Split('\n'))
        {
            int eq = line.IndexOf('='), n;
            if (eq < 2 || line[0] != 'F' || !int.TryParse(line.Substring(1, eq - 1).Trim(), out n) || n < 1 || n > keys.Length) continue;
            string[] parts = line.Substring(eq + 1).Split(new char[] { '|' }, 3);
            if (parts.Length < 3 || parts[0].Trim() == "") continue;
            AppItem app = new AppItem();
            app.Id = parts[0].Trim();
            app.Exe = parts[1].Trim();
            app.Name = parts[2].Trim();
            keys[n - 1] = app;
        }
    }

    // ---------------------------------------------------------------- The keyboard
    void HookAppKeys()
    {
        bool any = appKeysOn && Array.Exists(appKeys, delegate(AppItem a) { return a != null; });
        if (any == (appKeyHook != IntPtr.Zero)) return;
        if (!any) { StopAppKeys(); return; }
        appKeyProc = OnAppKeyHook;
        appKeyHook = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, appKeyProc, Win32.GetModuleHandle(null), 0);
        Log(appKeyHook != IntPtr.Zero ? "app keys on" : "app keys FAILED to start (error " + Marshal.GetLastWin32Error() + ")");
    }

    void StopAppKeys()
    {
        if (appKeyHook == IntPtr.Zero) return;
        Win32.UnhookWindowsHookEx(appKeyHook);
        appKeyHook = IntPtr.Zero;
        holdTimer.Stop();
        holdKey.Reset();
        Log("app keys off");
    }

    IntPtr OnAppKeyHook(int nCode, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (nCode >= 0)
            {
                Win32.KBDLLHOOKSTRUCT k = (Win32.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Win32.KBDLLHOOKSTRUCT));
                if ((k.flags & Win32.LLKHF_INJECTED) == 0)
                {
                    int msg = wParam.ToInt32();
                    bool down = msg == 0x100 || msg == 0x104;   // WM_KEYDOWN, WM_SYSKEYDOWN
                    bool set = down && !paused && k.vkCode >= VK_F1 && k.vkCode < VK_F1 + 12 && appKeys[k.vkCode - VK_F1] != null &&
                        !(Win32.IsDown(0x10) || Win32.IsDown(0x11) || Win32.IsDown(0x12) || Win32.IsDown(0x5B) || Win32.IsDown(0x5C));
                    uint send;
                    bool swallow = down ? holdKey.Down(k.vkCode, set, k.time, out send) : holdKey.Up(k.vkCode, out send);
                    if (send != 0)
                    {
                        // Smart switch ignores keys sent by this program, but this one is the user's: it ends the word
                        // and any fix waiting.
                        if (keyHook != IntPtr.Zero) OnKey(send, 0);
                        Win32.Tap(send, false);
                    }
                    if (!holdKey.Waiting) holdTimer.Stop();
                    else if (!holdTimer.Enabled || send != 0) { holdTimer.Stop(); holdTimer.Start(); }
                    if (swallow) return (IntPtr)1;
                }
            }
        }
        catch { /* never let a hook callback crash the app */ }
        return Win32.CallNextHookEx(appKeyHook, nCode, wParam, lParam);
    }

    // Decides what happens to each key press. No Windows calls, so the self-test can run it.
    class HoldKey
    {
        uint vk, lastDown;
        bool opened;

        public bool Waiting { get { return vk != 0 && !opened; } }
        public void Reset() { vk = 0; }

        // Returns true to keep the key from the program. `send`: a key to send to the program now, or 0.
        public bool Down(uint key, bool set, uint time, out uint send)
        {
            send = 0;
            // Windows repeats a held key at least once a second. A longer gap is a new press whose release was never
            // seen (the app that opened asked for admin rights: keys are hidden from other programs then).
            bool repeat = key == vk && time - lastDown <= 1100;
            if (key == vk) lastDown = time;
            if (repeat) return true;
            if (Waiting && key != vk) { send = vk; vk = 0; }   // another key: it was a quick press after all
            if (!set)
            {
                if (key == vk) vk = 0;   // now with Ctrl or Alt: its release goes to the program too
                return false;
            }
            vk = key;
            lastDown = time;
            opened = false;
            return true;
        }

        public bool Up(uint key, out uint send)
        {
            send = 0;
            if (key != vk) return false;
            if (!opened) send = vk;
            vk = 0;
            return true;
        }

        // The hold time has passed: the key whose app to open, or 0.
        public uint Held()
        {
            if (!Waiting) return 0;
            opened = true;
            return vk;
        }
    }

    // ---------------------------------------------------------------- Opening
    void OpenApp(AppItem app, string why)
    {
        if (app == null) return;
        System.Threading.SynchronizationContext main = System.Threading.SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        OnShellThread(delegate
        {
            string result;
            try { result = OpenNow(app); }
            catch (Exception ex) { result = "failed to open: " + ex.Message; }
            main.Post(delegate { Log("app keys: " + why + ", " + app.Name + " " + result); }, null);
        });
    }

    // The shell and other programs' windows can take long to answer, and the main thread serves the keyboard hooks: a wait
    // there would hold up typing in every program.
    static void OnShellThread(System.Threading.ThreadStart work)
    {
        System.Threading.Thread thread = new System.Threading.Thread(work);
        thread.SetApartmentState(System.Threading.ApartmentState.STA);   // the shell needs it
        thread.IsBackground = true;
        thread.Start();
    }

    // Returns what happened, for the log.
    static string OpenNow(AppItem app)
    {
        IntPtr hwnd = Win32.FindAppWindow(app.Id, app.Exe);
        if (hwnd != IntPtr.Zero) return "brought to the front" + (Win32.BringToFront(hwnd) ? "" : " FAILED");
        // Explorer opens the Documents folder for an app it doesn't know.
        if (Invoke(AppsFolder(), "ParseName", app.Id) == null) return "is not installed any more";
        // Through Explorer, so the app doesn't get this program's administrator rights.
        Win32.AllowForeground();
        using (Process.Start("explorer.exe", "\"shell:AppsFolder\\" + app.Id + "\"")) { }
        return "started";
    }

    static object AppsFolder()
    {
        return Invoke(Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")), "NameSpace", "shell:AppsFolder");
    }

    internal static object Invoke(object com, string method, params object[] args)
    {
        return com.GetType().InvokeMember(method, BindingFlags.InvokeMethod | BindingFlags.GetProperty, null, com, args);
    }

    // The apps in the Start menu, by name, without its web links and documents. Can take seconds.
    static List<AppItem> ReadStartMenuApps()
    {
        List<AppItem> apps = new List<AppItem>();
        foreach (object item in (System.Collections.IEnumerable)Invoke(AppsFolder(), "Items"))
        {
            AppItem app = new AppItem();
            app.Id = (string)Invoke(item, "Path");
            app.Name = (string)Invoke(item, "Name");
            string target = Invoke(item, "ExtendedProperty", "System.Link.TargetParsingPath") as string ?? "";
            if (app.Id == "Microsoft.Windows.Explorer") target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            if (app.Id.Contains("://") || target.Contains("://")) continue;
            bool exe = target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
            if (!exe && target != "" && !target.StartsWith("::") && !target.EndsWith(".msc", StringComparison.OrdinalIgnoreCase)) continue;
            if (exe) app.Exe = target;
            apps.Add(app);
        }
        ForgetSharedExes(apps);
        apps.Sort(delegate(AppItem a, AppItem b) { return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); });
        return apps;
    }

    // Entries that start the same exe (Command Prompt and the developer prompts are all cmd.exe) can't be told apart by
    // their windows: without the exe no window matches, so holding the key always starts the chosen one.
    static void ForgetSharedExes(List<AppItem> apps)
    {
        Dictionary<string, int> uses = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (AppItem app in apps)
        {
            int n;
            uses.TryGetValue(app.Exe, out n);
            uses[app.Exe] = n + 1;
        }
        foreach (AppItem app in apps) if (uses[app.Exe] > 1) app.Exe = "";
    }

    // ---------------------------------------------------------------- Tray menu and Settings tab
    ToolStripMenuItem AppKeysMenu()
    {
        ToolStripMenuItem menu = new ToolStripMenuItem("App keys");
        Action fill = delegate
        {
            menu.DropDownItems.Clear();
            for (int i = 0; i < appKeys.Length; i++)
            {
                if (appKeys[i] == null) continue;
                AppItem app = appKeys[i];
                ToolStripMenuItem item = new ToolStripMenuItem(app.Name.Replace("&", "&&"), null, delegate { OpenApp(app, "tray menu"); });
                item.Enabled = appKeysOn;
                item.ShortcutKeyDisplayString = "F" + (i + 1);   // only shown, not a shortcut
                menu.DropDownItems.Add(item);
            }
            if (menu.DropDownItems.Count > 0) menu.DropDownItems.Add(new ToolStripSeparator());
            menu.DropDownItems.Add(new ToolStripMenuItem("Change...", null, delegate { ShowSettingsTab("App keys"); }));
        };
        fill();   // without items there is no arrow and nothing opens
        menu.DropDownOpening += delegate { fill(); };
        return menu;
    }

    // The apps matching what was typed in a search box, best first: names starting with it, then names with a word
    // starting with it, then the rest (anywhere in the name, the exe name or the Store id). All of `typed` are tried:
    // the text as it is, and as it comes out on the other keyboards.
    static List<AppItem> MatchApps(List<AppItem> apps, List<string> typed)
    {
        List<AppItem>[] ranks = { new List<AppItem>(), new List<AppItem>(), new List<AppItem>() };
        foreach (AppItem app in apps)
        {
            string other = app.Exe != "" ? Path.GetFileName(app.Exe) : app.Id.Split('_')[0];
            int best = 3;
            foreach (string t in typed)
            {
                int at = app.Name.IndexOf(t, StringComparison.CurrentCultureIgnoreCase);
                if (at == 0) best = 0;
                else if (app.Name.IndexOf(" " + t, StringComparison.CurrentCultureIgnoreCase) >= 0) best = Math.Min(best, 1);
                else if (at > 0 || other.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0) best = Math.Min(best, 2);
            }
            if (best < 3) ranks[best].Add(app);
        }
        ranks[0].AddRange(ranks[1]);
        ranks[0].AddRange(ranks[2]);
        return ranks[0];
    }

    static List<string> OnAllKeyboards(string text)
    {
        List<string> all = new List<string>();
        all.Add(text);
        foreach (IntPtr hkl in Win32.Layouts())
        {
            string t = TypedOn(text, InputLanguage.CurrentInputLanguage.Handle, hkl);
            if (!string.IsNullOrEmpty(t) && !all.Contains(t)) all.Add(t);
        }
        return all;
    }

    // Each key has a search box; one list, shown under the box in use, has the apps that match.
    // `fill` reads the Start menu when the tab is shown.
    TabPage MakeAppKeysTab(Form form, out Action fill)
    {
        const string nothing = "(nothing)", none = "(no app found)", reading = "(reading the list of apps...)";
        TableLayoutPanel rows = new TableLayoutPanel();
        rows.Dock = DockStyle.Fill;
        rows.AutoScroll = true;
        rows.ColumnCount = 4;   // F1 to F6, and F7 to F12 beside them, so all fit without scrolling
        for (int c = 0; c < 4; c++) rows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        CheckBox onBox = new CheckBox();
        onBox.Text = "Open apps by holding F1 to F12";
        onBox.AutoSize = true;
        onBox.Checked = appKeysOn;
        rows.Controls.Add(onBox, 0, 0);
        rows.SetColumnSpan(onBox, 4);
        Label note = new Label();
        note.AutoSize = true;
        note.MaximumSize = new Size(540, 0);
        note.Margin = new Padding(3, 3, 3, 10);
        note.Text = "Hold a key for half a second to open its app, or bring it to the front if it is already open. " +
            "A quick press works as usual. Click a box and type part of the app's name; empty the box to clear the key.";
        rows.Controls.Add(note, 0, 1);
        rows.SetColumnSpan(note, 4);
        TabPage tab = MakeTab("App keys", rows, null);
        ListBox list = new ListBox();
        list.Visible = false;
        list.AccessibleName = "Matching apps";
        tab.Controls.Add(list);
        list.BringToFront();

        TextBox[] boxes = new TextBox[appKeys.Length];
        int active = 0;         // the box the list belongs to
        bool setting = false;   // the text is being set by the code, not typed
        Action<int> reset = delegate(int i)
        {
            setting = true;
            boxes[i].Text = appKeys[i] == null ? "" : appKeys[i].Name;
            setting = false;
            if (active == i) list.Visible = false;
        };
        // The list for a box: every app, or those matching `typed`.
        Action<int, string> open = delegate(int i, string typed)
        {
            active = i;
            list.BeginUpdate();
            list.Items.Clear();
            if (startMenuApps == null) list.Items.Add(reading);
            else if (typed == "") list.Items.Add(nothing);
            if (startMenuApps != null) list.Items.AddRange((typed == "" ? startMenuApps : MatchApps(startMenuApps, OnAllKeyboards(typed))).ToArray());
            if (list.Items.Count == 0) list.Items.Add(none);
            list.EndUpdate();
            list.SelectedIndex = 0;
            // Emptied by the user: (nothing) stays selected, so Enter clears the key.
            if (typed == "" && appKeys[i] != null && boxes[i].Text.Trim() != "")
                for (int n = 1; n < list.Items.Count; n++)   // 0 is (nothing), or the only one while reading
                    if (((AppItem)list.Items[n]).Id == appKeys[i].Id) list.SelectedIndex = n;
            Point at = tab.PointToClient(boxes[i].PointToScreen(new Point(-2, boxes[i].Height)));
            int width = boxes[i].Width * 5 / 4;
            int room = tab.ClientSize.Height - at.Y - 4;
            list.SetBounds(Math.Min(at.X, tab.ClientSize.Width - width - 4), at.Y, width,
                Math.Min(room, list.ItemHeight * Math.Min(list.Items.Count, 14) + 6));
            list.Visible = true;
        };
        Action choose = delegate
        {
            object item = list.SelectedItem;
            if (!list.Visible || item == null || item.Equals(none) || item.Equals(reading)) return;
            SetAppKey(active, item as AppItem);   // null for (nothing)
            reset(active);
            boxes[active].Focus();
            boxes[active].SelectAll();
        };
        // Left the box without choosing: an emptied box clears the key, anything else goes back to what it was.
        Action<int> leave = delegate(int i)
        {
            if (boxes[i].Text.Trim() == "" && appKeys[i] != null) SetAppKey(i, null);
            reset(i);
        };
        form.FormClosing += delegate { leave(active); };   // closing doesn't leave the box
        list.MouseClick += delegate(object sender, MouseEventArgs e) { if (list.IndexFromPoint(e.Location) >= 0) choose(); };
        list.Leave += delegate { if (!boxes[active].Focused) leave(active); };

        for (int i = 0; i < boxes.Length; i++)
        {
            int key = i;
            Label label = new Label();
            label.Text = "F" + (i + 1);
            label.AutoSize = true;
            label.Margin = new Padding(i < 6 ? 3 : 16, 6, 3, 0);
            TextBox box = new TextBox();
            box.Width = 220;
            box.AccessibleName = "App for F" + (i + 1);
            box.HandleCreated += delegate { Win32.SetCue(box, "type to search"); };
            box.Click += delegate { if (!list.Visible || active != key) { box.SelectAll(); open(key, ""); } };
            box.TextChanged += delegate { if (!setting) open(key, box.Text.Trim()); };
            box.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                bool shown = list.Visible && active == key;
                if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Up)
                {
                    int to = list.SelectedIndex + (e.KeyCode == Keys.Down ? 1 : -1);
                    if (!shown) open(key, "");
                    else if (to >= 0 && to < list.Items.Count) list.SelectedIndex = to;
                }
                else if (e.KeyCode == Keys.Enter && shown) choose();
                else if (e.KeyCode == Keys.Escape && shown) { reset(key); box.SelectAll(); }
                else return;
                e.Handled = e.SuppressKeyPress = true;
            };
            // After the focus has moved, to tell a click in the list from leaving.
            box.Leave += delegate { if (tab.IsHandleCreated) tab.BeginInvoke((Action)delegate { if (!list.Focused && !box.IsDisposed) leave(key); }); };
            box.Enabled = appKeysOn;
            boxes[i] = box;
            rows.Controls.Add(label, i / 6 * 2, i % 6 + 2);
            rows.Controls.Add(box, i / 6 * 2 + 1, i % 6 + 2);
            reset(i);
        }
        onBox.CheckedChanged += delegate
        {
            SetAppKeysOn(onBox.Checked);
            foreach (TextBox box in boxes) box.Enabled = onBox.Checked;
        };
        bool busy = false;
        fill = delegate
        {
            if (busy) return;
            busy = true;
            OnShellThread(delegate
            {
                List<AppItem> apps = null;
                string error = null;
                try { apps = ReadStartMenuApps(); }
                catch (Exception ex) { error = ex.Message; }
                try
                {
                    tab.BeginInvoke((Action)delegate
                    {
                        busy = false;
                        if (error != null) Log("app keys: reading the Start menu failed: " + error);
                        if (apps == null) return;
                        bool waiting = list.Visible && startMenuApps == null;
                        startMenuApps = apps;
                        if (waiting) open(active, appKeys[active] != null && boxes[active].Text == appKeys[active].Name ? "" : boxes[active].Text.Trim());
                    });
                }
                catch (InvalidOperationException) { }   // the window was closed meanwhile
            });
        };
        return tab;
    }

    static void AppKeysSelfTest(Action<bool, string> check)
    {
        const uint F5 = 0x74, F6 = 0x75, A = 0x41;
        uint send;
        HoldKey h = new HoldKey();
        check(h.Down(F5, true, 1000, out send) && send == 0 && h.Up(F5, out send) && send == F5, "app keys: a quick press sends the key");
        check(h.Down(F5, true, 2000, out send) && h.Held() == F5 && h.Down(F5, true, 2530, out send) && !h.Waiting && h.Held() == 0 &&
            h.Up(F5, out send) && send == 0, "app keys: a hold opens the app once and never sends the key");
        check(h.Down(F5, true, 4000, out send) && !h.Down(A, false, 4100, out send) && send == F5 && h.Held() == 0 && !h.Up(F5, out send) && send == 0,
            "app keys: another key during the hold makes it a quick press");
        check(h.Down(F5, true, 5000, out send) && h.Down(F6, true, 5100, out send) && send == F5 && h.Held() == F6 && h.Up(F6, out send) && send == 0,
            "app keys: a second app key starts its own hold");
        check(!h.Down(F5, false, 6000, out send) && send == 0 && !h.Up(F5, out send) && send == 0, "app keys: a key that isn't set, or is with Ctrl or Alt, is left alone");
        check(h.Down(F5, true, 7000, out send) && h.Held() == F5 && h.Down(F5, true, 9000, out send) && h.Held() == F5,
            "app keys: works again after a release that wasn't seen");
        check(!h.Down(F5, false, 12000, out send) && !h.Up(F5, out send) && send == 0,
            "app keys: with Ctrl after a release that wasn't seen, the release reaches the program");
        AppItem[] keys = new AppItem[12], back = new AppItem[12];
        keys[0] = new AppItem { Id = "a_b!App", Name = "Chat = x | y" };
        keys[11] = new AppItem { Id = @"{6D80}\N\n.exe", Exe = @"C:\N\n.exe", Name = "N" };
        ParseAppKeys(AppKeysText(keys) + "F13 = x | | x\r\njunk\r\nF2 =\r\n", back);
        check(back[0].Id == "a_b!App" && back[0].Exe == "" && back[0].Name == "Chat = x | y" && back[11].Exe == @"C:\N\n.exe" && back[1] == null,
            "app keys: saved and read back");
        List<AppItem> apps = new List<AppItem>();
        apps.Add(new AppItem { Id = "x", Exe = @"C:\O\WINWORD.EXE", Name = "Letters" });
        apps.Add(new AppItem { Id = "y", Name = "New Whiteboard" });
        apps.Add(new AppItem { Id = "z_1!App", Name = "WhatsApp" });
        List<AppItem> w = MatchApps(apps, new List<string> { "w" }), wrong = MatchApps(apps, new List<string> { "'v", "WH" });
        check(w.Count == 3 && w[0].Name == "WhatsApp" && w[1].Name == "New Whiteboard" && w[2].Name == "Letters" && wrong.Count == 2 &&
            MatchApps(apps, new List<string> { "qq" }).Count == 0, "app keys: search finds apps by any part of the name, best first");
        apps[0].Exe = @"C:\W\cmd.exe";
        apps[1].Exe = @"c:\w\CMD.exe";
        apps[2].Exe = @"C:\W\chat.exe";
        ForgetSharedExes(apps);
        check(apps[0].Exe == "" && apps[1].Exe == "" && apps[2].Exe == @"C:\W\chat.exe", "app keys: apps sharing an exe aren't matched by it");
    }
}

static partial class Win32
{
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetLastActivePopup(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr hwnd, uint msg, IntPtr wParam, string lParam);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int GetApplicationUserModelId(IntPtr process, ref uint length, StringBuilder id);

    // Gray text shown while a text box is empty.
    public static void SetCue(TextBox box, string text)
    {
        SendMessage(box.Handle, 0x1501 /* EM_SETCUEBANNER */, (IntPtr)1, text);
    }

    // The app's frontmost window, or zero. Desktop apps are known by their exe, Store apps by their id.
    public static IntPtr FindAppWindow(string id, string exe)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr hwnd, IntPtr l)
        {
            if (!IsWindowVisible(hwnd) || GetWindow(hwnd, 4 /* GW_OWNER */) != IntPtr.Zero ||
                (GetWindowLong(hwnd, -20 /* GWL_EXSTYLE */) & 0x80 /* WS_EX_TOOLWINDOW */) != 0) return true;
            bool match;
            if (exe != "") match = exe.Equals(ExePath(ProcessIdOf(hwnd)), StringComparison.OrdinalIgnoreCase);
            else
            {
                int cloaked;   // a Store app in the background can keep an invisible window: opening it again shows it
                if (DwmGetWindowAttribute(hwnd, 14 /* DWMWA_CLOAKED */, out cloaked, 4) == 0 && cloaked != 0) return true;
                uint pid;
                ResolveExe(hwnd, out pid);
                match = id.Equals(StoreId(pid), StringComparison.OrdinalIgnoreCase);
            }
            if (match) found = hwnd;
            return !match;
        }, IntPtr.Zero);
        return found;
    }

    static string StoreId(uint pid)
    {
        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            StringBuilder sb = new StringBuilder(512);
            uint length = (uint)sb.Capacity;
            return GetApplicationUserModelId(h, ref length, sb) == 0 ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    public static bool BringToFront(IntPtr hwnd)
    {
        if (IsIconic(hwnd)) ShowWindow(hwnd, 9 /* SW_RESTORE */);
        AllowForeground();
        // A window with a dialog open can't be used: the dialog gets the focus, as from the taskbar.
        IntPtr popup = GetLastActivePopup(hwnd);
        return SetForegroundWindow(popup != IntPtr.Zero && IsWindowVisible(popup) ? popup : hwnd);
    }

    // Windows lets only the program that got the last input choose the front window. An empty mouse move, which
    // does nothing, makes that this one; it then passes the right on to the app being started.
    public static void AllowForeground()
    {
        SendInput(1, new INPUT[1], Marshal.SizeOf(typeof(INPUT)));   // type 0: mouse
        AllowSetForegroundWindow(-1 /* any */);
    }
}
