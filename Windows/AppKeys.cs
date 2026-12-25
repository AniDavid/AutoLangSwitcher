using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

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
        try { if (File.Exists(AppKeysFile)) ParseAppKeys(File.ReadAllText(AppKeysFile, Encoding.UTF8), appKeys); }
        catch (Exception ex) { Log("could not read the app keys: " + ex.Message); }
        HookAppKeys();
    }

    void SetAppKey(int i, AppItem app)
    {
        appKeys[i] = app;
        try
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(AppKeysFile, AppKeysText(appKeys), new UTF8Encoding(false));
        }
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
        bool any = Array.Exists(appKeys, delegate(AppItem a) { return a != null; });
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
                    if (send != 0) Win32.Tap(send, false);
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
            if (!set) return false;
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
        try
        {
            IntPtr hwnd = Win32.FindAppWindow(app.Id, app.Exe);
            if (hwnd != IntPtr.Zero)
            {
                Log("app keys: " + why + ", " + app.Name + " brought to the front" + (Win32.BringToFront(hwnd) ? "" : " FAILED"));
                return;
            }
            // Explorer opens the Documents folder for an app it doesn't know.
            if (Invoke(AppsFolder(), "ParseName", app.Id) == null)
            {
                Log("app keys: " + why + ", " + app.Name + " is not installed any more");
                return;
            }
            // Through Explorer, so the app doesn't get this program's administrator rights.
            Win32.AllowForeground();
            using (Process.Start("explorer.exe", "\"shell:AppsFolder\\" + app.Id + "\"")) { }
            Log("app keys: " + why + ", " + app.Name + " started");
        }
        catch (Exception ex) { Log("app keys: " + app.Name + " failed to open: " + ex.Message); }
    }

    static object AppsFolder()
    {
        return Invoke(Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")), "NameSpace", "shell:AppsFolder");
    }

    static object Invoke(object com, string method, params object[] args)
    {
        return com.GetType().InvokeMember(method, BindingFlags.InvokeMethod | BindingFlags.GetProperty, null, com, args);
    }

    // The apps in the Start menu, by name, without its web links and documents.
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
        apps.Sort(delegate(AppItem a, AppItem b) { return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); });
        return apps;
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

    // `fill` reads the Start menu, which takes a moment, so it runs when the tab is shown.
    TabPage MakeAppKeysTab(out Action fill)
    {
        TableLayoutPanel rows = new TableLayoutPanel();
        rows.Dock = DockStyle.Fill;
        rows.AutoScroll = true;
        rows.ColumnCount = 4;   // F1 to F6, and F7 to F12 beside them, so all fit without scrolling
        for (int c = 0; c < 4; c++) rows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        Label note = new Label();
        note.AutoSize = true;
        note.MaximumSize = new Size(540, 0);
        note.Margin = new Padding(3, 3, 3, 10);
        note.Text = "Hold a key for half a second to open its app, or bring it to the front if it is already open. " +
            "A quick press works as usual.";
        rows.Controls.Add(note, 0, 0);
        rows.SetColumnSpan(note, 4);
        ComboBox[] boxes = new ComboBox[appKeys.Length];
        bool filling = false;
        Action show = delegate
        {
            filling = true;
            for (int i = 0; i < boxes.Length; i++)
            {
                AppItem now = appKeys[i];
                boxes[i].BeginUpdate();
                boxes[i].Items.Clear();
                boxes[i].Items.Add("(nothing)");
                if (startMenuApps != null) boxes[i].Items.AddRange(startMenuApps.ToArray());
                int at = 0;
                for (int n = 1; now != null && n < boxes[i].Items.Count; n++)
                    if (((AppItem)boxes[i].Items[n]).Id == now.Id) at = n;
                if (now != null && at == 0) at = boxes[i].Items.Add(now);   // not in the Start menu (any more)
                boxes[i].SelectedIndex = at;
                boxes[i].EndUpdate();
            }
            filling = false;
        };
        for (int i = 0; i < boxes.Length; i++)
        {
            int key = i;
            Label label = new Label();
            label.Text = "F" + (i + 1);
            label.AutoSize = true;
            label.Margin = new Padding(i < 6 ? 3 : 16, 6, 3, 0);
            ComboBox box = new ComboBox();
            box.DropDownStyle = ComboBoxStyle.DropDownList;
            box.Width = 220;
            box.DropDownWidth = 320;
            box.MaxDropDownItems = 20;
            box.AccessibleName = "App for F" + (i + 1);
            box.SelectedIndexChanged += delegate { if (!filling) SetAppKey(key, box.SelectedItem as AppItem); };
            // Scrolling the tab with the wheel must not change the key under the mouse.
            box.MouseWheel += delegate(object sender, MouseEventArgs e) { if (!box.DroppedDown) ((HandledMouseEventArgs)e).Handled = true; };
            boxes[i] = box;
            rows.Controls.Add(label, i / 6 * 2, i % 6 + 1);
            rows.Controls.Add(box, i / 6 * 2 + 1, i % 6 + 1);
        }
        show();
        fill = delegate
        {
            Cursor.Current = Cursors.WaitCursor;
            try { startMenuApps = ReadStartMenuApps(); }
            catch (Exception ex) { Log("app keys: reading the Start menu failed: " + ex.Message); }
            Cursor.Current = Cursors.Default;
            show();
        };
        return MakeTab("App keys", rows, null);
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
        AppItem[] keys = new AppItem[12], back = new AppItem[12];
        keys[0] = new AppItem { Id = "a_b!App", Name = "Chat = x | y" };
        keys[11] = new AppItem { Id = @"{6D80}\N\n.exe", Exe = @"C:\N\n.exe", Name = "N" };
        ParseAppKeys(AppKeysText(keys) + "F13 = x | | x\r\njunk\r\nF2 =\r\n", back);
        check(back[0].Id == "a_b!App" && back[0].Exe == "" && back[0].Name == "Chat = x | y" && back[11].Exe == @"C:\N\n.exe" && back[1] == null,
            "app keys: saved and read back");
    }
}

static partial class Win32
{
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int GetApplicationUserModelId(IntPtr process, ref uint length, StringBuilder id);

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
        return SetForegroundWindow(hwnd);
    }

    // Windows lets only the program that got the last input choose the front window. An empty mouse move, which
    // does nothing, makes that this one; it then passes the right on to the app being started.
    public static void AllowForeground()
    {
        SendInput(1, new INPUT[1], Marshal.SizeOf(typeof(INPUT)));   // type 0: mouse
        AllowSetForegroundWindow(-1 /* any */);
    }
}
