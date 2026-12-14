using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

// Caps Lock badge: while Caps Lock is on, a small orange "A" sits under the text cursor (or, bigger, at the bottom
// middle of the window when the program doesn't say where its text cursor is). Turned on or off on the General tab.
partial class AutoLangSwitcherContext
{
    bool capsBadgeOn = true;
    CapsBadge capsBadge;
    readonly Timer capsBadgeTimer = new Timer();
    string capsBadgeSeen;   // program and how its text cursor was found, logged when it changes

    void LoadCapsBadgeSetting()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(SettingsKey))
                if (k != null) capsBadgeOn = Convert.ToInt32(k.GetValue("CapsBadge", 1)) == 1;
        }
        catch (Exception ex) { Log("could not read the Caps Lock badge setting: " + ex.Message); }
        capsBadgeTimer.Interval = 100;   // follows the text cursor while it moves
        capsBadgeTimer.Tick += delegate { MoveCapsBadge(); };
    }

    void SetCapsBadge(bool on)
    {
        capsBadgeOn = on;
        try
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(SettingsKey))
                k.SetValue("CapsBadge", on ? 1 : 0, RegistryValueKind.DWord);
        }
        catch (Exception ex) { Log("could not save the Caps Lock badge setting: " + ex.Message); }
        UpdateCapsBadge();
    }

    // Called when Caps Lock or the setting changes.
    void UpdateCapsBadge()
    {
        if (capsOn && capsBadgeOn)
        {
            if (capsBadge == null) capsBadge = new CapsBadge();
            MoveCapsBadge();
            capsBadgeTimer.Start();
        }
        else
        {
            capsBadgeTimer.Stop();
            if (capsBadge != null) capsBadge.Hide();
        }
    }

    void MoveCapsBadge()
    {
        Rectangle caret, window;
        Point at;
        string how = Win32.CaretRect(out caret);
        capsBadge.SetBig(how == null);
        Size s = capsBadge.Size;
        if (how != null) at = new Point(caret.Left, caret.Bottom + 2);   // just under the text cursor
        else if (Win32.WindowRect(Win32.GetForegroundWindow(), out window))
            // No text cursor known (WhatsApp, or a page without a text box): big, at the bottom middle of the
            // window, a little above the bottom edge where chat programs have their message box.
            at = new Point(window.Left + (window.Width - s.Width) / 2, window.Bottom - s.Height - s.Height * 2);
        else { capsBadge.Hide(); return; }
        string seen = (curExe ?? "?") + ": " + (how ?? "no text cursor found, big badge at the bottom of the window");
        if (seen != capsBadgeSeen) { capsBadgeSeen = seen; Log("caps badge " + seen); }
        Rectangle screen = Screen.FromPoint(at).WorkingArea;
        at.X = Math.Max(screen.Left, Math.Min(at.X, screen.Right - s.Width));
        at.Y = Math.Max(screen.Top, Math.Min(at.Y, screen.Bottom - s.Height));
        if (capsBadge.Location != at) capsBadge.Location = at;
        if (!capsBadge.Visible) capsBadge.Show();
    }
}

// The badge window: topmost, never takes focus, and clicks go through it.
class CapsBadge : Form
{
    public CapsBadge()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        using (Graphics g = CreateGraphics()) scale = g.DpiX / 96f;
        // See-through background: only the border and the letter show. They are drawn without anti-aliasing,
        // so no edge pixel is blended with the key color (that would leave a pink fringe).
        BackColor = TransparencyKey = Color.Magenta;
        SetBig(false);
    }

    readonly float scale;
    bool big = true;

    // Small next to the text cursor; big when it stands alone at a fixed spot.
    public void SetBig(bool value)
    {
        if (value == big) return;
        big = value;
        int side = (int)Math.Round((big ? 48 : 24) * scale);
        Size = new Size(side, side);
        Invalidate();
    }

    static GraphicsPath Rounded(Rectangle r, int d)
    {
        GraphicsPath path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            // WS_EX_TOOLWINDOW (no Alt+Tab) | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT (click-through) | WS_EX_LAYERED
            cp.ExStyle |= 0x80 | 0x08000000 | 0x20 | 0x80000;
            return cp;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.SingleBitPerPixelGridFit;
        Color orange = Color.FromArgb(240, 140, 0);   // the tray icon's Caps Lock orange
        int w = Math.Max(2, Width / 12);
        using (Pen pen = new Pen(orange, w))
        using (GraphicsPath path = Rounded(new Rectangle(w / 2, w / 2, Width - w - 1, Height - w - 1), Width / 3))
            g.DrawPath(pen, path);
        using (Font f = new Font("Segoe UI", Height * 0.6f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (Brush b = new SolidBrush(orange))
        using (StringFormat sf = new StringFormat())
        {
            sf.Alignment = sf.LineAlignment = StringAlignment.Center;
            g.DrawString("A", f, b, new RectangleF(0, 0, Width, Height), sf);
        }
    }
}

static partial class Win32
{
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hwnd, ref Point p);
    [DllImport("oleacc.dll")]
    static extern int AccessibleObjectFromWindow(IntPtr hwnd, uint id, ref Guid iid,
        [MarshalAs(UnmanagedType.IDispatch)] out object acc);
    const uint OBJID_CARET = 0xFFFFFFF8;
    static Guid IID_IAccessible = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");

    // The text cursor of the program in front, in screen pixels. First the classic caret (Notepad, Word,
    // Outlook), then the accessibility caret, which Chrome, Edge and Electron apps (WhatsApp, Teams) report.
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT r);

    public static bool WindowRect(IntPtr hwnd, out Rectangle r)
    {
        RECT w = new RECT();
        bool ok = hwnd != IntPtr.Zero && GetWindowRect(hwnd, out w);
        r = ok ? Rectangle.FromLTRB(w.Left, w.Top, w.Right, w.Bottom) : Rectangle.Empty;
        return ok && r.Width > 0 && r.Height > 0;
    }

    // Returns how it was found, or null.
    public static string CaretRect(out Rectangle caret)
    {
        caret = Rectangle.Empty;
        IntPtr front = GetForegroundWindow();
        if (front == IntPtr.Zero) return null;
        uint pid;
        GUITHREADINFO gi = new GUITHREADINFO();
        gi.cbSize = Marshal.SizeOf(typeof(GUITHREADINFO));
        if (!GetGUIThreadInfo(GetWindowThreadProcessId(front, out pid), ref gi)) return null;
        if (gi.hwndCaret != IntPtr.Zero)
        {
            Point p = new Point(gi.rcCaret.Left, gi.rcCaret.Top);
            if (ClientToScreen(gi.hwndCaret, ref p))
            {
                caret = new Rectangle(p, new Size(gi.rcCaret.Right - gi.rcCaret.Left, gi.rcCaret.Bottom - gi.rcCaret.Top));
                return "text cursor (caret)";
            }
        }
        object acc = null;
        try
        {
            IntPtr target = gi.hwndFocus != IntPtr.Zero ? gi.hwndFocus : front;
            if (AccessibleObjectFromWindow(target, OBJID_CARET, ref IID_IAccessible, out acc) != 0 || acc == null) return null;
            object[] args = { 0, 0, 0, 0, 0 };   // left, top, width, height (out), and CHILDID_SELF
            ParameterModifier outs = new ParameterModifier(5);
            for (int i = 0; i < 4; i++) outs[i] = true;
            acc.GetType().InvokeMember("accLocation", BindingFlags.InvokeMethod, null, acc, args,
                new ParameterModifier[] { outs }, null, null);
            caret = new Rectangle((int)args[0], (int)args[1], (int)args[2], (int)args[3]);
            // An empty one means "no text cursor here".
            return caret.Width > 0 || caret.Height > 0 ? "text cursor (accessibility)" : null;
        }
        catch { return null; }
        finally { if (acc != null && Marshal.IsComObject(acc)) Marshal.ReleaseComObject(acc); }
    }
}
