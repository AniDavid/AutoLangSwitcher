using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Text;
using System.Windows.Forms;

// Settings window: everything is shown inside the app, because opening files in another program
// (Notepad, Explorer) fails from this elevated process on some Windows 11 machines.
partial class AutoLangSwitcherContext
{
    Form settingsForm;
    TabControl settingsTabs;

    // Tray menu > Help: the Settings window, on the Help tab.
    void ShowHelp() { ShowSettingsTab("Help"); }

    void ShowSettingsTab(string name)
    {
        ShowSettings();
        foreach (TabPage page in settingsTabs.TabPages)
            if (page.Text == name) settingsTabs.SelectedTab = page;
    }

    // Apps tab: the menu for the selected programs (right-click, double-click, or the menu key).
    ContextMenuStrip AppMenu(List<string> exes, bool sites, Action done)
    {
        ContextMenuStrip menu = new ContextMenuStrip();
        // Lock to > and Start in >, each with the installed languages and None; ticks show what the programs have now.
        foreach (bool lockRule in new bool[] { true, false })
        {
            ToolStripMenuItem sub = new ToolStripMenuItem(lockRule ? "Lock to (every time it comes to the front)" : "Start in (when it opens)");
            IntPtr now = SameRule(exes, lockRule);
            foreach (IntPtr hkl in Win32.Layouts())
            {
                IntPtr choice = hkl;
                ToolStripMenuItem item = new ToolStripMenuItem(LayoutLabel(hkl), null, delegate { SetRule(exes, lockRule, choice); done(); });
                item.Checked = now == hkl;
                sub.DropDownItems.Add(item);
            }
            sub.DropDownItems.Add(new ToolStripSeparator());
            ToolStripMenuItem none = new ToolStripMenuItem(lockRule ? "No lock" : "No start language", null,
                delegate { SetRule(exes, lockRule, IntPtr.Zero); done(); });
            none.Checked = now == IntPtr.Zero;
            sub.DropDownItems.Add(none);
            sub.Enabled = !sites || sitesOn;   // websites' rules do nothing while the feature is off
            menu.Items.Add(sub);
        }
        if (!sites) AddSmartItem(menu, exes, done);
        menu.Items.Add(new ToolStripSeparator());
        string what = sites ? (exes.Count == 1 ? "website" : "websites") : (exes.Count == 1 ? "program" : "programs");
        menu.Items.Add((exes.Count == 1 ? "Forget this " : "Forget these ") + what, null, delegate
        {
            foreach (string exe in exes) { map.Remove(exe); addedSites.Remove(exe); }
            RemoveRules(exes);
            SaveNow();
            done();
        });
        return menu;
    }

    void AddSmartItem(ContextMenuStrip menu, List<string> exes, Action done)
    {
        menu.Items.Add(new ToolStripSeparator());
        bool allOff = exes.TrueForAll(delegate(string exe) { return offApps.Contains(exe); });
        menu.Items.Add(allOff ? "Turn smart switch on here" : "Turn smart switch off here", null,
            delegate { SetAppsOff(exes, !allOff); done(); });
    }

    // Websites typed on the Sites tab that have no language or rule yet; shown until the app exits.
    readonly HashSet<string> addedSites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    // The lock (or start language) all these programs share, IntPtr.Zero if none; new IntPtr(-1) if they differ.
    IntPtr SameRule(List<string> exes, bool lockRule)
    {
        IntPtr same = IntPtr.Zero;
        for (int i = 0; i < exes.Count; i++)
        {
            LangRule r;
            IntPtr v = rules.TryGetValue(exes[i], out r) ? (lockRule ? r.Lock : r.Start) : IntPtr.Zero;
            if (i == 0) same = v;
            else if (v != same) return new IntPtr(-1);
        }
        return same;
    }

    // Apps tab colours: a cell with a rule gets a pale tint (blue for Start in, amber for Locked to); "None" is grey.
    // The colour only repeats what the text says.
    static readonly Color StartTint = Color.FromArgb(225, 237, 255), LockTint = Color.FromArgb(255, 238, 208);
    static readonly Color StartText = Color.FromArgb(26, 95, 180), LockText = Color.FromArgb(170, 100, 0);

    static void StyleRuleCell(DataGridViewCell cell, bool lockColumn)
    {
        bool set = cell.Value is string && (string)cell.Value != NoRule;
        cell.Style.BackColor = !set ? Color.Empty : lockColumn ? LockTint : StartTint;
        cell.Style.ForeColor = set ? Color.Empty : SystemColors.GrayText;
    }

    // The Apps tab (programs) or the Sites tab (websites in browsers): the same grid of languages and rules.
    TabPage MakeRulesTab(bool sites, out Action fillOut, out DataGridView gridOut)
    {
        // A grid: pick a language in the Start in and Locked to columns, tick or untick Smart switch.
        DataGridView grid = new DataGridView();
        grid.Dock = DockStyle.Fill;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.RowHeadersVisible = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.MultiSelect = true;
        grid.BackgroundColor = SystemColors.Window;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        DataGridViewTextBoxColumn programCol = new DataGridViewTextBoxColumn();
        programCol.HeaderText = sites ? "Website" : "Program";
        programCol.ReadOnly = true;
        programCol.Width = 160;
        DataGridViewTextBoxColumn langCol = new DataGridViewTextBoxColumn();
        langCol.HeaderText = "Language";
        langCol.ReadOnly = true;
        langCol.Width = 105;
        DataGridViewComboBoxColumn startCol = new DataGridViewComboBoxColumn();
        startCol.HeaderText = "Start in";
        startCol.Width = 120;
        startCol.FlatStyle = FlatStyle.Flat;
        DataGridViewComboBoxColumn lockCol = new DataGridViewComboBoxColumn();
        lockCol.HeaderText = "Locked to";
        lockCol.Width = 120;
        lockCol.FlatStyle = FlatStyle.Flat;
        DataGridViewCheckBoxColumn smartCol = new DataGridViewCheckBoxColumn();
        smartCol.HeaderText = "Smart switch";
        smartCol.Width = 80;
        grid.Columns.AddRange(new DataGridViewColumn[] { programCol, langCol, startCol, lockCol });
        if (!sites) grid.Columns.Add(smartCol);   // smart switch is set per program, not per website
        // The two rule columns' headers in the colours of their set cells (see StyleRuleCell).
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersDefaultCellStyle.BackColor = SystemColors.Control;
        startCol.HeaderCell.Style.ForeColor = StartText;
        lockCol.HeaderCell.Style.ForeColor = LockText;
        Button removeAll = MakeButton("Remove all");
        Dictionary<string, IntPtr> layoutOf = new Dictionary<string, IntPtr>();   // dropdown text -> layout
        bool filling = false;
        Label appsHint = new Label();
        List<Control> offOnly = new List<Control>();   // Sites tab: usable only while the feature is on (General tab)
        Action fillApps = delegate
        {
            foreach (Control c in offOnly) c.Enabled = sitesOn;
            if (sites && !sitesOn) appsHint.Text = "Off: each browser has one language. Turn it on on the General tab.";
            else if (sites) appsHint.Text = "Websites you used in a browser. Type one to add it, then choose its language.";
            filling = true;
            grid.Rows.Clear();
            // Remembered programs, plus locked ones that never got a remembered language, by name.
            List<string> exes = new List<string>(map.Keys);
            foreach (string exe in rules.Keys) if (!map.ContainsKey(exe)) exes.Add(exe);
            if (sites) foreach (string site in addedSites) if (!exes.Contains(site)) exes.Add(site);
            exes.RemoveAll(delegate(string exe) { return Browsers.IsSite(exe) != sites; });
            Dictionary<string, string> names = new Dictionary<string, string>();   // looked up once each
            foreach (string exe in exes) names[exe] = DisplayName(exe);
            exes.Sort(delegate(string x, string y) { return string.Compare(names[x], names[y], StringComparison.CurrentCultureIgnoreCase); });
            List<string> choices = new List<string>();
            choices.Add(NoRule);
            layoutOf.Clear();
            foreach (IntPtr hkl in Win32.Layouts())
            {
                choices.Add(LayoutLabel(hkl));
                layoutOf[LayoutLabel(hkl)] = hkl;
            }
            foreach (string exe in exes)
            {
                IntPtr hkl;
                LangRule r;
                rules.TryGetValue(exe, out r);
                int i = grid.Rows.Add(names[exe], map.TryGetValue(exe, out hkl) ? LayoutLabel(hkl) : "");
                if (!sites) grid.Rows[i].Cells[4].Value = !offApps.Contains(exe);
                DataGridViewRow row = grid.Rows[i];
                row.Tag = exe;
                row.Cells[0].ToolTipText = exe;
                for (int c = 2; c <= 3; c++)
                {
                    DataGridViewComboBoxCell cell = (DataGridViewComboBoxCell)row.Cells[c];
                    IntPtr set = r == null ? IntPtr.Zero : c == 2 ? r.Start : r.Lock;
                    cell.Items.AddRange(choices.ToArray());
                    if (set != IntPtr.Zero && !layoutOf.ContainsKey(LayoutLabel(set)))
                    {
                        cell.Items.Add(LayoutLabel(set));   // a keyboard that isn't installed any more
                        layoutOf[LayoutLabel(set)] = set;
                    }
                    cell.Value = set == IntPtr.Zero ? NoRule : LayoutLabel(set);
                    StyleRuleCell(cell, c == 3);
                    if (sites && !sitesOn)
                    {
                        cell.ReadOnly = true;
                        cell.Style.ForeColor = SystemColors.GrayText;
                        cell.Style.BackColor = SystemColors.Control;
                    }
                }
            }
            grid.CurrentCell = null;   // nothing selected until the user clicks
            grid.ClearSelection();
            filling = false;
        };
        // A change in a cell is applied right away.
        grid.CurrentCellDirtyStateChanged += delegate
        {
            if (grid.IsCurrentCellDirty) grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        grid.CellValueChanged += delegate(object sender, DataGridViewCellEventArgs e)
        {
            if (filling || e.RowIndex < 0) return;
            string[] exe = { (string)grid.Rows[e.RowIndex].Tag };
            object v = grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Value;
            if (e.ColumnIndex == 2 || e.ColumnIndex == 3)
            {
                IntPtr hkl;
                if (!layoutOf.TryGetValue(v as string ?? "", out hkl)) hkl = IntPtr.Zero;
                SetRule(exe, e.ColumnIndex == 3, hkl);
                StyleRuleCell(grid.Rows[e.RowIndex].Cells[e.ColumnIndex], e.ColumnIndex == 3);
            }
            else if (e.ColumnIndex == 4) SetAppsOff(exe, !(v is bool && (bool)v));
        };
        // The open dropdown in normal colours, not the grey of a "None" cell.
        grid.EditingControlShowing += delegate(object sender, DataGridViewEditingControlShowingEventArgs e)
        {
            e.CellStyle.ForeColor = SystemColors.WindowText;
            e.CellStyle.BackColor = SystemColors.Window;
        };
        grid.DataError += delegate(object sender, DataGridViewDataErrorEventArgs e) { e.ThrowException = false; };
        // One click on a dropdown cell opens it.
        grid.CellClick += delegate(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || (e.ColumnIndex != 2 && e.ColumnIndex != 3)) return;
            grid.BeginEdit(true);
            ComboBox box = grid.EditingControl as ComboBox;
            if (box != null) box.DroppedDown = true;
        };
        // Right-click (or the menu key) for the menu; it applies to all selected programs.
        Action<Point> showMenu = delegate(Point at)
        {
            List<string> exes = new List<string>();
            foreach (DataGridViewRow row in grid.SelectedRows) exes.Add((string)row.Tag);
            if (exes.Count > 0) AppMenu(exes, sites, fillApps).Show(grid, at);
        };
        grid.CellMouseDown += delegate(object sender, DataGridViewCellMouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right || e.RowIndex < 0 || grid.Rows[e.RowIndex].Selected) return;
            grid.ClearSelection();
            grid.Rows[e.RowIndex].Selected = true;
        };
        grid.MouseUp += delegate(object sender, MouseEventArgs e) { if (e.Button == MouseButtons.Right) showMenu(e.Location); };
        grid.KeyDown += delegate(object sender, KeyEventArgs e)
        {
            if (grid.SelectedRows.Count == 0) return;
            if (e.KeyCode == Keys.Apps || (e.KeyCode == Keys.F10 && e.Shift))
            {
                Rectangle r = grid.GetRowDisplayRectangle(grid.SelectedRows[0].Index, false);
                showMenu(new Point(r.Left + 20, r.Bottom));
                e.Handled = true;
            }
        };
        removeAll.Click += delegate { ForgetAll(sites); fillApps(); };
        appsHint.AutoSize = true;
        appsHint.ForeColor = SystemColors.GrayText;
        appsHint.Margin = new Padding(12, 8, 3, 3);
        appsHint.Text = sites
            ? "Websites you used in a browser. Type one to add it, then choose its language."   // see fillApps when it's off
            : "Click a Start in or Locked to cell to choose a language. Right-click to forget a program,\nor to change several selected programs at once.";
        FlowLayoutPanel bar = MakeButtonBar(removeAll);
        TabPage appsTab = MakeTab(sites ? "Sites" : "Apps", grid, bar);
        if (sites)
        {
            // Add a website before visiting it, to give it a Start in or Locked to language.
            TextBox siteBox = new TextBox();
            siteBox.Width = 160;
            siteBox.Margin = new Padding(12, 5, 3, 3);
            Button add = MakeButton("Add");
            Action addSite = delegate
            {
                string site = Browsers.HostOf(siteBox.Text);
                if (site == null) { MessageBox.Show("Type a website, for example web.whatsapp.com", Title); return; }
                addedSites.Add(site);
                siteBox.Clear();
                fillApps();
            };
            add.Click += delegate { addSite(); };
            siteBox.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode != Keys.Enter) return;
                addSite();
                e.SuppressKeyPress = true;
            };
            offOnly.Add(siteBox);
            offOnly.Add(add);
            bar.Controls.Add(siteBox);
            bar.Controls.Add(add);
        }
        bar.Controls.Add(appsHint);   // the hint sits next to the buttons
        fillOut = fillApps;
        gridOut = grid;
        return appsTab;
    }

    CheckBox pauseBox;   // kept in sync with the tray's Pause item by SetPaused

    void ShowSettings()
    {
        if (settingsForm != null)
        {
            if (settingsForm.WindowState == FormWindowState.Minimized) settingsForm.WindowState = FormWindowState.Normal;
            settingsForm.Activate();
            return;
        }

        Form form = new Form();
        form.Text = Title + " Settings";
        form.Icon = tray.Icon;
        form.StartPosition = FormStartPosition.CenterScreen;
        form.Size = new Size(640, 440);
        form.MinimumSize = new Size(420, 320);

        TabControl tabs = new TabControl();
        tabs.Dock = DockStyle.Fill;

        // ---- Apps and Sites
        DataGridView grid, siteGrid;
        Action fillApps, fillSites;
        TabPage appsTab = MakeRulesTab(false, out fillApps, out grid);
        TabPage sitesTab = MakeRulesTab(true, out fillSites, out siteGrid);

        // ---- General
        pauseBox = new CheckBox();
        pauseBox.Text = "Pause (stop switching languages for now)";
        pauseBox.AutoSize = true;
        pauseBox.AutoCheck = false;   // the state is set by SetPaused, so tray and window agree
        pauseBox.Checked = paused;
        pauseBox.Click += delegate { SetPaused(!paused); };

        CheckBox startupBox = new CheckBox();
        startupBox.Text = "Start with Windows";
        startupBox.AutoSize = true;
        startupBox.AutoCheck = false;   // shows what Windows reports after the change, not the click
        startupBox.Checked = Startup.IsEnabled;
        startupBox.Click += delegate
        {
            form.Cursor = Cursors.WaitCursor;
            startupBox.Checked = SetStartup(!startupBox.Checked);
            form.Cursor = Cursors.Default;
        };

        FlowLayoutPanel general = new FlowLayoutPanel();
        general.Dock = DockStyle.Fill;
        general.FlowDirection = FlowDirection.TopDown;
        general.WrapContents = false;
        general.AutoScroll = true;
        general.Controls.Add(pauseBox);
        general.Controls.Add(startupBox);

        CheckBox updatesBox = new CheckBox();
        updatesBox.Text = "Check for updates once a day";
        updatesBox.AutoSize = true;
        updatesBox.Checked = autoUpdateCheck;
        updatesBox.CheckedChanged += delegate { SetAutoUpdateCheck(updatesBox.Checked); };
        general.Controls.Add(updatesBox);

        CheckBox capsBox = new CheckBox();
        capsBox.Text = "Show an orange A next to the text cursor while Caps Lock is on";
        capsBox.AutoSize = true;
        capsBox.Checked = capsBadgeOn;
        capsBox.CheckedChanged += delegate { SetCapsBadge(capsBox.Checked); };
        general.Controls.Add(capsBox);

        for (int i = 0; i < Charts.GetLength(0); i++)
        {
            if (!HasChart(Charts[i, 0])) continue;
            int chart = i;
            CheckBox chartBox = new CheckBox();
            chartBox.Text = Charts[i, 2];
            chartBox.AutoSize = true;
            chartBox.Checked = chartsOn.Contains(Charts[i, 0]);
            chartBox.CheckedChanged += delegate { SetChart(chart, chartBox.Checked); };
            general.Controls.Add(chartBox);
        }

        CheckBox sitesBox = new CheckBox();
        sitesBox.Text = "Remember the language per website in browsers (the Sites tab)";
        sitesBox.AutoSize = true;
        sitesBox.Checked = sitesOn;
        sitesBox.CheckedChanged += delegate { SetSites(sitesBox.Checked); };
        general.Controls.Add(sitesBox);

        CheckBox menuBox = new CheckBox();
        menuBox.Text = "Show this app's menu on Ctrl + right-click";
        menuBox.AutoSize = true;
        menuBox.Checked = clickMenuOn;
        menuBox.CheckedChanged += delegate { SetClickMenu(menuBox.Checked); };
        general.Controls.Add(menuBox);

        CheckBox smartBox = new CheckBox();
        smartBox.Text = "Smart Keyboard Auto Switch: fix words typed in the wrong keyboard language";
        smartBox.AutoSize = true;
        smartBox.Margin = new Padding(3, 16, 3, 0);
        smartBox.Checked = smartOn;
        Label smartNote = new Label();
        smartNote.AutoSize = true;
        smartNote.Margin = new Padding(20, 0, 3, 3);
        smartNote.ForeColor = SystemColors.GrayText;
        smartNote.Text = "Reads your typing to check each finished word. Nothing is saved or sent, except the word lists on the Words tab.";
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
        keyLabel.Text = "Fix key (also undoes a fix, or changes the last word on request):";
        keyLabel.AutoSize = true;
        keyLabel.Margin = new Padding(3, 6, 3, 0);
        ComboBox keyBox = new ComboBox();
        keyBox.DropDownStyle = ComboBoxStyle.DropDownList;
        foreach (FixKey k in FixKeys) keyBox.Items.Add(k.Name);
        keyBox.SelectedIndex = fixKey;
        keyRow.Controls.Add(keyLabel);
        keyRow.Controls.Add(keyBox);
        // The Words tab: My words (real words the dictionary lacks) above the never-change list (as typed).
        TableLayoutPanel wordLists = new TableLayoutPanel();
        wordLists.Dock = DockStyle.Fill;
        wordLists.ColumnCount = 1;
        wordLists.RowCount = 4;
        wordLists.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        wordLists.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        wordLists.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        wordLists.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        wordLists.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        Label myLabel = new Label();
        myLabel.AutoSize = true;
        myLabel.MaximumSize = new Size(580, 0);
        myLabel.Text = "My words: slang, names and other real words the dictionary doesn't know, in any of your languages. " +
            "Write each word in its own language's letters; one list serves all your keyboards. They are left alone, " +
            "and fixed when typed on the wrong keyboard. One per line.";
        TextBox myBox = new TextBox();
        myBox.Multiline = true;
        myBox.ScrollBars = ScrollBars.Vertical;
        myBox.Dock = DockStyle.Fill;
        myBox.Text = WordsText(myWords);
        // As for the never-change list below: a word added from the menu while the window is open isn't in the box.
        HashSet<string> myShown = new HashSet<string>(myWords, StringComparer.OrdinalIgnoreCase);
        Action fillMine = delegate
        {
            MergeMyWords(myBox.Text, myShown);
            myShown = new HashSet<string>(myWords, StringComparer.OrdinalIgnoreCase);
            myBox.Text = WordsText(myWords);
        };
        myBox.Leave += delegate { fillMine(); };
        form.FormClosing += delegate { MergeMyWords(myBox.Text, myShown); };
        Label keepLabel = new Label();
        keepLabel.AutoSize = true;
        keepLabel.MaximumSize = new Size(580, 0);
        keepLabel.Margin = new Padding(3, 12, 3, 3);
        keepLabel.Text = "Never change these words, written as they come out when typed. A word goes here when you undo its fix.";
        TextBox keepBox = new TextBox();
        keepBox.Multiline = true;
        keepBox.ScrollBars = ScrollBars.Vertical;
        keepBox.Dock = DockStyle.Fill;
        keepBox.Text = KeepWordsText();
        wordLists.Controls.Add(myLabel, 0, 0);
        wordLists.Controls.Add(myBox, 0, 1);
        wordLists.Controls.Add(keepLabel, 0, 2);
        wordLists.Controls.Add(keepBox, 0, 3);
        // The words the box was filled with: an undo while the window is open adds words that the box
        // doesn't show, and saving the box must not drop them.
        HashSet<string> keepShown = new HashSet<string>(keepWords, StringComparer.OrdinalIgnoreCase);
        EventHandler saveKeep = delegate
        {
            MergeKeepWords(keepBox.Text, keepShown);
            keepShown = new HashSet<string>(keepWords, StringComparer.OrdinalIgnoreCase);
            keepBox.Text = KeepWordsText();
        };
        keepBox.Leave += saveKeep;
        form.FormClosing += delegate { MergeKeepWords(keepBox.Text, keepShown); };
        Action enable = delegate
        {
            suggestRadio.Enabled = autoRadio.Enabled = keyBox.Enabled = keepBox.Enabled = myBox.Enabled = smartBox.Checked;
        };
        enable();
        EventHandler smartChanged = delegate
        {
            enable();
            SetSmart(smartBox.Checked, autoRadio.Checked, keyBox.SelectedIndex);
        };
        smartBox.CheckedChanged += smartChanged;
        autoRadio.CheckedChanged += smartChanged;   // fires for both radios, since one turns the other off
        keyBox.SelectedIndexChanged += smartChanged;
        general.Controls.Add(smartBox);
        general.Controls.Add(smartNote);
        general.Controls.Add(suggestRadio);
        general.Controls.Add(autoRadio);
        general.Controls.Add(keyRow);
        Label status = new Label();
        status.AutoSize = true;
        status.Margin = new Padding(3, 16, 3, 3);
        status.Text = Elevation.IsElevated
            ? "Running as administrator."
            : "Not running as administrator: programs that run as administrator can't be switched.";
        general.Controls.Add(status);
        if (!Elevation.IsElevated)
        {
            Button restart = MakeButton("Restart as administrator");
            restart.Click += delegate { RestartAsAdmin(); };
            general.Controls.Add(restart);
        }
        TabPage generalTab = MakeTab("General", general, null);

        // ---- Smart switch off: programs where smart switch leaves the typing alone
        TextBox offBox = new TextBox();
        offBox.Multiline = true;
        offBox.ScrollBars = ScrollBars.Vertical;
        offBox.Dock = DockStyle.Fill;
        offBox.Text = OffAppsText();
        Label offLabel = new Label();
        offLabel.Dock = DockStyle.Top;
        offLabel.Height = 48;
        offLabel.Text = "Smart Keyboard Auto Switch stays off in these programs (exe names, one per line). " +
            "Code editors and terminals are here to start with: keys there can be commands, and auto-complete changes the text.";
        Panel offPanel = new Panel();
        offPanel.Dock = DockStyle.Fill;
        offPanel.Controls.Add(offBox);     // Fill is added first so it docks last
        offPanel.Controls.Add(offLabel);
        Action saveOff = delegate
        {
            SetOffApps(offBox.Text, true);
            offBox.Text = OffAppsText();
        };
        Button saveOffButton = MakeButton("Save");
        saveOffButton.Click += delegate { saveOff(); };
        // Only when edited: the Apps tab may have changed the list since the box was filled.
        offBox.Leave += delegate { if (offBox.Modified) saveOff(); };
        form.FormClosing += delegate { if (offBox.Modified) SetOffApps(offBox.Text, true); };
        TabPage offTab = MakeTab("Smart switch off", offPanel, MakeButtonBar(saveOffButton));

        // ---- Settings file
        TextBox fileBox = MakeTextView();
        Label pathLabel = new Label();
        pathLabel.Dock = DockStyle.Top;
        pathLabel.AutoEllipsis = true;
        pathLabel.Height = 22;
        pathLabel.Text = DataFile;
        Action fillFile = delegate
        {
            Save();   // so the file matches what the app has in memory
            try { fileBox.Text = File.Exists(DataFile) ? File.ReadAllText(DataFile, Encoding.UTF8) : "(no apps remembered yet)"; }
            catch (Exception ex) { fileBox.Text = "Could not read the file: " + ex.Message; }
        };
        Button refreshFile = MakeButton("Refresh");
        refreshFile.Click += delegate { fillFile(); };
        TabPage fileTab = MakeTab("Settings file", fileBox, MakeButtonBar(refreshFile));
        fileTab.Controls.Add(pathLabel);   // added last so it docks first, above the text

        // ---- Log
        RichTextBox logBox = new RichTextBox();
        logBox.Dock = DockStyle.Fill;
        logBox.ReadOnly = true;
        logBox.WordWrap = false;
        logBox.BackColor = SystemColors.Window;
        logBox.Font = new Font(FontFamily.GenericMonospace, 9f);
        Action fillLog = delegate
        {
            logBox.Clear();
            foreach (string line in logLines)
            {
                logBox.SelectionColor = LogColor(line);
                logBox.AppendText(line + "\n");
            }
            logBox.SelectionStart = logBox.TextLength;
            logBox.ScrollToCaret();
        };
        Button refreshLog = MakeButton("Refresh");
        refreshLog.Click += delegate { fillLog(); };
        Button copyLog = MakeButton("Copy all");
        copyLog.Click += delegate { if (logBox.TextLength > 0) Clipboard.SetText(Browsers.HideSites(logBox.Text)); };
        Button clearLog = MakeButton("Clear");
        clearLog.Click += delegate { logLines.Clear(); fillLog(); };
        Label legend = new Label();
        legend.AutoSize = true;
        legend.Margin = new Padding(12, 8, 3, 3);
        legend.Text = "Blue: you switched   Green: app switched   Purple: smart switch   Gray: focus   Red: problem";
        TabPage logTab = MakeTab("Log", logBox, MakeButtonBar(refreshLog, copyLog, clearLog));
        logTab.Controls[1].Controls.Add(legend);   // the legend sits next to the buttons

        // ---- Help and What's new
        TabPage helpTab = MakeTab("Help", MakeHelp(), null);
        TabPage newTab = MakeTab("What's new", MakePage(WhatsNewHtml), null);

        TabPage wordsTab = MakeTab("Words", wordLists, null);
        Action fillKeys;
        TabPage keysTab = MakeAppKeysTab(form, out fillKeys);
        tabs.TabPages.AddRange(new TabPage[] { appsTab, sitesTab, generalTab, offTab, wordsTab, keysTab, fileTab, logTab, newTab, helpTab });
        // Reload a tab each time it is shown, so it is never out of date.
        Action reload = delegate
        {
            if (tabs.SelectedTab == appsTab) fillApps();
            else if (tabs.SelectedTab == sitesTab) fillSites();
            else if (tabs.SelectedTab == offTab) offBox.Text = OffAppsText();
            else if (tabs.SelectedTab == keysTab) fillKeys();
            else if (tabs.SelectedTab == fileTab) fillFile();
            else if (tabs.SelectedTab == logTab) fillLog();
            else if (tabs.SelectedTab == wordsTab) { fillMine(); saveKeep(null, null); }
        };
        tabs.SelectedIndexChanged += delegate { reload(); };
        refreshSettings = reload;
        fillApps();
        fillSites();

        form.Controls.Add(tabs);
        form.FormClosed += delegate { settingsForm = null; settingsTabs = null; pauseBox = null; refreshSettings = null; };
        settingsForm = form;
        settingsTabs = tabs;
        // On a scaled screen (125%, 150%...) the text is already bigger; make the window and columns grow with it.
        float scale = form.DeviceDpi / 96f;
        if (scale > 1.01f)
        {
            form.MinimumSize = new Size((int)(form.MinimumSize.Width * scale), (int)(form.MinimumSize.Height * scale));
            form.Scale(new SizeF(scale, scale));
            foreach (DataGridView g in new DataGridView[] { grid, siteGrid })
                foreach (DataGridViewColumn c in g.Columns) c.Width = (int)(c.Width * scale);
        }
        form.Shown += delegate { grid.CurrentCell = null; grid.ClearSelection(); siteGrid.CurrentCell = null; siteGrid.ClearSelection(); };   // the grid selects a row when first shown
        form.Show();
        form.Activate();
    }

    // The Help tab, shown in a WebBrowser control (Internet Explorer engine, so plain CSS only).
    // {FIXKEY} is replaced with the chosen fix key. Hebrew is written as entities to keep this file ASCII.
    const string HelpHtml = @"<!DOCTYPE html>
<html><head><meta charset='utf-8'><meta http-equiv='X-UA-Compatible' content='IE=edge'>
<style>
body { font-family: 'Segoe UI', sans-serif; font-size: 10pt; color: #222; margin: 14px 18px; line-height: 1.45; }
h1 { font-size: 15pt; font-weight: 600; margin: 0 0 4px; color: #1a5fb4; }
h2 { font-size: 11.5pt; font-weight: 600; margin: 22px 0 6px; padding-bottom: 3px; border-bottom: 1px solid #ddd; color: #1a5fb4; }
p { margin: 6px 0; }
ul, ol { margin: 6px 0; padding-left: 22px; }
li { margin: 3px 0; }
kbd { font-family: 'Segoe UI', sans-serif; font-size: 9pt; padding: 1px 5px; border: 1px solid #bbb; border-bottom-width: 2px; border-radius: 3px; background: #f6f6f6; white-space: nowrap; }
code { font-family: Consolas, monospace; font-size: 9.5pt; background: #f2f2f2; padding: 0 3px; white-space: nowrap; }
.he { font-family: 'Segoe UI', Arial, sans-serif; font-weight: 600; direction: rtl; unicode-bidi: embed; }
.lead { color: #555; margin-top: 0; }
.note { background: #eef5fd; border-left: 3px solid #1a5fb4; padding: 7px 10px; margin: 10px 0; }
.warn { background: #fff6e5; border-left: 3px solid #e0a000; padding: 7px 10px; margin: 10px 0; }
table { border-collapse: collapse; margin: 6px 0; width: 100%; }
td { padding: 5px 8px; border-bottom: 1px solid #eee; vertical-align: top; }
td.k { font-weight: 600; white-space: nowrap; width: 1%; }
.ex { color: #555; }
.blue { color: #1a5fb4; font-weight: 600; } .green { color: #2e8b3d; font-weight: 600; }
.purple { color: #8a3ab9; font-weight: 600; } .gray { color: #777; font-weight: 600; } .red { color: #c01c28; font-weight: 600; }
a { color: #1a5fb4; }
.shot { display: block; max-width: 100%; margin: 10px 0 4px; border: 1px solid #ccc; box-shadow: 0 1px 4px rgba(0,0,0,.15); }
</style></head><body>

<h1>AutoLangSwitcher</h1>
<p class='lead'>Remembers the keyboard language you last used in each program, and switches back to it when you return.
For example: your own language in WhatsApp, English in your code editor.</p>

<h2>How to use it</h2>
<p>There is nothing to set up. Just use your computer as usual:</p>
<ul>
<li>Switch the language in a program (<kbd>Alt</kbd>+<kbd>Shift</kbd> or <kbd>Win</kbd>+<kbd>Space</kbd>). AutoLangSwitcher remembers it.</li>
<li>When you come back to that program, even after a restart, its language comes back by itself.</li>
<li>To change a program's language, just switch it again. The new choice replaces the old one.</li>
</ul>
<div class='note'>It remembers by <b>program</b>, not by window. In a web browser it remembers by <b>website</b> instead:
see <b>Websites in browsers</b> below.</div>

<h2>The tray menu</h2>
{IMG:tray}
<p>Right-click the keyboard icon in the tray (next to the clock): <b>Settings...</b> opens the Settings window (double-clicking the icon does too),
<b>Help</b> opens it on the <b>Help</b> tab, <b>Pause</b> stops switching for a while, <b>App keys</b> lists the keys
you set to open apps (click one to open its app), and <b>Check for updates...</b> looks for a newer version.</p>

<h2>The tabs</h2>
{IMG:apps}
<table>
<tr><td class='k'>Apps</td><td>The programs it remembers and their languages (point at a name to see its file name).
Click a <b>Start in</b> or <b>Locked to</b> cell to choose a language (below), and tick or untick <b>Smart switch</b> to turn
Smart Keyboard Auto Switch on or off there. <b>Right-click</b> a program to forget it, or select several (<kbd>Ctrl</kbd>+click)
and right-click to change them together.</td></tr>
<tr><td class='k'>Sites</td><td>The same for websites in a browser: their languages, and <b>Start in</b> and <b>Locked to</b> rules.
To set a language for a website you haven't used yet, type it next to <b>Add</b> (for example <code>web.whatsapp.com</code>).
<span class='ex'>Example: lock web.whatsapp.com to your own language and github.com to English.</span></td></tr>
</table>
{IMG:sites}
<table>
<tr><td class='k'>General</td><td>Pause, start with Windows, check for updates, the Caps Lock badge, the niqqud, Arabic and French charts, websites in browsers, Smart Keyboard Auto Switch, and whether it runs as administrator.</td></tr>
<tr><td class='k'>Smart switch off</td><td>The programs where Smart Keyboard Auto Switch stays off, one exe name per line.</td></tr>
<tr><td class='k'>App keys</td><td>The app each of <kbd>F1</kbd> to <kbd>F12</kbd> opens when you hold it (see <b>App keys</b> below).</td></tr>
<tr><td class='k'>Settings file</td><td>The saved list, as stored on disk.</td></tr>
<tr><td class='k'>Log</td><td>What it has been doing:
<span class='blue'>blue</span> switches you made, <span class='green'>green</span> switches it made,
<span class='purple'>purple</span> smart switch, <span class='gray'>gray</span> focus changes, <span class='red'>red</span> problems.</td></tr>
</table>

<h2>Language rules: lock, or start in a language</h2>
<p>Normally the last language you used in a program wins. To give a program a fixed language instead, choose one in its
<b>Start in</b> or <b>Locked to</b> column on the <b>Apps</b> tab:</p>
<table>
<tr><td class='k'>Lock to</td><td>The program gets this language <b>every time</b> it comes to the front. You can still switch while you're in it,
but that switch isn't remembered: leave and come back, and it's back to the locked language.
<span class='ex'>Example: lock VS Code to English, so a comment written in another language doesn't stick next time.</span></td></tr>
<tr><td class='k'>Start in</td><td>The program gets this language <b>when it's opened</b> after being closed. While it runs, your switches are
remembered as usual. <span class='ex'>Example: WhatsApp always opens in your own language, even if you last used it in English.</span></td></tr>
<tr><td class='k'>Both</td><td>A program can have both: it opens in its start language, and every time you come back to it
it gets the locked one. <span class='ex'>Example: Outlook opens in your own language, and is English each time you return to it.</span></td></tr>
</table>
{IMG:rules}
<p>Choose <b>None</b> to remove a rule. A program already running when AutoLangSwitcher starts
gets its start language the first time you switch to it.</p>

<h2>Websites in browsers</h2>
<p>In Edge, Chrome, Firefox, Brave, Opera and Vivaldi the language is remembered per <b>website</b>, not for the whole browser.
Gmail can be in your own language and GitHub in English, and switching tabs switches the keyboard. A website keeps its language
in every tab and every browser, and after a restart. Websites are listed on the <b>Sites</b> tab.</p>
<p>A browser has two languages:</p>
<ul>
<li>the <b>website's language</b> (its row on the <b>Sites</b> tab), for typing in the page;</li>
<li>the <b>browser's language</b> (the browser's row on the <b>Apps</b> tab, for example Google Chrome), for everything else.</li>
</ul>
<table>
<tr><td class='k'>In a page</td><td>The website's language. A switch you make here is remembered for that website.</td></tr>
<tr><td class='k'>Address bar</td><td>The browser's language, while you type in it. Click back into the page (or press <kbd>Enter</kbd>
to open the address) and the website's language comes back. A switch you make in the address bar is remembered for the browser.
<span class='ex'>Example: Chrome is English and mail.google.com is Hebrew. You write an email in Hebrew, press <kbd>Ctrl</kbd>+<kbd>L</kbd>
and type an address in English without switching, then go back to the email in Hebrew.</span></td></tr>
<tr><td class='k'>New tab and browser pages</td><td>The browser's language: the new tab page and pages like settings and history have no website.</td></tr>
<tr><td class='k'>A new website</td><td>The first time you open a website, it starts in the browser's language, not in the language of the
tab you came from. Switch there if you want another one, and it is remembered for that website from then on.</td></tr>
</table>
<p><b>Why it works this way.</b> Windows gives a whole browser window one keyboard language; it doesn't know about tabs. So
AutoLangSwitcher reads the website from the address bar each time the tab or page changes, and switches the window's language for
it. The address bar gets the browser's language because addresses and searches are usually typed in one language, whatever the
page is in, so you don't have to switch back and forth. A new website starts in the browser's language so you always know what
you'll get, instead of whatever the last tab happened to have.</p>
<p><b>Good to know</b></p>
<ul>
<li>A website is its name in the address bar, without <code>www.</code>: mail.google.com and google.com are two websites.</li>
<li><b>Start in</b> and <b>Locked to</b> work for websites too. <b>Locked to</b> gives the website its language every time you go
to it. <b>Start in</b> gives it the language the first time you go to it after the browser was opened. To set a website up before
visiting it, type it next to <b>Add</b> on the <b>Sites</b> tab.</li>
<li>Smart Keyboard Auto Switch is on or off for the whole browser (its <b>Smart switch</b> box on the <b>Apps</b> tab), not per
website: few websites use letter keys as commands.</li>
<li>To turn it off, untick <b>Remember the language per website in browsers</b> on the <b>General</b> tab: each browser then has
one language again, and the address bar isn't read. The websites already saved are kept (for when you turn it back on), with
their languages and rules greyed out on the <b>Sites</b> tab; delete them there with <b>Remove all</b> or right-click, <b>Forget</b>.</li>
<li><b>Privacy:</b> the list of websites is kept only on this PC, with the program languages, and is never sent anywhere.</li>
<li><b>Private windows</b> (InPrivate, Incognito, Private Browsing): nothing is remembered from them. Websites you already have
still get their language, but a new website gets the browser's language and isn't added to the <b>Sites</b> tab, and switches you
make there aren't saved. A private window is recognized by the words the browser shows, in the most common languages.</li>
<li>In Opera and Vivaldi the address bar doesn't get the browser's language; websites work as above.</li>
</ul>

<h2>Smart Keyboard Auto Switch</h2>
<p class='lead'>Optional, and off unless you turn it on in the General tab.</p>
{IMG:general}
<p>Typed <code>ghbdtn</code> when you meant &#x43F;&#x440;&#x438;&#x432;&#x435;&#x442; (Russian), or <code>akuo</code> when you meant <span class='he'>&#x5E9;&#x5DC;&#x5D5;&#x5DD;</span> (Hebrew)? When you finish a word (with <kbd>Space</kbd>,
punctuation like <code>, . ? !</code>, or <kbd>Enter</kbd>), AutoLangSwitcher checks whether the same keys make a real word in another
of your keyboard languages. If they do:</p>
<ul>
<li><b>Only suggest</b> shows a notice. Press <kbd>{FIXKEY}</kbd> within 10 seconds, before typing anything else, to retype the word.</li>
<li><b>Fix automatically</b> retypes it right away. A word ended with <kbd>Enter</kbd> is fixed before the Enter goes through,
so a chat message is sent already fixed. <kbd>Shift</kbd>+<kbd>Enter</kbd> (a new line in chat apps) is left alone.</li>
</ul>
<p>Either way the keyboard switches to that language, and it is remembered for the program.</p>

<p><b>The fix key</b> (<kbd>{FIXKEY}</kbd>, you can choose another on the General tab) does four things:</p>
<ul>
<li>Fixes a suggested word.</li>
<li>Right after a fix you didn't want, puts the word back. That word then goes on the <b>Never change these words</b> list on the <b>Words</b> tab.</li>
<li>Right after a word that looks right but isn't, like <code>tbh</code> when you meant the Hebrew <span class='he'>&#x5D0;&#x5E0;&#x5D9;</span>, changes it to
your other keyboard language. Press it again to put it back.</li>
<li>With text selected, changes the whole selection to your other keyboard language: a sentence or a paragraph you typed before noticing. Select it, press the fix key, and it is replaced (the keyboard language switches too). Your clipboard is kept. Nothing selected: the key works as usual in that program.</li>
</ul>

<p><b>Good to know</b></p>
<ul>
<li>Short words that are real in both languages, like English <code>do</code> (<span class='he'>&#x5D2;&#x5DD;</span> on the Hebrew keys), are decided
by the words around them: <span class='ex'><code>do akuo</code> becomes <span class='he'>&#x5D2;&#x5DD; &#x5E9;&#x5DC;&#x5D5;&#x5DD;</span>, while
<code>I went to akuo</code> keeps its English <code>to</code>.</span></li>
<li>Typed <code>hELLO</code> because Caps Lock was on by mistake? It is fixed to <code>Hello</code> and Caps Lock is turned off.</li>
<li>Words that aren't in any dictionary, like names, are left alone. It uses the spelling dictionaries built into Windows,
plus letter statistics for English, Hebrew, Russian, Ukrainian, Arabic, Greek, French, German, Italian and Spanish.</li>
<li>Slang or a name the dictionary doesn't know? Add it to <b>My words</b> on the <b>Words</b> tab. It is one list for all your keyboard languages: write each word in its own language's letters, and the letters tell AutoLangSwitcher which language it is. For example, add <b>yeet</b> for English, <b>&#x5E1;&#x5D1;&#x5D1;&#x5D4;</b> (sababa) for Hebrew and <b>&#x43D;&#x43E;&#x440;&#x43C;</b> (norm) for Russian. Each is left alone when typed correctly, and fixed when you type it on the wrong keyboard.</li>
<li>For Hebrew: an English word with a Hebrew prefix or plural ending glued on, like <span class='he'>&#x5D4;</span><code>webserver</code> (the webserver) or <code>server</code><span class='he'>&#x5D9;&#x5DD;</span> (servers), typed all on the Hebrew keyboard: only the English part is fixed, and the keyboard stays in Hebrew.</li>
<li>Hebrew acronyms, like <span class='he'>&#x5E6;&#x5D4;&quot;&#x5DC;</span>, are recognized by their shape: a few letters, a quote mark and a last letter, sometimes with an ending. Typed on the Hebrew keyboard they are left alone; typed on the English keyboard, like <code>mv&quot;k</code>, they are changed to Hebrew.</li>
<li>It stays off in code editors and terminals (VS Code, Visual Studio, JetBrains IDEs, Windows Terminal, PowerShell, cmd and others),
where keys can be commands and auto-complete changes the text. Change that on the <b>Smart switch off</b> tab, or by unticking <b>Smart switch</b> on the <b>Apps</b> tab.</li>
</ul>
{IMG:off}
{IMG:words}
<div class='note'><b>Privacy:</b> to do this it has to read your typing. The letters of the last few words stay in memory only while you type:
nothing is logged or sent, and only the never-change list and My words are saved. Password boxes are skipped where Windows can tell they are
password boxes. While the feature is off, your typing isn't read at all (with <b>App keys</b> set, only which key is pressed is looked at,
to notice a held <kbd>F</kbd> key).</div>

<h2>App keys</h2>
<p class='lead'>Optional: no key is set until you choose one on the App keys tab.</p>
<p>Hold one of <kbd>F1</kbd> to <kbd>F12</kbd> for half a second to open an app. If it is already open, it comes to the front.
Choose the apps on the <b>App keys</b> tab; click a box and type any part of the name (on either keyboard language), or pick from the list. Empty the box to clear the key. <b>App keys</b> in the tray menu shows the keys you set.</p>
<ul>
<li>A <b>quick press</b> works as usual: <kbd>F5</kbd> still refreshes. When you hold the key, only the app opens.</li>
<li>On a key you set, the quick press reaches the program when you let go of the key, and holding it no longer repeats it.</li>
<li>Keys you didn't set, and combinations like <kbd>Alt</kbd>+<kbd>F4</kbd> or <kbd>Ctrl</kbd>+<kbd>F5</kbd>, are never touched.</li>
<li>On many laptops the top row changes the volume and brightness. There, hold <kbd>Fn</kbd> too, or turn on Fn Lock
(often <kbd>Fn</kbd>+<kbd>Esc</kbd>).</li>
<li><b>Pause</b> in the tray menu pauses the app keys too. To turn them off for good, untick <b>Open apps by holding F1 to F12</b> on the
<b>App keys</b> tab: the apps you chose are kept, greyed out.</li>
</ul>

<h2>Niqqud (Hebrew vowel marks)</h2>
<p>Hold <kbd>Alt</kbd> (left or right) for half a second while the keyboard is in Hebrew: a chart shows every niqqud mark with its key.
Let go and it closes.</p>
<ul>
<li>Type the letter first. Then, still holding Alt, press the mark's key, or click the mark in the chart.
A letter can get two marks, for example a dagesh and a patah.</li>
<li>Most keys are the first letter of the mark's name: <span class='he'>&#x5E4;</span> for patah, <span class='he'>&#x5E7;</span> for qamats.
With the <b>right</b> Alt these keys are part of Windows and work without the chart too: if you know the key, press it right away.</li>
<li>The keys with the right Alt: <span class='he'>&#x5E7;</span> qamats, <span class='he'>&#x5E4;</span> patah, <span class='he'>&#x5E6;</span> tsere, <span class='he'>&#x5E1;</span> segol, <span class='he'>&#x5D7;</span> hiriq, <span class='he'>&#x5E9;</span> sheva, <span class='he'>&#x5D5;</span> holam, <span class='he'>&#x5D3;</span> dagesh, <kbd>\</kbd> qubuts.
For example, <span class='he'>&#x5E9;</span> and then <kbd>right Alt</kbd>+<span class='he'>&#x5D7;</span> gives <span class='he'>&#x5E9;&#x5B4;</span>.</li>
<li>With the <b>left</b> Alt, wait for the chart: a key pressed before it opens is the program's own shortcut, as usual.</li>
<li>No chart? The older Hebrew keyboard has no niqqud on Right Alt. In the Windows language settings, use the keyboard called
<b>Hebrew (Standard)</b>.</li>
<li><b>Pause</b> in the tray menu pauses the chart too. To turn it off for good, untick <b>Show the niqqud chart</b> on the <b>General</b> tab
(it is there when a Hebrew keyboard is installed).</li>
</ul>

<h2>Arabic vowel marks and French characters</h2>
<p>Arabic and French keyboards have a chart too, with the <b>left</b> Alt only: hold it for half a second, then press the key shown or
click a character.</p>
<ul>
<li><b>Arabic:</b> fatha, damma, kasra, sukun, tanwin and shadda. Type the letter first. While the chart is open you don't need Shift.
Without the chart, the keyboard types the same marks with <kbd>Shift</kbd> and the key shown.</li>
<li><b>French:</b> the characters your keyboard has no key for, such as &#201;, &#192;, &#199;, &#339;, &#171; and &#187;. The newer French
keyboards (Standard AZERTY and B&#201;PO) type them all, so they have no chart.</li>
<li>The right Alt works as usual: on French keyboards it types @ and #.</li>
<li>To turn a chart off, untick it on the <b>General</b> tab. Each language has its own box, shown when its keyboard is installed.</li>
</ul>
<p class='note'><b>Please help:</b> people who write Arabic or French haven't tried these two charts yet. If a key, a character or a name is
wrong, or something doesn't work, please <a href='https://github.com/AniDavid/AutoLangSwitcher/issues'>tell us on GitHub</a> and say which
keyboard you use.</p>

<h2>How it works</h2>
<ol>
<li>Windows tells AutoLangSwitcher each time a different program comes to the front.</li>
<li>Before leaving a program, it notes the language that program was using.</li>
<li>For the program now in front, it looks up the saved language and asks Windows to switch to it.</li>
<li>About a second later it checks that the switch worked, and asks again if it didn't. Some programs, such as WhatsApp, need the second request.</li>
<li>While you work, it checks the language a few times a second, so a change you make is remembered right away.</li>
</ol>

<h2>Administrator rights</h2>
<p>AutoLangSwitcher runs as administrator so it can also switch programs that run as administrator. Without admin rights, those programs
keep their language: use <b>Restart as administrator</b> on the General tab. A copy that isn't in Program Files (built with build.bat)
starts with Windows without admin rights.</p>

<h2>Tips</h2>
<ul>
<li>A program keeps getting the wrong language? Open the Log tab right after it happens, click <b>Copy all</b>, and paste it into
<a href='https://github.com/AniDavid/AutoLangSwitcher/issues'>an issue on GitHub</a>. The copy leaves out the names of websites.</li>
<li><b>Pause</b> it from the tray menu to switch languages by hand for a while.</li>
<li>While Caps Lock is on, the tray keyboard turns orange and shows a capital <b>A</b>, and a small orange <b>A</b> appears under the text cursor. In programs that don't say where their text cursor is (WhatsApp, for example), a bigger one shows at the bottom middle of the window instead. To hide that one, untick <b>Show an orange A next to the text cursor</b> on the <b>General</b> tab.</li>
<li><b>Check for updates...</b> in the tray menu asks GitHub for the latest version. It also checks once a day by itself, unless you untick
that on the General tab. Only the version number is fetched; nothing is sent. When there is a newer version, the tray icon gets a
<b>red dot</b> until you update, and the item becomes
<b>Install version...</b>: it upgrades with winget and starts AutoLangSwitcher again (a copy built with build.bat opens the download page instead).</li>
</ul>
</body></html>";

    // A tab with the main control filling it and an optional button bar along the bottom.
    // A read-only HTML page (Internet Explorer engine) whose web links open in the default browser.
    WebBrowser MakePage(string html)
    {
        WebBrowser page = new WebBrowser();
        page.Dock = DockStyle.Fill;
        page.AllowWebBrowserDrop = false;
        page.IsWebBrowserContextMenuEnabled = false;
        page.ScriptErrorsSuppressed = true;
        page.WebBrowserShortcutsEnabled = true;   // Ctrl+C and Ctrl+A still work
        page.DocumentText = html;
        page.Navigating += delegate(object sender, WebBrowserNavigatingEventArgs e)
        {
            if (e.Url.Scheme != "http" && e.Url.Scheme != "https") return;
            e.Cancel = true;
            try { Process.Start(new ProcessStartInfo(e.Url.ToString()) { UseShellExecute = true }); }
            catch (Exception ex) { Log("could not open " + e.Url + ": " + ex.Message); }
        };
        return page;
    }

    static TabPage MakeTab(string text, Control main, Control buttons)
    {
        TabPage tab = new TabPage(text);
        tab.Padding = new Padding(8);
        tab.UseVisualStyleBackColor = true;
        tab.Controls.Add(main);                          // Fill is added first so it docks last
        if (buttons != null) tab.Controls.Add(buttons);
        return tab;
    }

    // Colors follow the wording used by Log() in AutoLangSwitcherContext.cs.
    static Color LogColor(string line)
    {
        if (line.Contains("FAILED") || line.Contains("failed") || line.Contains("not installed")) return Color.Firebrick;
        if (line.Contains("  manual switch ") || line.Contains("  remember ")) return Color.RoyalBlue;
        if (line.Contains("  auto switch ")) return Color.ForestGreen;
        if (line.Contains("  focus ")) return Color.Gray;
        if (line.Contains("  smart switch ")) return Color.DarkMagenta;
        return SystemColors.WindowText;
    }

    static FlowLayoutPanel MakeButtonBar(params Button[] buttons)
    {
        FlowLayoutPanel bar = new FlowLayoutPanel();
        bar.Dock = DockStyle.Bottom;
        bar.AutoSize = true;
        bar.Padding = new Padding(0, 6, 0, 0);
        bar.Controls.AddRange(buttons);
        return bar;
    }

    static Button MakeButton(string text)
    {
        Button b = new Button();
        b.Text = text;
        b.AutoSize = true;
        b.UseVisualStyleBackColor = true;
        return b;
    }

    static TextBox MakeTextView()
    {
        TextBox t = new TextBox();
        t.Dock = DockStyle.Fill;
        t.Multiline = true;
        t.ReadOnly = true;
        t.WordWrap = false;
        t.ScrollBars = ScrollBars.Both;
        t.BackColor = SystemColors.Window;
        t.Font = new Font(FontFamily.GenericMonospace, 9f);
        return t;
    }
}
