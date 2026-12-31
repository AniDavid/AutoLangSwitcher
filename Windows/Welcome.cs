using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

// First start for this Windows user: a small window with the main General choices. Upgrades keep the saved
// settings, so it shows once, whether the app came from winget, the MSI or build.bat.
partial class AutoLangSwitcherContext
{
    // Before anything is loaded or saved: no data folder (new or old name) and no settings in the registry.
    static bool IsFirstRun()
    {
        if (Directory.Exists(DataDir) || File.Exists(LegacyDataFile)) return false;
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(SettingsKey))
                return k == null || OnlyInstallerValues(k.GetValueNames());
        }
        catch { return false; }
    }

    // Values that are not settings: the MSI writes the Start menu shortcut's before the app first runs, and IsUpdated its own.
    static bool OnlyInstallerValues(string[] names)
    {
        foreach (string n in names) if (n != "StartMenuShortcut" && n != "WhatsNewShown") return false;
        return true;
    }

    static void WelcomeSelfTest(Action<bool, string> check)
    {
        check(OnlyInstallerValues(new string[0]) && OnlyInstallerValues(new string[] { "StartMenuShortcut", "WhatsNewShown" }),
            "welcome: a new install (only the installer's value) is a first start");
        check(!OnlyInstallerValues(new string[] { "StartMenuShortcut", "CheckForUpdates" }),
            "welcome: saved settings mean it is not");
    }

    // fresh: a new install, so Start with Windows is suggested; otherwise (--welcome) it shows the current settings.
    void ShowWelcome(bool fresh)
    {
        Form form = new Form();
        form.Text = "Welcome to " + Title;
        form.Icon = tray.Icon;
        form.StartPosition = FormStartPosition.CenterScreen;
        form.FormBorderStyle = FormBorderStyle.FixedDialog;
        form.MaximizeBox = form.MinimizeBox = false;
        form.AutoSize = true;
        form.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        form.TopMost = true;   // it opens from the tray, behind whatever program is in front

        FlowLayoutPanel panel = new FlowLayoutPanel();
        panel.FlowDirection = FlowDirection.TopDown;
        panel.WrapContents = false;
        panel.AutoSize = true;
        panel.Padding = new Padding(12);

        Label intro = new Label();
        intro.AutoSize = true;
        intro.MaximumSize = new Size(520, 0);
        intro.Margin = new Padding(3, 0, 3, 12);
        intro.Text = Title + " remembers the keyboard language you use in each program and switches back to it " +
            "when you return. Choose how it should run. You can change these later on the General tab of Settings " +
            "(double-click the keyboard icon in the tray).";

        CheckBox startupBox = new CheckBox();
        startupBox.Text = "Start with Windows";
        startupBox.AutoSize = true;
        startupBox.Checked = fresh || Startup.IsEnabled;

        CheckBox updatesBox = new CheckBox();
        updatesBox.Text = "Check for updates once a day";
        updatesBox.AutoSize = true;
        updatesBox.Checked = autoUpdateCheck;

        CheckBox smartBox = new CheckBox();
        smartBox.Text = "Smart Keyboard Auto Switch: fix words typed in the wrong keyboard language";
        smartBox.AutoSize = true;
        smartBox.Margin = new Padding(3, 12, 3, 0);
        smartBox.Checked = smartOn;
        Label smartNote = new Label();
        smartNote.AutoSize = true;
        smartNote.MaximumSize = new Size(500, 0);
        smartNote.Margin = new Padding(20, 0, 3, 3);
        smartNote.ForeColor = SystemColors.GrayText;
        smartNote.Text = "Reads your typing to check each finished word. Nothing is saved or sent.";
        RadioButton suggestRadio = new RadioButton();
        suggestRadio.Text = "Only suggest (press the fix key to fix the word)";
        suggestRadio.AutoSize = true;
        suggestRadio.Margin = new Padding(20, 3, 3, 0);
        suggestRadio.Checked = !smartAuto;
        RadioButton autoRadio = new RadioButton();
        autoRadio.Text = "Fix automatically";
        autoRadio.AutoSize = true;
        autoRadio.Margin = new Padding(20, 0, 3, 3);
        autoRadio.Checked = smartAuto;
        FlowLayoutPanel keyRow = new FlowLayoutPanel();
        keyRow.AutoSize = true;
        keyRow.Margin = new Padding(17, 3, 3, 0);
        Label keyLabel = new Label();
        keyLabel.Text = "Fix key:";
        keyLabel.AutoSize = true;
        keyLabel.Margin = new Padding(3, 6, 3, 0);
        ComboBox keyBox = new ComboBox();
        keyBox.DropDownStyle = ComboBoxStyle.DropDownList;
        foreach (FixKey k in FixKeys) keyBox.Items.Add(k.Name);
        keyBox.SelectedIndex = fixKey;
        keyRow.Controls.Add(keyLabel);
        keyRow.Controls.Add(keyBox);
        EventHandler smartChanged = delegate
        {
            suggestRadio.Enabled = autoRadio.Enabled = keyBox.Enabled = smartBox.Checked;
        };
        smartBox.CheckedChanged += smartChanged;
        smartChanged(null, null);

        Button ok = new Button();
        ok.Text = "OK";
        ok.DialogResult = DialogResult.OK;
        ok.Margin = new Padding(3, 16, 3, 3);
        form.AcceptButton = ok;

        panel.Controls.AddRange(new Control[] { intro, startupBox, updatesBox, smartBox, smartNote, suggestRadio, autoRadio, keyRow, ok });
        form.Controls.Add(panel);

        if (form.ShowDialog() == DialogResult.OK)
        {
            if (startupBox.Checked != Startup.IsEnabled) SetStartup(startupBox.Checked);
            SetAutoUpdateCheck(updatesBox.Checked);
            SetSmart(smartBox.Checked, autoRadio.Checked, keyBox.SelectedIndex);
            Log("welcome: start with Windows " + Startup.IsEnabled + ", update checks " + updatesBox.Checked +
                ", smart switch " + smartBox.Checked);
        }
        else
        {
            // Closed without OK: keep the defaults (a new install starts with Windows), but don't ask again.
            if (fresh && !Startup.IsEnabled) SetStartup(true);
            SetAutoUpdateCheck(autoUpdateCheck);
            Log("welcome: closed, defaults kept");
        }
        form.Dispose();
    }
}
