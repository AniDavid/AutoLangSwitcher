using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

// Check for updates: asks GitHub for the latest release's version. Nothing about the user is sent.
partial class AutoLangSwitcherContext
{
    const string ReleasesPage = "https://github.com/AniDavid/AutoLangSwitcher/releases/latest";
    const string DownloadPage = "https://anidavid.github.io/AutoLangSwitcher/";
    const string LatestApi = "https://api.github.com/repos/AniDavid/AutoLangSwitcher/releases/latest";

    bool autoUpdateCheck = true;
    string newVersion;            // a newer release, once found
    bool updateBalloon;           // the balloon on screen is the update one
    ToolStripMenuItem updateItem;
    readonly Timer updateTimer = new Timer();

    void StartUpdateChecks()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(SettingsKey))
                if (k != null) autoUpdateCheck = Convert.ToInt32(k.GetValue("CheckForUpdates", 1)) == 1;
        }
        catch (Exception ex) { Log("could not read the update setting: " + ex.Message); }

        tray.BalloonTipClicked += delegate { if (updateBalloon) GetUpdate(true); };
        tray.BalloonTipClosed += delegate { updateBalloon = false; };

        // First check a minute after start (the network may not be up yet at login), then once a day.
        updateTimer.Interval = 60 * 1000;
        updateTimer.Tick += delegate
        {
            updateTimer.Interval = 24 * 60 * 60 * 1000;
            if (autoUpdateCheck && newVersion == null) CheckForUpdates(false);
        };
        updateTimer.Start();
    }

    void SetAutoUpdateCheck(bool on)
    {
        autoUpdateCheck = on;
        try
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(SettingsKey))
                k.SetValue("CheckForUpdates", on ? 1 : 0, RegistryValueKind.DWord);
        }
        catch (Exception ex) { Log("could not save the update setting: " + ex.Message); }
    }

    // Tray menu item: checks now, or gets the newer version once it is known.
    void UpdateMenuClicked()
    {
        if (newVersion != null) GetUpdate(true);
        else CheckForUpdates(true);
    }

    // Installed with the MSI (by winget or by hand) and winget is there: winget can upgrade it. A copy built
    // with build.bat, or one without winget, gets the download page instead.
    static bool CanWingetUpgrade()
    {
        string installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "AutoLangSwitcher");
        return string.Equals(Path.GetDirectoryName(Application.ExecutablePath), installed, StringComparison.OrdinalIgnoreCase) &&
            File.Exists(WingetPath);
    }

    static string WingetPath
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\winget.exe"); }
    }

    // What the console window runs: the upgrade, then this app again. winget is run by its full path, as its folder isn't
    // in every user's PATH. On failure (winget is broken, or doesn't list the new version yet, a little while after the
    // GitHub release) it opens the download page and waits for a key, so the message can be read.
    static string WingetCommand(string winget, string exe)
    {
        return "/c \"\"" + winget + "\" upgrade --id AniDavid.AutoLangSwitcher --exact --accept-source-agreements --accept-package-agreements" +
            " || (echo. & echo winget could not install the update. Opening the download page: run the installer from there." +
            " & start \"\" \"" + ReleasesPage + "\" & pause) & start \"\" \"" + exe + "\" --after-update\"";   // || also catches winget's negative error codes
    }

    void GetUpdate(bool ask)
    {
        if (!CanWingetUpgrade()) { OpenReleasesPage(); return; }
        if (ask && MessageBox.Show("Install version " + newVersion + " now with winget?\n\nAutoLangSwitcher closes, and starts again " +
            "when the installer is done. Windows may ask for permission.", Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        try
        {
            Process.Start(new ProcessStartInfo("cmd.exe", WingetCommand(WingetPath, Application.ExecutablePath)) { UseShellExecute = true });
            Log("update: winget upgrade to " + newVersion + " started, closing");
            ExitThread();   // the installer can't replace a running exe
        }
        catch (Exception ex)
        {
            Log("could not start winget: " + ex.Message);
            OpenReleasesPage();
        }
    }

    void CheckForUpdates(bool manual)
    {
        Task.Run(() => FetchLatestVersion()).ContinueWith(t =>
        {
            if (t.IsFaulted)
            {
                string why = t.Exception.GetBaseException().Message;
                Log("update check failed: " + why);
                if (manual)
                    MessageBox.Show("Could not check for updates:\n" + why, Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Version current = typeof(AutoLangSwitcherContext).Assembly.GetName().Version;
            Version latest = new Version(t.Result);
            if (!IsNewer(latest, current))
            {
                Log("update check: " + current.ToString(3) + " is the latest version");
                if (manual)
                    MessageBox.Show("You have the latest version (" + current.ToString(3) + ").", Title,
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            newVersion = t.Result;
            bool winget = CanWingetUpgrade();
            updateItem.Text = (winget ? "Install version " : "Download version ") + newVersion + "...";
            ShowUpdateBadge();
            Log("update check: version " + newVersion + " is available");
            if (manual)
            {
                if (MessageBox.Show("Version " + newVersion + " is available (you have " + current.ToString(3) + ").\n\n" +
                    (winget ? "Install it now with winget? AutoLangSwitcher closes, and starts again when the installer is done. " +
                              "Windows may ask for permission." : "Open the download page?"),
                    Title, MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                    GetUpdate(false);
            }
            else
            {
                updateBalloon = true;
                noteBalloon = false;
                tray.ShowBalloonTip(15000, Title, "Version " + newVersion + " is available. Click here to " +
                    (winget ? "install" : "download") + " it.", ToolTipIcon.Info);
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // A red dot on the tray icon and next to the menu item. It stays until the new version is installed.
    void ShowUpdateBadge()
    {
        normalIcon = MakeIcon(false, true);
        capsIcon = MakeIcon(true, true);
        tray.Icon = capsOn ? capsIcon : normalIcon;
        updateItem.Image = normalIcon.ToBitmap();
        UpdateTooltip();
    }

    static string FetchLatestVersion()
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        using (WebClient wc = new WebClient())
        {
            wc.Headers[HttpRequestHeader.UserAgent] = "AutoLangSwitcher";   // GitHub refuses requests without one
            wc.Encoding = Encoding.UTF8;
            string v = VersionOfRelease(wc.DownloadString(LatestApi));
            if (v == null) throw new Exception("GitHub's reply has no version number");
            return v;
        }
    }

    // "tag_name": "v1.2.1" -> "1.2.1"
    static string VersionOfRelease(string json)
    {
        Match m = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"v?(\\d+(\\.\\d+){1,3})\"");
        return m.Success ? m.Groups[1].Value : null;
    }

    // Compares the first three parts only: the exe's version is 1.2.1.0, the tag is 1.2.1.
    static bool IsNewer(Version latest, Version current)
    {
        return new Version(latest.Major, latest.Minor, Math.Max(latest.Build, 0)).CompareTo(
            new Version(current.Major, current.Minor, Math.Max(current.Build, 0))) > 0;
    }

    void OpenReleasesPage() { OpenPage(ReleasesPage); }

    void OpenPage(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Log("could not open the download page: " + ex.Message); }
    }

    static void UpdateSelfTest(Action<bool, string> check)
    {
        check(VersionOfRelease("{\"url\":\"x\",\"tag_name\": \"v1.2.1\",\"name\":\"1.2.1\"}") == "1.2.1", "update check reads 'v1.2.1' from GitHub's reply");
        check(VersionOfRelease("{\"tag_name\":\"nightly\"}") == null, "update check ignores a tag that isn't a version");
        check(IsNewer(new Version("1.2.2"), new Version("1.2.1.0")), "1.2.2 is newer than 1.2.1.0");
        check(IsNewer(new Version("1.10.0"), new Version("1.9.0.0")), "1.10.0 is newer than 1.9.0.0");
        check(!IsNewer(new Version("1.2.1"), new Version("1.2.1.0")), "1.2.1 is not newer than 1.2.1.0");
        check(WingetCommand(@"C:\Users\A B\winget.exe", "x.exe").StartsWith("/c \"\"C:\\Users\\A B\\winget.exe\" upgrade "),
            "winget is run by its full path (quoted), so it needn't be in the PATH");
        check(WingetCommand("winget.exe", @"C:\Program Files\AutoLangSwitcher\AutoLangSwitcher.exe").EndsWith(
            "& start \"\" \"C:\\Program Files\\AutoLangSwitcher\\AutoLangSwitcher.exe\" --after-update\""),
            "after winget upgrade, the installed app is started again (its path quoted)");
    }
}
