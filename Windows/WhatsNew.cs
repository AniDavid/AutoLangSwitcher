using System;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;

// The What's new tab, and the window with the same page that opens once after an update: the latest version's changes, then the history. Newest first; add an entry with each release.
// Windows changes only (the Mac app has its own). Plain ASCII: other letters are written as HTML entities.
partial class AutoLangSwitcherContext
{
    static Version ThisVersion { get { return typeof(AutoLangSwitcherContext).Assembly.GetName().Version; } }

    // Is this the first start of a newer version? Remembers the version, so the answer is true only once.
    bool IsUpdated()
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(SettingsKey))
            {
                if (!IsNewerThanShown(k.GetValue("WhatsNewShown") as string, ThisVersion)) return false;
                k.SetValue("WhatsNewShown", ThisVersion.ToString(3));
                return true;
            }
        }
        catch (Exception ex) { Log("could not save which What's new was shown: " + ex.Message); return false; }
    }

    // shown: null when the version before this one didn't have the window yet.
    static bool IsNewerThanShown(string shown, Version current)
    {
        Version v;
        return !Version.TryParse(shown, out v) || IsNewer(current, v);
    }

    static void WhatsNewSelfTest(Action<bool, string> check)
    {
        Version v = new Version("1.9.0.0");
        check(IsNewerThanShown(null, v) && IsNewerThanShown("1.8.0", v) && !IsNewerThanShown("1.9.0", v) && !IsNewerThanShown("1.10.0", v),
            "what's new: opens once after an update, not after going back to an older version");
        check(WhatsNewHtml.Contains("<h1>What's new in " + ThisVersion.ToString(3) + "</h1>"), "what's new: the page is about this version");
    }

    void ShowWhatsNew()
    {
        Form form = new Form();
        form.Text = Title + " was updated";
        form.Icon = tray.Icon;
        form.StartPosition = FormStartPosition.CenterScreen;
        form.Size = new Size(600, 440);
        form.MinimumSize = new Size(360, 260);
        form.MaximizeBox = form.MinimizeBox = false;
        Button ok = new Button();
        ok.Text = "OK";
        ok.AutoSize = true;
        ok.Click += delegate { form.Close(); };
        FlowLayoutPanel bar = new FlowLayoutPanel();
        bar.Dock = DockStyle.Bottom;
        bar.FlowDirection = FlowDirection.RightToLeft;
        bar.AutoSize = true;
        bar.Padding = new Padding(8);
        bar.Controls.Add(ok);
        form.Controls.Add(MakePage(WhatsNewHtml));   // Fill is added first so it docks last
        form.Controls.Add(bar);
        form.AcceptButton = form.CancelButton = ok;
        form.ActiveControl = ok;
        float scale = form.DeviceDpi / 96f;
        if (scale > 1.01f) form.Scale(new SizeF(scale, scale));
        // It opens from the tray, behind whatever program is in front: brought to the top once, but not kept there.
        form.TopMost = true;
        form.Shown += delegate { form.TopMost = false; };
        form.Show();
        form.Activate();
        Log("what's new in " + ThisVersion.ToString(3) + " shown");
    }

    const string WhatsNewHtml = @"<!DOCTYPE html>
<html><head><meta charset='utf-8'><meta http-equiv='X-UA-Compatible' content='IE=edge'>
<style>
body { font-family: 'Segoe UI', sans-serif; font-size: 10pt; color: #222; margin: 14px 18px; line-height: 1.45; }
h1 { font-size: 15pt; font-weight: 600; margin: 0 0 4px; color: #1a5fb4; }
h2 { font-size: 11.5pt; font-weight: 600; margin: 22px 0 6px; padding-bottom: 3px; border-bottom: 1px solid #ddd; color: #1a5fb4; }
.date { color: #777; font-weight: normal; font-size: 9.5pt; }
.latest { background: #eef5fd; border-left: 3px solid #1a5fb4; padding: 4px 12px 6px; margin: 8px 0 4px; }
ul { margin: 6px 0; padding-left: 22px; }
li { margin: 3px 0; }
</style></head><body>

<h1>What's new in 1.8.0</h1>
<div class='latest'><ul>
<li><b>Hebrew acronyms</b> are recognized by Smart Keyboard Auto Switch: <b>mv&quot;k</b> typed on the English keyboard becomes
<b>&#x5E6;&#x5D4;&quot;&#x5DC;</b>, and acronyms typed on the Hebrew keyboard are left alone. Endings work too, as in &#x5DE;&#x5E0;&#x5DB;&quot;&#x5DC;&#x5D9;&#x5EA; and &#x5D3;&#x5D5;&quot;&#x5D7;&#x5D5;&#x5EA;.</li>
<li>More short Hebrew words and names, such as &#x5E9;&#x5D9;, are left alone.</li>
<li><b>Updates:</b> if winget can't install a new version, the download page opens.</li>
<li><b>About</b> has a link to the download page.</li>
<li>Starting AutoLangSwitcher when it is already running shows a message that now closes by itself after 10 seconds.</li>
</ul></div>

<h1 style='margin-top:26px'>Version history</h1>

<h2>1.7.0 <span class='date'>December 27, 2026</span></h2>
<ul>
<li><b>Niqqud chart:</b> hold <b>Alt</b> (left or right) for half a second on the Hebrew keyboard to see every niqqud mark and its key.
Press the key, or click the mark. Turn it off on the <b>General</b> tab.</li>
<li><b>Arabic and French charts:</b> the same with the left <b>Alt</b>, for the Arabic vowel marks and for French characters the keyboard
has no key for, such as &#201; and &#339;. These two are new: please tell us if something is wrong.</li>
</ul>

<h2>1.6.3 <span class='date'>December 25, 2026</span></h2>
<ul>
<li><b>App keys:</b> hold one of F1 to F12 for half a second to open an app, or bring it to the front if it is already open. A quick
press works as usual. Choose the apps on the new <b>App keys</b> tab; <b>App keys</b> in the tray menu lists them.</li>
<li><b>New version badge:</b> when a newer version is available, the tray icon gets a red dot until you update.</li>
<li>The Settings window shows the keyboard icon on its taskbar button, and so does the Start menu.</li>
<li>Bug fixes.</li>
</ul>

<h2>1.6.2 <span class='date'>December 22, 2026</span></h2>
<ul>
<li><b>Fix selected text:</b> select text typed on the wrong keyboard (a sentence or a whole paragraph) and press the fix key: it is
changed to your other keyboard language, and the keyboard switches too. Your clipboard is kept. With nothing selected, the key works as
usual in that program. Needs Smart Keyboard Auto Switch on.</li>
<li>The <b>Welcome</b> window now shows after installing with the installer or winget (before, only some installs saw it), with
<b>Start with Windows</b> ticked. Closing it without OK also starts AutoLangSwitcher with Windows.</li>
</ul>

<h2>1.6.0 <span class='date'>December 16, 2026</span></h2>
<ul>
<li><b>Websites in browsers:</b> in Edge, Chrome, Firefox, Brave, Opera and Vivaldi the language is remembered per website, not for
the whole browser. Gmail can be in your own language and GitHub in English, and switching tabs switches the keyboard.</li>
<li><b>Sites</b> tab: your websites and their languages, with <b>Start in</b> and <b>Locked to</b> rules like programs. Type a website
next to <b>Add</b> to set it up before visiting it.</li>
<li>The <b>address bar</b>, the new tab page and websites you open for the first time get the browser's own language (its row on the
<b>Apps</b> tab).</li>
<li><b>Private windows</b> (InPrivate, Incognito, Private Browsing): nothing is remembered from them.</li>
<li>Turn it off on the <b>General</b> tab: <b>Remember the language per website in browsers</b>. See <b>Websites in browsers</b> in Help.</li>
</ul>

<h2>1.5.0 <span class='date'>December 14, 2026</span></h2>
<ul>
<li><b>Caps Lock badge:</b> while Caps Lock is on, an orange <b>A</b> appears under the text cursor (a bigger one at the bottom of
the window in programs that don't say where their text cursor is). Turn it off on the <b>General</b> tab.</li>
<li><b>What's new</b> tab.</li>
</ul>

<h2>1.4.4 <span class='date'>December 3, 2026</span></h2>
<ul><li>Words tab and Help: <b>My words</b> is one list for all your keyboard languages; write each word in its own language's letters.</li></ul>

<h2>1.4.3 <span class='date'>December 1, 2026</span></h2>
<ul><li>Help uses examples in several languages: AutoLangSwitcher works with any keyboard languages.</li></ul>

<h2>1.4.2 <span class='date'>December 1, 2026</span></h2>
<ul><li><b>Welcome window</b> on first start: a new install asks for the main settings. Upgrades keep your settings, so it shows only once.</li></ul>

<h2>1.4.1 <span class='date'>November 30, 2026</span></h2>
<ul><li><b>Updates install themselves:</b> <b>Install version X...</b> in the tray menu upgrades with winget and starts AutoLangSwitcher again.</li></ul>

<h2>1.4.0 <span class='date'>November 30, 2026</span></h2>
<ul>
<li><b>My words:</b> slang, names and other words the dictionary doesn't know are left alone, and fixed when typed on the wrong keyboard.</li>
<li>Hebrew prefixes and plural endings on English words are fixed too (only the English part changes).</li>
<li>New <b>Words</b> tab for My words and the never-change list.</li>
</ul>

<h2>1.3.2 and 1.3.1 <span class='date'>November 21, 2026</span></h2>
<ul><li>Words typed with Caps Lock on in the wrong language are fixed, and Caps Lock is turned off.</li></ul>

<h2>1.3.0 <span class='date'>November 21, 2026</span></h2>
<ul>
<li><b>Language rules:</b> <b>Locked to</b> gives a program the same language every time it comes to the front; <b>Start in</b> gives it a language when it opens.</li>
<li>A clearer <b>Apps</b> tab: programs by name, with dropdowns for the rules and a Smart switch tick box.</li>
<li><b>Help</b> in the tray menu, and the Help tab became a full manual with pictures.</li>
<li>Sharp text on scaled screens (125%, 150%).</li>
</ul>

<h2>1.2.2 <span class='date'>November 19, 2026</span></h2>
<ul><li><b>Check for updates</b> in the tray menu, and once a day by itself (can be turned off on the General tab).</li></ul>

<h2>1.2.1 <span class='date'>November 19, 2026</span></h2>
<ul>
<li><b>Force fix:</b> press the fix key right after a word that is real in both languages to change it anyway.</li>
<li>Smart switch stays off in code editors and terminals; the list is on the new <b>Smart switch off</b> tab.</li>
<li>Several fixes for the fix key, the never-change list and Enter.</li>
</ul>

<h2>1.2.0 <span class='date'>November 18, 2026</span></h2>
<ul>
<li>Words followed by punctuation are checked too, and in Fix automatically mode a word is fixed before Enter sends the message.</li>
<li>Choose your fix key; the same key undoes a fix. A fix you undo goes on the never-change list.</li>
<li>&quot;hELLO&quot;, typed with Caps Lock on by mistake, becomes &quot;Hello&quot;.</li>
<li>Works with any keyboard layout (AZERTY, QWERTZ, Dvorak...).</li>
</ul>

<h2>1.1.0 <span class='date'>November 18, 2026</span></h2>
<ul><li><b>Smart Keyboard Auto Switch:</b> words typed on the wrong keyboard are suggested for fixing, or fixed automatically. Off by default.</li></ul>

<h2>1.0.3 <span class='date'>November 15, 2026</span></h2>
<ul><li>The tray icon turns orange and shows a capital A while Caps Lock is on.</li></ul>

<h2>1.0.1 and 1.0.2 <span class='date'>November 15, 2026</span></h2>
<ul>
<li>The <b>Settings</b> window, with tabs for programs, settings, the log and Help.</li>
<li>A language chosen from the taskbar is remembered, and switching is more reliable in programs like WhatsApp.</li>
</ul>

<h2>1.0.0 <span class='date'>November 13, 2026</span></h2>
<ul><li>First release: remembers the keyboard language of each program and switches back to it.</li></ul>

</body></html>";
}
