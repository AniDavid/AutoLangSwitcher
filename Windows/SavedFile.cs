using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

// The app's text files (remembered languages, rules, word lists). A save replaces the whole file in one step, so a crash
// or power cut leaves the old file or the new one, never half of one. A file that is there but couldn't be read is never
// overwritten: what the app has in memory then is not what the user saved.
static class SavedFile
{
    static readonly HashSet<string> unread = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    // The file's text, or null if there is no such file.
    public static string Read(string path)
    {
        string text = null;
        unread.Add(path);
        Retry(delegate { if (File.Exists(path)) text = File.ReadAllText(path, Encoding.UTF8); });
        unread.Remove(path);
        return text;
    }

    public static void Write(string path, string text)
    {
        if (unread.Contains(path))
            throw new IOException("the file could not be read earlier, so it is left as it is until AutoLangSwitcher starts again");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string tmp = path + ".tmp";
        byte[] data = new UTF8Encoding(false).GetBytes(text);
        using (FileStream f = new FileStream(tmp, FileMode.Create, FileAccess.Write))
        {
            f.Write(data, 0, data.Length);
            f.Flush(true);   // on the disk before it takes the old file's place
        }
        Retry(delegate { if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path); });
    }

    // Another program (antivirus, backup) may hold the file for a moment.
    static void Retry(Action action)
    {
        for (int left = 3; ; left--)
            try { action(); return; }
            catch (IOException) { if (left == 0) throw; Thread.Sleep(30); }
    }

    public static void SelfTest(Action<bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(), "AutoLangSwitcherSelfTest" + Guid.NewGuid().ToString("N")), file = Path.Combine(dir, "list.txt");
        try
        {
            bool none = Read(file) == null;
            Write(file, "one\r\n");
            Write(file, "\u05E9\u05DC\u05D5\u05DD\r\n");
            check(none && Read(file) == "\u05E9\u05DC\u05D5\u05DD\r\n" && Directory.GetFiles(dir).Length == 1, "saved files: written, replaced and read back");
            bool failed = false, refused = false;
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
                try { Read(file); } catch (IOException) { failed = true; }
            try { Write(file, "lost"); } catch (IOException) { refused = true; }
            check(failed && refused && File.ReadAllText(file).Length == 6, "saved files: one that couldn't be read is not overwritten");
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
