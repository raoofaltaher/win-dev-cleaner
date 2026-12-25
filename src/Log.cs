using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace WinDevCleaner
{
    /// <summary>
    /// Saves everything the app shows in a text file on this PC. It is never sent anywhere.
    /// The app only shows names and numbers, not what it deletes, so no command, key or password gets in here.
    /// Runs that change nothing do not write a file.
    /// </summary>
    static class Log
    {
        public static readonly string FilePath = Path.Combine(Places.Local, @"Win-Dev-Cleaner\log.txt");
        const long TooLong = 1 << 20;       // 1 MB, that is hundreds of runs. Then it starts over.

        static readonly StringBuilder waiting = new StringBuilder();

        /// <summary>True once the cleaning has started.</summary>
        public static bool Started { get; private set; }

        /// <summary>True when everything so far is in the file.</summary>
        public static bool Saved => Started && waiting.Length == 0;

        public static void Add(string text)
        {
            if (text != "") text = Now("HH:mm:ss") + text.Replace("\r\n", "\n").Replace("\n", "\r\n        ");
            lock (waiting)      // several searches run at the same time
            {
                waiting.AppendLine(text);
                if (Started) Save();
            }
        }

        /// <summary>From now on every line is saved immediately, so the log is useful even when the window is closed halfway.</summary>
        public static void Start()
        {
            if (Started) return;
            Started = true;
            long size = Disk.FileSize(FilePath);
            try { if (size > TooLong) File.Delete(FilePath); }
            catch (Exception e) when (Disk.IsFileProblem(e)) { }
            waiting.Insert(0, (size > 0 ? "\r\n" : "") + "==== " + Now("yyyy-MM-dd HH:mm") + "  " + Environment.OSVersion + " ====\r\n");
            Save();
        }

        static void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.AppendAllText(FilePath, waiting.ToString());
                waiting.Clear();
            }
            catch (Exception e) when (Disk.IsFileProblem(e)) { }        // The disk can be full. The text waits and is saved with the next line.
        }

        static string Now(string format) => DateTime.Now.ToString(format, CultureInfo.InvariantCulture);
    }
}
