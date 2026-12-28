// AutoLangSwitcher (formerly KeyboardMemory) - remembers the keyboard layout (input language)
// you last used in each application and restores it when that application gets focus again.
//
// Build: run build.bat (uses the C# compiler that ships with Windows / .NET Framework 4.x),
//        or open AutoLangSwitcher.sln (builds both net48 and net10.0-windows).
// Data:  %APPDATA%\AutoLangSwitcher\layouts.txt (read from %APPDATA%\KeyboardMemory until the first save)
//
// Written for the C# 5 compiler in .NET Framework 4.x (no newer syntax on purpose).

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Threading;
using System.Reflection;
using System.Windows.Forms;

// The one place the version is set: shown in About, and the installer reads it from the exe.
[assembly: AssemblyVersion("1.8.0")]
[assembly: AssemblyTitle("AutoLangSwitcher")]

static class Program
{
    const string MutexName = "AutoLangSwitcher_SingleInstance_7F3A";
    const string LegacyMutexName = "KeyboardMemory_SingleInstance_7F3A";   // older KeyboardMemory.exe

    [STAThread]
    static void Main(string[] args)
    {
        // Draw at the screen's real resolution, so text is sharp on scaled (125%, 150%) screens instead of stretched.
        Win32.SetProcessDPIAware();

        bool restarted = HasArg(args, "--restarted");    // relaunched by "Restart as administrator"
        bool noElevate = HasArg(args, "--no-elevate");   // never show the admin prompt
        bool welcome = HasArg(args, "--welcome");        // show the first-start Welcome window anyway (for testing)
        // Started after an update, which the installer may have done already: then there is nothing to say.
        bool afterUpdate = HasArg(args, "--after-update");

        // Checks Smart Keyboard Auto Switch; run with the output piped, e.g. AutoLangSwitcher.exe --selftest | more
        if (HasArg(args, "--selftest"))
        {
            // --load-layouts: load the English and Hebrew keyboards for this session first, so the typing tests
            // run on a PC without them (the GitHub build machine). Not for normal use.
            if (HasArg(args, "--load-layouts"))
                foreach (string klid in new string[] { "00000409", "0000040D" })
                    Win32.LoadKeyboardLayout(klid, 0x80);   // KLF_NOTELLSHELL
            int fails = AutoLangSwitcherContext.SmartSelfTest(Console.Out);
            // After the typing tests, which more keyboards would change.
            if (HasArg(args, "--load-layouts")) fails += AutoLangSwitcherContext.ChartSelfTest(Console.Out);
            Environment.Exit(fails);
            return;
        }

        // Pictures of the Settings tabs for the Help tab: AutoLangSwitcher.exe --screenshots <folder>
        if (args.Length == 2 && args[0] == "--screenshots")
        {
            AutoLangSwitcherContext.TakeScreenshots(args[1]);
            return;
        }

        // The Help tab as a web page, for the download site: AutoLangSwitcher.exe --help-page docs\help.html
        if (args.Length == 2 && args[0] == "--help-page")
        {
            AutoLangSwitcherContext.SaveHelpPage(args[1]);
            return;
        }

        // Two copies (or the old KeyboardMemory.exe and this one) would fight over the layout.
        if (IsAlreadyRunning(LegacyMutexName) || (!restarted && IsAlreadyRunning(MutexName)))
        {
            if (!afterUpdate) ShowAlreadyRunning();
            return;
        }

        // Ask for admin rights so layouts can also be switched in apps running as administrator.
        // If the user says No in the UAC prompt, keep running without admin rights.
        if (!Elevation.IsElevated && !noElevate && Elevation.RelaunchElevated(((restarted ? "--restarted " : "") + (welcome ? "--welcome " : "") + (afterUpdate ? "--after-update" : "")).Trim()))
            return;

        bool createdNew;
        using (Mutex mutex = new Mutex(true, MutexName, out createdNew))
        {
            if (!createdNew && restarted)
            {
                // The previous instance is shutting down; wait for it.
                try { createdNew = mutex.WaitOne(10000); }
                catch (AbandonedMutexException) { createdNew = true; }
            }
            if (!createdNew)
            {
                if (!afterUpdate) ShowAlreadyRunning();
                return;
            }
            Application.EnableVisualStyles();
            Application.Run(new AutoLangSwitcherContext(welcome));
        }
    }

    static void ShowAlreadyRunning()
    {
        // Closes by itself after 10 seconds, so copies nobody answers do not pile up in memory.
        using (new System.Threading.Timer(delegate { Environment.Exit(0); }, null, 10000, Timeout.Infinite))
            MessageBox.Show("AutoLangSwitcher (or the older Keyboard Memory) is already running - see the tray icon.",
                "AutoLangSwitcher", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    static bool IsAlreadyRunning(string mutexName)
    {
        try { using (Mutex.OpenExisting(mutexName)) { } return true; }
        catch (WaitHandleCannotBeOpenedException) { return false; }
        catch (UnauthorizedAccessException) { return true; }   // exists, owned by an admin instance
        catch { return false; }
    }

    static bool HasArg(string[] args, string name)
    {
        foreach (string a in args) if (string.Equals(a, name, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}

static class Elevation
{
    // Cannot change while the process runs, so compute it once.
    public static readonly bool IsElevated = CheckElevated();

    static bool CheckElevated()
    {
        using (WindowsIdentity id = WindowsIdentity.GetCurrent())
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    // Starts a new copy with the UAC prompt. Returns false if the user declined.
    public static bool RelaunchElevated(string args)
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath, args);
            psi.UseShellExecute = true;
            psi.Verb = "runas";
            using (Process.Start(psi)) { }
            return true;
        }
        catch (Win32Exception) { return false; }   // "No" in the UAC prompt
    }
}
