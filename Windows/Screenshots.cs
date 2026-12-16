using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

// Pictures of the Settings tabs for the Help tab, and the code that shows them.
// AutoLangSwitcher.exe --screenshots <folder> saves them as help-<name>.png, using example programs (not yours) and
// saving nothing. Copy them to Windows\Help to put them in the exe (build.bat and the .csproj embed them).
partial class AutoLangSwitcherContext
{
    static readonly string[] TabShots = { "apps", "sites", "general", "off", "words" };   // the first five tabs, in order
    static readonly string[] HelpShots = { "apps", "sites", "general", "off", "words", "rules", "tray" };

    public static void TakeScreenshots(string dir)
    {
        new AutoLangSwitcherContext(dir);
    }

    // Only what the Settings window needs: no hooks, timers or tray icon, and nothing is loaded or saved.
    AutoLangSwitcherContext(string dir)
    {
        // The installed English and Hebrew keyboards, so the menus show ticks; standard ids if one isn't installed.
        IntPtr en = FindLayout("en"), he = FindLayout("he");
        if (en == IntPtr.Zero) en = new IntPtr(0x04090409);
        if (he == IntPtr.Zero) he = new IntPtr(0x040D040D);
        map["WhatsApp.exe"] = he;
        map["WINWORD.EXE"] = he;
        map["OUTLOOK.EXE"] = he;
        map["chrome.exe"] = en;
        map["Code.exe"] = en;
        map["web.whatsapp.com"] = he;   // websites, for the Sites tab
        map["github.com"] = en;
        map["mail.google.com"] = he;
        programNames["WhatsApp.exe"] = "WhatsApp";
        programNames["WINWORD.EXE"] = "Microsoft Word";
        programNames["OUTLOOK.EXE"] = "Microsoft Outlook";
        programNames["chrome.exe"] = "Google Chrome";
        programNames["Code.exe"] = "Visual Studio Code";
        foreach (string exe in DefaultOffApps) offApps.Add(exe);
        LangRule startHe = new LangRule(), lockEn = new LangRule();
        startHe.Start = he;
        lockEn.Lock = en;
        rules["WhatsApp.exe"] = startHe;
        rules["Code.exe"] = lockEn;
        LangRule both = new LangRule();
        both.Start = he;
        both.Lock = en;
        rules["OUTLOOK.EXE"] = both;
        rules["github.com"] = lockEn;
        smartOn = true;   // so the General tab shows its options enabled
        myWords.Add("yeet");                     // one list for all languages: English,
        myWords.Add("\u05E1\u05D1\u05D1\u05D4");   // Hebrew (sababa)
        myWords.Add("\u043D\u043E\u0440\u043C");   // and Russian (norm)
        tray.Icon = normalIcon;

        ShowSettings();
        Form form = settingsForm;
        TabControl tabs = null;
        foreach (Control c in form.Controls) if (c is TabControl) tabs = (TabControl)c;
        Directory.CreateDirectory(dir);
        for (int i = 0; i < TabShots.Length; i++)
        {
            tabs.SelectedIndex = i;
            Application.DoEvents();
            using (Bitmap b = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(b, new Rectangle(0, 0, form.Width, form.Height));
                // Keep only the inside: DrawToBitmap draws an old-style title bar.
                Point inside = form.PointToScreen(Point.Empty);
                Rectangle client = new Rectangle(inside.X - form.Left, inside.Y - form.Top, form.ClientSize.Width, form.ClientSize.Height);
                using (Bitmap c = b.Clone(client, b.PixelFormat))
                    c.Save(Path.Combine(dir, "help-" + TabShots[i] + ".png"), ImageFormat.Png);
            }
        }

        // Menus are windows of their own, so these two are taken from the screen, inside the Settings window only
        // (it is kept on top), so nothing else on the screen gets in.
        form.TopMost = true;
        form.Activate();

        // The Start in dropdown, open on Microsoft Word.
        tabs.SelectedIndex = 0;
        DataGridView grid = (DataGridView)tabs.TabPages[0].Controls[0];
        foreach (DataGridViewRow row in grid.Rows)
            if ((string)row.Tag == "WINWORD.EXE")
            {
                grid.CurrentCell = row.Cells[2];
                grid.BeginEdit(true);
                ((ComboBox)grid.EditingControl).DroppedDown = true;
            }
        Rectangle window = form.RectangleToScreen(form.ClientRectangle);
        SaveScreen(window, form.Handle, Path.Combine(dir, "help-rules.png"));
        grid.CancelEdit();
        grid.EndEdit();

        // The tray menu (without "Restart as administrator", which only shows when not running as administrator).
        ContextMenuStrip trayMenu = MakeTrayMenu(false);
        trayMenu.Show(window.Left + 40, window.Top + 40);
        trayMenu.Items[1].Select();   // Help
        SaveScreen(trayMenu.Bounds, trayMenu.Handle, Path.Combine(dir, "help-tray.png"));
        trayMenu.Close();
        // The form is left open (the process exits next), so closing it can't save anything.
    }

    // Saves what is on the screen at r, but only once the window `owner` is really the one there (checked at three
    // corners); otherwise another program's window would end up in the picture, so nothing is saved.
    static void SaveScreen(Rectangle r, IntPtr owner, string file)
    {
        Point[] corners = { new Point(r.Left + 4, r.Top + 4), new Point(r.Left + 4, r.Bottom - 4), new Point(r.Right - 4, r.Bottom - 4) };
        bool onTop = false;
        for (int i = 0; i < 40 && !onTop; i++)
        {
            Application.DoEvents();
            System.Threading.Thread.Sleep(50);   // let the menus draw
            onTop = i >= 10 && Array.TrueForAll(corners, delegate(Point p) { return Win32.RootOf(Win32.WindowFromPoint(p)) == owner; });
        }
        if (!onTop)
        {
            Environment.ExitCode = 3;   // the picture is left as it was
            return;
        }
        using (Bitmap b = new Bitmap(r.Width, r.Height))
        {
            using (Graphics g = Graphics.FromImage(b)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
            b.Save(file, ImageFormat.Png);
        }
    }

    // Replaces {IMG:name} in the Help page with the picture embedded in the exe, or with nothing if it isn't there.
    static string WithHelpImages(string html)
    {
        foreach (string name in HelpShots)
        {
            string img = "";
            using (Stream s = typeof(AutoLangSwitcherContext).Assembly.GetManifestResourceStream("help-" + name + ".png"))
                if (s != null)
                {
                    byte[] data = new byte[s.Length];
                    s.Read(data, 0, data.Length);
                    img = "<img class='shot' alt='' src='data:image/png;base64," + Convert.ToBase64String(data) + "'>";
                }
            html = html.Replace("{IMG:" + name + "}", img);
        }
        return html;
    }
}
