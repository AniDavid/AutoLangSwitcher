using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

// "Start with Windows". Uses a scheduled task "at log on, run with highest privileges", because
// Windows does not start admin programs from the normal Run list and would show UAC at every log on.
// Older versions (named KeyboardMemory) used the Run key and later a "KeyboardMemory" task pointing
// at the old exe; both are still detected so they can be removed or migrated.
// Only a copy in Program Files, where changing the exe needs admin rights, is started with them. Anywhere else any program
// could replace the exe and get admin rights at the next log on, so there the task runs without.
static class Startup
{
    const string TaskName = "AutoLangSwitcher";
    const string LegacyTaskName = "KeyboardMemory";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunValue = "KeyboardMemory";

    // Each check below starts schtasks.exe, so callers should avoid repeating them.
    public static bool IsEnabled
    {
        get { return HasTask || HasLegacy; }
    }

    public static bool HasTask
    {
        get { return TaskExists(TaskName); }
    }

    // Startup entry left by the old KeyboardMemory app.
    public static bool HasLegacy
    {
        get { return TaskExists(LegacyTaskName) || RunKeyExists(); }
    }

    public static void Disable()
    {
        RunSchtasks("/delete /tn " + TaskName + " /f");
        DeleteLegacy();
    }

    // Creates the scheduled task (needs admin) and removes the old entries on success.
    // Returns 0 on success, else an error code.
    public static int Enable()
    {
        int code = CreateTask();
        if (code == 0) DeleteLegacy();
        return code;
    }

    static void DeleteLegacy()
    {
        if (TaskExists(LegacyTaskName)) RunSchtasks("/delete /tn " + LegacyTaskName + " /f");
        DeleteRunKey();
    }

    static int CreateTask()
    {
        string user = SecurityElement.Escape(LogonUser());
        string level = IsProtected(Application.ExecutablePath) ? "HighestAvailable" : "LeastPrivilege";
        string exe = SecurityElement.Escape(Application.ExecutablePath);
        string xml =
"<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
"<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
"  <RegistrationInfo><Description>AutoLangSwitcher - restores each app's keyboard layout</Description></RegistrationInfo>\r\n" +
"  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + user + "</UserId></LogonTrigger></Triggers>\r\n" +
"  <Principals><Principal id=\"Author\"><UserId>" + user + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>" + level + "</RunLevel></Principal></Principals>\r\n" +
"  <Settings>\r\n" +
"    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
"    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
"    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
"    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
"    <Priority>7</Priority>\r\n" +
"  </Settings>\r\n" +
"  <Actions Context=\"Author\"><Exec><Command>" + exe + "</Command><Arguments>--no-elevate</Arguments></Exec></Actions>\r\n" +
"</Task>\r\n";
        // Handed to Windows directly: schtasks.exe would read it from a file, which another program could change first.
        try
        {
            AutoLangSwitcherContext.Invoke(TaskFolder(), "RegisterTask", TaskName, xml, 6 /* create or update */, null, null, 3 /* interactive token */);
            return 0;
        }
        catch (Exception ex) { return Marshal.GetHRForException(ex.GetBaseException()); }
    }

    static object TaskFolder()
    {
        object service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
        AutoLangSwitcherContext.Invoke(service, "Connect");
        return AutoLangSwitcherContext.Invoke(service, "GetFolder", "\\");
    }

    // Is there a startup task that Enable would make differently? See the other IsOutdated.
    public static bool IsOutdated()
    {
        try
        {
            object task = AutoLangSwitcherContext.Invoke(TaskFolder(), "GetTask", TaskName);
            return IsOutdated((string)AutoLangSwitcherContext.Invoke(task, "Xml"), Application.ExecutablePath, File.Exists);
        }
        catch { return false; }   // no task
    }

    // It starts an exe that is gone, or an unprotected copy while this one is protected; or it starts this exe with the wrong
    // rights (earlier versions always asked for admin rights).
    static bool IsOutdated(string xml, string me, Predicate<string> exists)
    {
        string exe = WebUtility.HtmlDecode(Regex.Match(xml, "<Command>(.*?)</Command>").Groups[1].Value).Trim('"');
        if (!exists(exe) || (IsProtected(me) && !IsProtected(exe))) return true;
        return exe.Equals(me, StringComparison.OrdinalIgnoreCase) && xml.Contains("HighestAvailable") != IsProtected(me);
    }

    // Is this file in Program Files, where only an administrator can change it?
    public static bool IsProtected(string path)
    {
        foreach (Environment.SpecialFolder f in new Environment.SpecialFolder[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            string dir = Environment.GetFolderPath(f);
            if (dir != "" && Path.GetFullPath(path).StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    // The user who is logged on. Not always the one this program runs as: with a standard account, the admin prompt asks for
    // an administrator's password and the program then runs as that administrator.
    static string LogonUser()
    {
        string me;
        using (WindowsIdentity id = WindowsIdentity.GetCurrent()) me = id.Name;
        string name = SessionInfo(5 /* WTSUserName */), domain = SessionInfo(7 /* WTSDomainName */);
        return string.IsNullOrEmpty(name) || me.EndsWith("\\" + name, StringComparison.OrdinalIgnoreCase) ? me : domain + "\\" + name;
    }

    static string SessionInfo(int what)
    {
        IntPtr text;
        int bytes;
        if (!WTSQuerySessionInformation(IntPtr.Zero, -1 /* this session */, what, out text, out bytes)) return null;
        try { return Marshal.PtrToStringUni(text); }
        finally { WTSFreeMemory(text); }
    }

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode)]
    static extern bool WTSQuerySessionInformation(IntPtr server, int session, int info, out IntPtr text, out int bytes);
    [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr memory);

    public static void SelfTest(Action<bool, string> check)
    {
        string installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"A & B\a.exe"), copy = @"C:\Tools\a.exe";
        check(IsProtected(installed) && !IsProtected(copy) && !IsProtected(Path.Combine(Path.GetDirectoryName(installed), @"..\..\Tools\a.exe")),
            "startup: only a copy in Program Files gets admin rights");
        Func<string, bool, string> task = delegate(string exe, bool admin)
        { return "<RunLevel>" + (admin ? "HighestAvailable" : "LeastPrivilege") + "</RunLevel><Command>" + SecurityElement.Escape(exe) + "</Command>"; };
        Predicate<string> all = delegate { return true; }, gone = delegate { return false; };
        check(!IsOutdated(task(installed, true), installed, all) && !IsOutdated(task(copy, false), copy, all) && !IsOutdated(task(installed, true), copy, all),
            "startup: a good task is kept");
        check(IsOutdated(task(copy, true), copy, all) && IsOutdated(task(copy, true), installed, all) && IsOutdated(task(installed, true), copy, gone),
            "startup: a task with the wrong rights or a missing exe is made again");
        check(LogonUser().EndsWith("\\" + SessionInfo(5), StringComparison.OrdinalIgnoreCase), "startup: the logged on user is known");
    }

    static bool TaskExists(string name)
    {
        return RunSchtasks("/query /tn " + name) == 0;
    }

    static int RunSchtasks(string args)
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo("schtasks.exe", args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                p.StandardOutput.ReadToEnd();
                p.StandardError.ReadToEnd();
                p.WaitForExit();
                return p.ExitCode;
            }
        }
        catch { return -1; }
    }

    static bool RunKeyExists()
    {
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, false))
            return k != null && k.GetValue(RunValue) != null;
    }

    static void DeleteRunKey()
    {
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
            if (k != null) k.DeleteValue(RunValue, false);
    }
}
