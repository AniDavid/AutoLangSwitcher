using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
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

    // What browsers call their private windows (Browsers.swift has the same list). Edge says InPrivate in every language.
    // shortcut: the main languages, from the browsers' own translations as known; another language needs its words added here.
    static readonly string[] PrivateNames =
    {
        "Incognito", "Private Browsing", "Private",                                          // English; Italian, Polish and Dutch Chrome
        "\u05D2\u05DC\u05D9\u05E9\u05D4 \u05D1\u05E1\u05EA\u05E8", "\u05D2\u05DC\u05D9\u05E9\u05D4 \u05E4\u05E8\u05D8\u05D9\u05EA",   // Hebrew
        "\u0418\u043D\u043A\u043E\u0433\u043D\u0438\u0442\u043E", "\u041F\u0440\u0438\u0432\u0430\u0442\u043D\u044B\u0439 \u043F\u0440\u043E\u0441\u043C\u043E\u0442\u0440",   // Russian
        "\u0410\u043D\u043E\u043D\u0456\u043C\u043D\u0438\u0439", "\u041F\u0440\u0438\u0432\u0430\u0442\u043D\u0438\u0439 \u043F\u0435\u0440\u0435\u0433\u043B\u044F\u0434",   // Ukrainian
        "\u0627\u0644\u062A\u0635\u0641\u062D \u0627\u0644\u0645\u062A\u062E\u0641\u064A", "\u0627\u0644\u062A\u0635\u0641\u062D \u0627\u0644\u062E\u0627\u0635", "\u062A\u0635\u0641\u062D \u062E\u0627\u0635",   // Arabic
        "Navigation priv\u00E9e",                                                             // French
        "Inc\u00F3gnito", "Navegaci\u00F3n privada",                                          // Spanish
        "Inkognito", "Privater Modus", "Privates Fenster",                                     // German
        "Navigazione anonima", "Navigazione in incognito",                                     // Italian
        "An\u00F4nima", "An\u00F3nima", "Navega\u00E7\u00E3o privativa", "Navega\u00E7\u00E3o privada",   // Portuguese
        "Tryb prywatny", "Priv\u00E9navigatie", "Gizli", "Gizli Gezinti",                      // Polish, Dutch, Turkish
        "\u30B7\u30FC\u30AF\u30EC\u30C3\u30C8", "\u30D7\u30E9\u30A4\u30D9\u30FC\u30C8\u30D6\u30E9\u30A6\u30B8\u30F3\u30B0",   // Japanese
        "\uC2DC\uD06C\uB9BF", "\u65E0\u75D5\u6A21\u5F0F", "\u9690\u79C1\u6D4F\u89C8", "\u7121\u75D5",   // Korean, Chinese
    };

    // The title starts with the page's own title, so only the browser's ending counts: "... - Google Chrome (Incognito)",
    // "... (Private)", "... Mozilla Firefox Private Browsing"; and Edge's "... - [InPrivate] - Microsoft Edge".
    public static bool IsPrivateTitle(string title)
    {
        if (string.IsNullOrEmpty(title)) return false;
        if (title.Contains("[InPrivate]")) return true;
        string end = title.TrimEnd(' ', '\u200E', '\u200F', '\u202C', '\u2069');
        foreach (string name in PrivateNames)
            // "Private" and "Gizli" alone are everyday words: only in brackets.
            if (end.EndsWith("(" + name + ")", StringComparison.OrdinalIgnoreCase) ||
                (name.IndexOf(' ') > 0 && end.EndsWith(name, StringComparison.OrdinalIgnoreCase))) return true;
        return false;
    }

    // The name of a Chromium browser's profile button in a private window.
    public static bool IsPrivateButtonName(string name)
    {
        if (name.Contains("InPrivate")) return true;
        foreach (string word in PrivateNames)
            if (name.StartsWith(word, StringComparison.OrdinalIgnoreCase) ||
                (word != "Private" && word != "Gizli" && name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0)) return true;
        return false;
    }

    // The log without the names of websites, to paste into a public report: "site1", "site2"... A name is parts with dots
    // whose last part starts with a letter (not a time or a version), or four numbers; programs and files keep theirs.
    public static string HideSites(string log)
    {
        List<string> seen = new List<string>();
        return Regex.Replace(log, @"(?<![\w\\/.-])((?:[\w-]+\.)+[^\W\d_][\w-]*|\d+(?:\.\d+){3})(?![\w.-]*\\)", delegate(Match m)
        {
            string name = m.Value.ToLowerInvariant();
            if (Regex.IsMatch(name, @"\.(exe|txt|dll|tmp|bat)$")) return m.Value;
            if (!seen.Contains(name)) seen.Add(name);
            return "site" + (seen.IndexOf(name) + 1);
        });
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
        check(IsPrivateTitle("x - Google Chrome (\u05D2\u05DC\u05D9\u05E9\u05D4 \u05D1\u05E1\u05EA\u05E8)\u200F") && IsPrivateTitle("x \u2014 Navigation priv\u00E9e") &&
            IsPrivateTitle("x - Google Chrome (Inkognito)") && IsPrivateButtonName("Inc\u00F3gnito"), "private: also in other languages");
        check(!IsPrivateTitle("What is Private") && !IsPrivateTitle("Inkognito - Google Chrome") && !IsPrivateButtonName("Personal"),
            "private: the same words in a page's title don't count");
        check(HideSites("12:01:02.123  focus mail.google.com: x -> y\n12:01  focus github.com: z, chrome.exe 1.6.3 C:\\A b\\layouts.txt\nauto switch mail.google.com 192.168.1.7") ==
            "12:01:02.123  focus site1: x -> y\n12:01  focus site2: z, chrome.exe 1.6.3 C:\\A b\\layouts.txt\nauto switch site1 site3",
            "log: websites' names are left out of the copy");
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

    // Does a password field have the focus, in any program that answers UI Automation (browsers, web pages in apps)?
    // Can be slow: not for the UI thread.
    public static bool IsPasswordFocused()
    {
        try
        {
            AutomationElement focus = AutomationElement.FocusedElement;
            return focus != null && focus.Current.IsPassword;
        }
        catch (Exception) { return false; }
    }

    [StructLayout(LayoutKind.Sequential)] struct PROPERTYKEY { public Guid Set; public int Id; }
    [StructLayout(LayoutKind.Sequential)] struct PROPVARIANT { public ushort Type, R1, R2, R3; public IntPtr Value, Rest; }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PROPERTYKEY key);
        void GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
    }
    [DllImport("shell32.dll", PreserveSig = false)]
    static extern void SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, out IPropertyStore store);
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT value);

    // Firefox gives its private windows their own taskbar id, "...;PrivateBrowsingAUMID", whatever its language.
    public static bool IsFirefoxPrivate(IntPtr hwnd, string exe)
    {
        if (exe != "firefox.exe") return false;
        try
        {
            Guid iid = typeof(IPropertyStore).GUID;
            IPropertyStore store;
            SHGetPropertyStoreForWindow(hwnd, ref iid, out store);
            PROPERTYKEY key = new PROPERTYKEY();   // PKEY_AppUserModel_ID
            key.Set = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
            key.Id = 5;
            PROPVARIANT value;
            store.GetValue(ref key, out value);
            string id = value.Type == 31 /* VT_LPWSTR */ ? Marshal.PtrToStringUni(value.Value) : "";
            PropVariantClear(ref value);
            Marshal.ReleaseComObject(store);
            return id.EndsWith(";PrivateBrowsingAUMID", StringComparison.Ordinal);
        }
        catch (Exception) { return false; }
    }

    // A private window (InPrivate, Incognito, Private Browsing): nothing seen in it is saved. The title says so, and in
    // Chrome, Edge and Brave the profile button too. The others don't have that button: looking for it would search the whole page.
    public static bool IsPrivateWindow(IntPtr hwnd, string exe)
    {
        if (Browsers.IsPrivateTitle(TitleOf(hwnd)) || IsFirefoxPrivate(hwnd, exe)) return true;
        if (exe != "chrome.exe" && exe != "msedge.exe" && exe != "brave.exe") return false;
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
