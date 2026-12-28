using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

// The Help tab in the user's own language. The translations are the download site's (docs\lang\<code>.json, embedded in the
// exe): each English piece of text and its translation as HTML. See docs\lang.js, which does the same on the site.
partial class AutoLangSwitcherContext
{
    const string AiNote = "Sorry in advance: this translation was written by AI and may contain mistakes. Found one? Please tell us.";

    // The innermost pieces of text.
    static readonly Regex HelpBlock = new Regex(@"<(h1|h2|p|li|td|div)\b([^>]*)>((?:(?!</?(?:h1|h2|p|li|td|div|ul|ol|table)\b).)*)</\1>", RegexOptions.Singleline);

    // English, then the keyboard languages that have a translation, in the order Windows lists them.
    static List<string> HelpLanguages()
    {
        List<string> langs = new List<string>(new string[] { "en" });
        foreach (IntPtr hkl in Win32.Layouts())
        {
            string lang = TwoLetter(LangOf(hkl));
            if (!langs.Contains(lang) && HelpTexts(lang) != null) langs.Add(lang);
        }
        return langs;
    }

    // The language chosen last time, or the first time the user's own.
    static string PickHelpLanguage(string saved, List<string> langs)
    {
        return langs.Contains(saved) ? saved : langs[langs.Count > 1 ? 1 : 0];
    }

    static Dictionary<string, string> HelpTexts(string lang)
    {
        using (Stream s = typeof(AutoLangSwitcherContext).Assembly.GetManifestResourceStream(lang + ".json"))
        {
            if (s == null) return null;
            Dictionary<string, string> texts = new Dictionary<string, string>();
            // The file is one flat list of "English": "translation" pairs, so no JSON reader is needed.
            const string text = "\"((?:[^\"\\\\]|\\\\.)*)\"";
            foreach (Match m in Regex.Matches(new StreamReader(s, Encoding.UTF8).ReadToEnd(), text + "\\s*:\\s*" + text))
                texts[Regex.Unescape(m.Groups[1].Value)] = Regex.Unescape(m.Groups[2].Value);
            return texts;
        }
    }

    static string HelpPage(string lang, string fixKey)
    {
        fixKey = WebUtility.HtmlEncode(fixKey);
        if (lang == "en") return WithHelpImages(HelpHtml.Replace("{FIXKEY}", fixKey));
        // The translations have the first fix key's name.
        string first = "<kbd>" + FixKeys[0].Name + "</kbd>";
        string html = TranslateHelp(HelpHtml.Replace("{FIXKEY}", FixKeys[0].Name), HelpTexts(lang), null).Replace(first, "<kbd>" + fixKey + "</kbd>");
        bool rtl = CultureInfo.GetCultureInfo(lang).TextInfo.IsRightToLeft;
        if (rtl) html = Regex.Replace(html, "<b>(?=[A-Za-z])", "<b dir='ltr'>")   // the English names of buttons and tabs
            .Replace("</style>", "ul, ol { padding: 0 22px 0 0; }\n.note, .warn { border-left: 0; border-right: 3px solid #1a5fb4; }\n" +
                ".warn { border-right-color: #e0a000; }\ncode, kbd { direction: ltr; display: inline-block; }\n</style>");
        return WithHelpImages(html.Replace("<html>", "<html lang='" + lang + "'" + (rtl ? " dir='rtl'" : "") + ">"));
    }

    // A piece without a translation, for example because the English changed, stays in English and is added to `missing`.
    static string TranslateHelp(string html, Dictionary<string, string> texts, List<string> missing)
    {
        html = HelpBlock.Replace(html, delegate(Match m)
        {
            string english = Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(m.Groups[3].Value, "<[^>]+>", "")), @"\s+", " ").Trim(), to;
            if (!texts.TryGetValue(english, out to))
            {
                if (missing != null && english != Title && Regex.IsMatch(english, "[a-z]{3}")) missing.Add(english);
                return m.Value;
            }
            return "<" + m.Groups[1].Value + m.Groups[2].Value + ">" + to + "</" + m.Groups[1].Value + ">";
        });
        string note;
        return texts.TryGetValue(AiNote, out note) ? html.Replace("<body>", "<body>\n<p class='lead'>" + note + "</p>") : html;
    }

    // The Help page, with a choice of language above it when there is more than one.
    Control MakeHelp()
    {
        List<string> langs = HelpLanguages();
        string saved = null;
        try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(SettingsKey)) if (k != null) saved = k.GetValue("HelpLanguage") as string; }
        catch (Exception ex) { Log("could not read the Help language: " + ex.Message); }
        string lang = PickHelpLanguage(saved, langs);
        WebBrowser page = MakePage(HelpPage(lang, FixKeyName));
        if (langs.Count == 1) return page;

        FlowLayoutPanel bar = new FlowLayoutPanel();
        bar.Dock = DockStyle.Top;
        bar.AutoSize = true;
        foreach (string l in langs)
        {
            string code = l;
            CultureInfo culture = CultureInfo.GetCultureInfo(code);
            RadioButton b = new RadioButton();
            b.AutoSize = true;
            b.Text = culture.TextInfo.ToTitleCase(culture.NativeName);
            b.Checked = code == lang;
            b.CheckedChanged += delegate
            {
                if (!b.Checked) return;
                page.DocumentText = HelpPage(code, FixKeyName);
                try { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(SettingsKey)) k.SetValue("HelpLanguage", code); }
                catch (Exception ex) { Log("could not save the Help language: " + ex.Message); }
            };
            bar.Controls.Add(b);
        }
        Panel help = new Panel();
        help.Dock = DockStyle.Fill;
        help.Controls.Add(page);   // Fill is added first so it docks last
        help.Controls.Add(bar);
        return help;
    }

    static void HelpSelfTest(Action<bool, string> check)
    {
        foreach (string lang in new string[] { "he", "ru", "ar", "fr", "es" })
        {
            Dictionary<string, string> texts = HelpTexts(lang);
            List<string> missing = new List<string>();
            if (texts != null) TranslateHelp(HelpHtml.Replace("{FIXKEY}", FixKeys[0].Name), texts, missing);
            check(texts != null && missing.Count == 0, "Help in '" + lang + "': every text is translated" + (missing.Count > 0 ? ", not: " + missing[0] : ""));
            check(texts != null && texts.ContainsKey(AiNote) && Regex.Matches(HelpPage(lang, "F99"), "<kbd>F99</kbd>").Count == 2, "Help in '" + lang + "' names the chosen fix key");
        }
        // Text outside the pieces above would never be translated.
        string rest = Regex.Replace(HelpBlock.Replace(HelpHtml.Substring(HelpHtml.IndexOf("<body>", StringComparison.Ordinal)), ""), @"<[^>]+>|\{IMG:\w+\}", "").Trim();
        check(rest == "", "Help: all text is in pieces that can be translated" + (rest == "" ? "" : ", not: " + rest.Substring(0, Math.Min(80, rest.Length))));
        List<string> two = new List<string>(new string[] { "en", "he", "ru" }), one = new List<string>(new string[] { "en" });
        check(PickHelpLanguage(null, two) == "he" && PickHelpLanguage("en", two) == "en" && PickHelpLanguage("fr", two) == "he" && PickHelpLanguage("he", one) == "en",
            "Help opens in the second language, then in the one chosen last");
    }
}
