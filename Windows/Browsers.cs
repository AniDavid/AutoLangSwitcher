using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

// In a web browser the language is remembered per website (gmail.com, github.com) instead of for the whole browser.
// The site is read from the address bar with UI Automation. Sites are kept in the same list as programs; a key
// without ".exe" is a site.
static class Browsers
{
    public static readonly HashSet<string> Names = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "opera.exe", "vivaldi.exe"
    };

    public static bool IsSite(string key)
    {
        return key != null && !key.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    // What the language is remembered by: the website for a browser window showing one, else the program.
    public static string KeyOf(IntPtr hwnd, string exe)
    {
        return exe != null && Names.Contains(exe) ? Win32.SiteOf(hwnd, exe) ?? exe : exe;
    }

    // Private windows: Edge "... - [InPrivate] - Microsoft Edge", Chrome "... (Incognito)", Firefox "... Private Browsing",
    // Brave "... (Private)". English names; other languages are caught by the profile button (Win32.IsPrivateWindow).
    public static bool IsPrivateTitle(string title)
    {
        if (string.IsNullOrEmpty(title)) return false;
        return title.Contains("[InPrivate]") || title.EndsWith("(Incognito)") || title.EndsWith("(Private)") ||
            title.EndsWith("Private Browsing");
    }

    // The name of a Chromium browser's profile button in a private window.
    public static bool IsPrivateButtonName(string name)
    {
        return name.Contains("InPrivate") || name.Contains("Incognito") || name.StartsWith("Private");
    }

    // "mail.google.com/mail/u/0" -> "mail.google.com", "https://www.github.com/x" -> "github.com". Null for anything
    // that isn't a web address: the new tab page, browser pages (edge://settings), a search being typed, localhost.
    public static string HostOf(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        text = text.Trim();
        if (text.Length == 0 || text.IndexOf(' ') >= 0) return null;
        if (text.IndexOf("://", StringComparison.Ordinal) < 0) text = "http://" + text;
        Uri u;
        if (!Uri.TryCreate(text, UriKind.Absolute, out u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
            return null;
        string host = u.Host.ToLowerInvariant();
        if (host.StartsWith("www.")) host = host.Substring(4);
        return host.IndexOf('.') > 0 && !host.EndsWith(".exe") ? host : null;   // an .exe name would read back as a program
    }

    public static void SelfTest(Action<bool, string> check)
    {
        check(HostOf("mail.google.com/mail/u/0") == "mail.google.com", "site: an address without http:// gives its site");
        check(HostOf("https://www.github.com/x?y=1") == "github.com", "site: www. is left out");
        check(HostOf("hello world") == null, "site: a search typed in the address bar is not a site");
        check(HostOf("edge://newtab") == null && HostOf("chrome://settings") == null, "site: browser pages are not sites");
        check(HostOf("") == null && HostOf("localhost:3000") == null, "site: empty bar and localhost are not sites");
        check(IsSite("gmail.com") && !IsSite("chrome.exe"), "site: sites and programs are told apart");
        check(IsPrivateTitle("Example Domain - [InPrivate] - Microsoft\u200b Edge") && IsPrivateTitle("New Tab - Google Chrome (Incognito)") &&
            IsPrivateTitle("Mozilla Firefox Private Browsing"), "private: Edge, Chrome and Firefox private windows are recognized by their title");
        check(!IsPrivateTitle("Private messages - Gmail - Google Chrome") && !IsPrivateTitle("ynet - Personal - Microsoft Edge"),
            "private: a page with Private in its title is not a private window");
        check(IsPrivateButtonName("InPrivate browsing") && IsPrivateButtonName("Incognito") && !IsPrivateButtonName("Personal Profile"),
            "private: the profile button of a private window");
    }
}

static partial class Win32
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);

    public static string TitleOf(IntPtr hwnd)
    {
        StringBuilder sb = new StringBuilder(512);
        GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    // Is the typing going into the browser's address bar? Checked on every poll while a browser is in front.
    public static bool InAddressBar(string exe)
    {
        try
        {
            AutomationElement focus = AutomationElement.FocusedElement;
            if (focus == null) return false;
            AutomationElement.AutomationElementInformation f = focus.Current;
            return exe.Equals("firefox.exe", StringComparison.OrdinalIgnoreCase)
                ? f.AutomationId == "urlbar-input"
                : f.ClassName == "OmniboxViewViews";   // Chrome, Edge, Brave
        }
        catch (Exception) { return false; }
    }

    // A private window (InPrivate, Incognito, Private Browsing): nothing seen in it is saved. The title says so in English;
    // in Chrome-based browsers the profile button also says so, which catches some other languages.
    public static bool IsPrivateWindow(IntPtr hwnd)
    {
        if (Browsers.IsPrivateTitle(TitleOf(hwnd))) return true;
        try
        {
            Condition avatar = new OrCondition(
                new PropertyCondition(AutomationElement.ClassNameProperty, "AvatarToolbarButton"),
                new PropertyCondition(AutomationElement.ClassNameProperty, "EdgeAvatarToolbarButton"));
            AutomationElement button = AutomationElement.FromHandle(hwnd).FindFirst(TreeScope.Descendants, avatar);
            return button != null && Browsers.IsPrivateButtonName(button.Current.Name);
        }
        catch (Exception) { return false; }
    }

    // The website shown in a browser window, from its address bar; null if there is none or it can't be read.
    // shortcut: runs on the UI thread, so a hung browser can stall it briefly; it only runs when the window or its title changes.
    public static string SiteOf(IntPtr hwnd, string exe)
    {
        try
        {
            AutomationElement window = AutomationElement.FromHandle(hwnd);
            // Firefox names its address bar; in Chrome-based browsers it is the first text box, before the page.
            Condition bar = exe.Equals("firefox.exe", StringComparison.OrdinalIgnoreCase)
                ? (Condition)new PropertyCondition(AutomationElement.AutomationIdProperty, "urlbar-input")
                : new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit);
            AutomationElement box = window.FindFirst(TreeScope.Descendants, bar);
            object pattern;
            if (box == null || !box.TryGetCurrentPattern(ValuePattern.Pattern, out pattern)) return null;
            return Browsers.HostOf(((ValuePattern)pattern).Current.Value);
        }
        catch (Exception) { return null; }
    }
}
