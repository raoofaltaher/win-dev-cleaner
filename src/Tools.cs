using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WinDevCleaner
{
    /// <summary>Folders of the person running the app. test.ps1 changes these variables to use a fake profile.</summary>
    static class Places
    {
        public static readonly string Home = Get("USERPROFILE", Environment.SpecialFolder.UserProfile);
        public static readonly string Roaming = Get("APPDATA", Environment.SpecialFolder.ApplicationData);
        public static readonly string Local = Get("LOCALAPPDATA", Environment.SpecialFolder.LocalApplicationData);
        public static readonly string ProgramFiles = Get("ProgramFiles", Environment.SpecialFolder.ProgramFiles);

        /// <summary>The drive with the caches, normally C:\. Work PCs can have the home folder on a network drive.</summary>
        public static readonly string Drive = Path.GetPathRoot(Local.StartsWith(@"\\") ? Environment.SystemDirectory : Local);

        /// <summary>Set by the tests: never close programs or start Linux on the computer that runs the test. Every test has its own number, so they can run side by side.</summary>
        public static readonly string TestNumber = Environment.GetEnvironmentVariable("WINDEVCLEANER_TEST");
        public static readonly bool Testing = !string.IsNullOrEmpty(TestNumber);

        static string Get(string variable, Environment.SpecialFolder folder)
        {
            string value = Environment.GetEnvironmentVariable(variable);
            return string.IsNullOrEmpty(value) ? Environment.GetFolderPath(folder) : value;
        }
    }

    /// <summary>Text on the screen and questions.</summary>
    static class Ui
    {
        static int busy;        // length of the "..." line that is on the screen now

        /// <summary>Names are up to this long.</summary>
        const int NameWidth = 26;

        /// <summary>True when somebody can press keys and see the answer.</summary>
        public static bool HasKeyboard => !Console.IsInputRedirected && !Console.IsOutputRedirected;

        /// <summary>Runs one step. A problem in it is shown in one line and never stops the app.</summary>
        public static void Try(Action action, Action<string> onProblem = null)
        {
            try { action(); }
            catch (Exception e)
            {
                Log.Add("    " + e);
                string problem = "problem: " + e.GetBaseException().Message.Split('\r', '\n')[0];
                if (onProblem != null) onProblem(problem); else Row("", problem, ConsoleColor.Yellow);
            }
        }

        /// <summary>Shows what the app is working on, until the result takes its place.</summary>
        public static void Busy(string name)
        {
            string text = "    " + name.PadRight(NameWidth) + " ...";
            if (Log.Started) Log.Add(text);
            if (Console.IsOutputRedirected) return;
            EndBusy();
            Console.Write(text);
            busy = text.Length;
        }

        /// <summary>Shows how far a long step is, in the same line.</summary>
        public static void Progress(string name, string text)
        {
            if (Console.IsOutputRedirected) return;
            string line = "    " + name.PadRight(NameWidth) + " " + text + " ";
            line = line.Substring(0, Math.Min(line.Length, Math.Max(20, Console.WindowWidth - 1)));
            Console.Write("\r" + line.PadRight(busy));
            busy = Math.Max(busy, line.Length);
        }

        public static void EndBusy()
        {
            if (busy > 0) Console.Write("\r" + new string(' ', busy) + "\r");
            busy = 0;
        }

        public static void Line(string text = "", ConsoleColor color = ConsoleColor.Gray)
        {
            EndBusy();
            Console.ForegroundColor = color;
            Console.WriteLine(text);
            Console.ResetColor();
            Log.Add(text);
        }

        public static void Title(string text)
        {
            Line();
            Line("  " + text, ConsoleColor.Cyan);
        }

        public static void Row(string name, string text, ConsoleColor color = ConsoleColor.Gray)
        {
            Line("    " + name.PadRight(NameWidth) + " " + text, color);
        }

        /// <summary>Returns what was typed, or null for Esc and when there is no keyboard. Callers treat that as "no", so nothing is deleted.</summary>
        public static string Ask(string question)
        {
            EndBusy();
            Console.Write("  " + question + " ");
            string answer = HasKeyboard ? Type() : Console.ReadLine()?.Trim();
            Console.WriteLine();

            // Only expected answers go into the log, because someone could paste a password here by mistake.
            Log.Add("  " + question + " " + (answer == null ? "(no)" : answer == "" ? "(Enter)" : Is(answer, "DELETE") ? answer : "(something else)"));
            return answer;
        }

        /// <summary>Like Console.ReadLine, but Esc works too.</summary>
        static string Type()
        {
            string text = "";
            while (true)
            {
                var key = Console.ReadKey(true);
                if (key.Key == ConsoleKey.Escape) return null;
                if (key.Key == ConsoleKey.Enter) return text.Trim();
                if (key.Key == ConsoleKey.Backspace && text != "") { text = text.Substring(0, text.Length - 1); Console.Write("\b \b"); }
                else if (!char.IsControl(key.KeyChar) && text.Length < 40) { text += key.KeyChar; Console.Write(key.KeyChar); }
            }
        }

        public static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        public static string Size(long bytes)
        {
            return bytes >= 1L << 30
                ? (bytes / (double)(1L << 30)).ToString("N1", CultureInfo.InvariantCulture) + " GB"
                : (bytes / (double)(1L << 20)).ToString("N0", CultureInfo.InvariantCulture) + " MB";
        }

        public static string Count(int n, string one, string many = null)
        {
            return n.ToString("N0", CultureInfo.InvariantCulture) + " " + (n == 1 ? one : many ?? one + "s");
        }
    }

    /// <summary>What a deletion did.</summary>
    sealed class Tally
    {
        public long Bytes;
        public int Skipped;

        public override string ToString() => "removed " + Ui.Size(Bytes) + (Skipped > 0 ? " (" + Ui.Count(Skipped, "file") + " in use, skipped)" : "");
    }

    /// <summary>Finding, measuring and deleting files. Links inside a folder are never followed, so nothing outside it is touched.</summary>
    static class Disk
    {
        public static bool IsFileProblem(Exception e)
        {
            return e is IOException || e is UnauthorizedAccessException || e is SecurityException || e is ArgumentException || e is NotSupportedException;
        }

        /// <summary>\\?\ lets Windows handle paths longer than 260 characters, which npm packages often have.</summary>
        static string Long(string path)
        {
            path = Path.GetFullPath(path);
            return path.StartsWith(@"\\") ? path : @"\\?\" + path;
        }

        /// <summary>The path without the \\?\ in front.</summary>
        public static string Plain(string path) => path.StartsWith(@"\\?\") ? path.Substring(4) : path;

        static bool IsLink(FileSystemInfo item) => (item.Attributes & FileAttributes.ReparsePoint) != 0;

        static FileSystemInfo[] Items(string folder)
        {
            try { return new DirectoryInfo(Long(folder)).GetFileSystemInfos(); }
            catch (Exception e) when (IsFileProblem(e)) { return null; }
        }

        public static IEnumerable<DirectoryInfo> Folders(string folder)
        {
            return (Items(folder) ?? new FileSystemInfo[0]).OfType<DirectoryInfo>().Where(d => !IsLink(d));
        }

        /// <summary>Full paths of everything directly in a folder.</summary>
        public static IEnumerable<string> Children(string folder) => (Items(folder) ?? new FileSystemInfo[0]).Select(i => Plain(i.FullName));

        public static IEnumerable<FileInfo> Files(string folder)
        {
            return (Items(folder) ?? new FileSystemInfo[0]).OfType<FileInfo>();
        }

        /// <summary>All files in a folder and its subfolders.</summary>
        public static IEnumerable<FileInfo> FilesBelow(string folder, int levels = int.MaxValue)
        {
            var todo = new Stack<KeyValuePair<string, int>>();
            todo.Push(new KeyValuePair<string, int>(folder, levels));
            while (todo.Count > 0)
            {
                var next = todo.Pop();
                foreach (var item in Items(next.Key) ?? new FileSystemInfo[0])
                {
                    if (item is FileInfo file) yield return file;
                    else if (next.Value > 0 && !IsLink(item)) todo.Push(new KeyValuePair<string, int>(item.FullName, next.Value - 1));
                }
            }
        }

        public static long Size(string folder, Func<bool> stop = null)
        {
            const FileAttributes OnlyInTheCloud = (FileAttributes)0x400000;     // for example OneDrive files that are not on this PC
            return FilesBelow(folder).TakeWhile(f => stop == null || !stop()).Where(f => (f.Attributes & OnlyInTheCloud) == 0).Sum(f => f.Length);
        }

        public static long FileSize(string path)
        {
            try { return new FileInfo(path).Length; }
            catch (Exception e) when (IsFileProblem(e)) { return 0; }
        }

        /// <summary>True when another program has the file open for itself.</summary>
        public static bool IsLocked(string path)
        {
            if (!File.Exists(path)) return false;
            try { using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) return false; }
            catch (Exception e) when (IsFileProblem(e)) { return true; }
        }

        /// <summary>Follows links, so a file that two profiles share is handled only once. Null when it does not exist.</summary>
        public static string RealPath(string path)
        {
            try { path = Long(path); }
            catch (Exception e) when (IsFileProblem(e)) { return null; }
            const uint AnySharing = 7, OpenExisting = 3, AlsoFolders = 0x02000000;
            using (var handle = CreateFileW(path, 0, AnySharing, IntPtr.Zero, OpenExisting, AlsoFolders, IntPtr.Zero))
            {
                if (handle.IsInvalid) return null;
                var text = new StringBuilder(4096);
                uint length = GetFinalPathNameByHandleW(handle, text, (uint)text.Capacity, 0);
                return length == 0 || length >= text.Capacity ? null : text.ToString();
            }
        }

        public static bool Delete(FileInfo file, Tally tally)
        {
            try
            {
                long size = file.Length;
                try { file.Delete(); }
                catch (UnauthorizedAccessException) when (file.IsReadOnly) { file.IsReadOnly = false; file.Delete(); }
                tally.Bytes += size;
                return true;
            }
            catch (Exception e) when (IsFileProblem(e)) { tally.Skipped++; return false; }
        }

        /// <summary>Deletes a file or a whole folder. When somebody moved the folder to another drive with a link, the link stays.</summary>
        public static void Delete(string path, Tally tally)
        {
            if (File.Exists(path)) Delete(new FileInfo(Long(path)), tally);
            else if (Directory.Exists(path))
            {
                DeleteInside(path, tally);
                if (!IsLink(new DirectoryInfo(Long(path)))) RemoveIfEmpty(path);
            }
        }

        static void DeleteInside(string folder, Tally tally)
        {
            var items = Items(folder);
            if (items == null) { tally.Skipped++; return; }
            foreach (var item in items)
            {
                if (item is FileInfo file) { Delete(file, tally); continue; }
                if (!IsLink(item)) DeleteInside(item.FullName, tally);
                RemoveIfEmpty(item.FullName);       // for a link this removes the link, not what it points to
            }
        }

        /// <summary>
        /// Deletes a cache as a whole or not at all. It is renamed first: Windows refuses that when a file inside is open,
        /// so a cache in use is never half deleted.
        /// </summary>
        public static void DeleteWhole(string folder, Tally tally)
        {
            string old = folder + Leftover;
            if (Directory.Exists(old)) Delete(old, tally);          // from a run that was stopped halfway
            if (!Directory.Exists(folder)) return;
            if (IsLink(new DirectoryInfo(Long(folder)))) { Delete(folder, tally); return; }
            try { Directory.Move(Long(folder), Long(old)); }
            catch (Exception e) when (IsFileProblem(e)) { tally.Skipped++; return; }
            Delete(old, tally);
        }

        public const string Leftover = ".del-tmp";

        public static bool RemoveIfEmpty(string folder)
        {
            try { Directory.Delete(Long(folder), false); return true; }
            catch (Exception e) when (IsFileProblem(e)) { return false; }
        }

        public static long Free
        {
            get { return new DriveInfo(Places.Drive).AvailableFreeSpace; }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint size, uint flags);
    }

    /// <summary>Runs other programs without a window and never waits for them forever.</summary>
    static class Cmd
    {
        public sealed class Result
        {
            public int Code = -1;
            public string Text = "";
            public bool GaveUp;

            public string LastLine => Text.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l != "") ?? "";
        }

        /// <summary>Looks in the given folders and then in PATH. Null when the program is not on this PC.</summary>
        public static string Find(string name, params string[] folders)
        {
            foreach (string folder in folders.Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')))
            {
                foreach (string ending in new[] { ".exe", ".cmd" })
                {
                    try
                    {
                        string path = Path.Combine(folder.Trim().Trim('"'), name + ending);
                        if (Path.IsPathRooted(path) && File.Exists(path)) return path;
                    }
                    catch (ArgumentException) { }       // an invalid entry in PATH
                }
            }
            return null;
        }

        /// <param name="busyWord">When the program prints this, it waits for another program. Stop after one minute.</param>
        public static Result Run(string program, string arguments, int seconds, string input = null, string busyWord = null)
        {
            bool isScript = program.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);
            var start = new ProcessStartInfo
            {
                FileName = isScript ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : program,
                Arguments = isScript ? "/d /s /c \"\"" + program + "\" " + arguments + "\"" : arguments,
                WorkingDirectory = Environment.SystemDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            start.EnvironmentVariables["WSL_UTF8"] = "1";       // makes wsl.exe print normal text
            start.EnvironmentVariables["NO_COLOR"] = "1";

            var result = new Result();
            var text = new StringBuilder();
            bool busy = false;
            using (var process = new Process { StartInfo = start })
            {
                process.OutputDataReceived += (s, e) => { if (e.Data != null) lock (text) text.Append(e.Data).Append('\n'); };
                process.ErrorDataReceived += (s, e) => { if (busyWord != null && e.Data != null && e.Data.Contains(busyWord)) busy = true; };
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                try
                {
                    if (input != null)
                    {
                        byte[] bytes = Encoding.UTF8.GetBytes(input);
                        process.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
                    }
                    process.StandardInput.Close();
                }
                catch (IOException) { }         // the program ended without reading its input

                var clock = Stopwatch.StartNew();
                double busySince = double.MaxValue;
                while (!process.WaitForExit(200))
                {
                    double now = clock.Elapsed.TotalSeconds;
                    if (busy && busySince == double.MaxValue) busySince = now;
                    if (now < seconds && now - busySince < 60) continue;
                    result.GaveUp = true;
                    Stop(process.Id);
                    break;
                }
                if (!result.GaveUp)
                {
                    process.WaitForExit();      // without a time limit this also waits for the last lines of output
                    result.Code = process.ExitCode;
                }
            }
            lock (text) result.Text = text.ToString().Replace("\0", "");
            return result;
        }

        /// <summary>Stops a program together with everything it started.</summary>
        static void Stop(int id)
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "taskkill.exe"), "/PID " + id + " /T /F")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            using (var kill = Process.Start(start)) kill.WaitForExit(10000);
        }

        /// <summary>Name and command line of every running program. Null when Windows does not tell.</summary>
        public static List<KeyValuePair<string, string>> Running()
        {
            try
            {
                using (var search = new ManagementObjectSearcher("SELECT Name, CommandLine FROM Win32_Process"))
                using (var found = search.Get())
                    return found.Cast<ManagementObject>().Select(p => new KeyValuePair<string, string>(p["Name"] as string ?? "", p["CommandLine"] as string ?? "")).ToList();
            }
            catch (Exception e) when (e is ManagementException || e is COMException || e is UnauthorizedAccessException) { return null; }
        }
    }

    /// <summary>Says whether a file is valid JSON, with the reader that is part of Windows. Settings with comments in them are not, so nothing is promised for those.</summary>
    static class Json
    {
        public static bool IsValid(byte[] data)
        {
            if (data.Length == 0) return false;
            try
            {
                using (var reader = System.Runtime.Serialization.Json.JsonReaderWriterFactory.CreateJsonReader(data, System.Xml.XmlDictionaryReaderQuotas.Max))
                    while (reader.Read()) { }
                return true;
            }
            catch (Exception e) when (e is System.Xml.XmlException || e is FormatException || e is InvalidOperationException || e is ArgumentException) { return false; }
        }
    }

    /// <summary>Reads and changes SQLite databases with winsqlite3.dll, which is part of Windows 10 and 11.</summary>
    sealed class Database : IDisposable
    {
        readonly IntPtr handle;

        Database(IntPtr handle) { this.handle = handle; }

        /// <summary>Null when the file cannot be opened. Waits up to 3 seconds when another program is writing to it.</summary>
        public static Database Open(string path, bool readOnly = false, int wait = 3000)
        {
            try
            {
                int code = sqlite3_open_v2(Text(path), out IntPtr handle, readOnly ? 1 : 2, IntPtr.Zero);
                if (code != 0) { sqlite3_close(handle); return null; }
                sqlite3_busy_timeout(handle, wait);
                return new Database(handle);
            }
            catch (DllNotFoundException) { return null; }       // very old Windows
        }

        /// <summary>True when it worked.</summary>
        public bool Run(string sql) => sqlite3_exec(handle, Text(sql), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) == 0;

        /// <summary>How many rows the last command changed.</summary>
        public int Changed => sqlite3_changes(handle);

        /// <summary>The first number a query returns, or 0.</summary>
        public int Number(string sql)
        {
            const int Row = 100;
            if (sqlite3_prepare_v2(handle, Text(sql), -1, out IntPtr query, IntPtr.Zero) != 0) return 0;
            int number = sqlite3_step(query) == Row ? sqlite3_column_int(query, 0) : 0;
            sqlite3_finalize(query);
            return number;
        }

        /// <summary>Every row of a query that returns a number and a text.</summary>
        public List<KeyValuePair<long, string>> Texts(string sql)
        {
            const int Row = 100;
            var rows = new List<KeyValuePair<long, string>>();
            if (sqlite3_prepare_v2(handle, Text(sql), -1, out IntPtr query, IntPtr.Zero) != 0) return rows;
            while (sqlite3_step(query) == Row) rows.Add(new KeyValuePair<long, string>(sqlite3_column_int64(query, 0), Marshal.PtrToStringUni(sqlite3_column_text16(query, 1)) ?? ""));
            sqlite3_finalize(query);
            return rows;
        }

        /// <summary>Goes through every row of a query that returns a number and a text, without keeping them in memory. The text is given as bytes.</summary>
        public bool Scan(string sql, Action<long, byte[], int, bool> row)
        {
            const int Row = 100, Done = 101, Blob = 4;
            if (sqlite3_prepare_v2(handle, Text(sql), -1, out IntPtr query, IntPtr.Zero) != 0) return false;
            var data = new byte[1 << 16];
            int code;
            while ((code = sqlite3_step(query)) == Row)
            {
                bool isBlob = sqlite3_column_type(query, 1) == Blob;
                IntPtr text = isBlob ? sqlite3_column_blob(query, 1) : sqlite3_column_text(query, 1);
                int length = sqlite3_column_bytes(query, 1);
                if (text == IntPtr.Zero || length == 0) continue;
                if (data.Length < length) data = new byte[length + (length >> 1)];
                Marshal.Copy(text, data, 0, length);
                row(sqlite3_column_int64(query, 0), data, length, isBlob);
            }
            sqlite3_finalize(query);
            return code == Done;
        }

        /// <summary>Writes a text into one place of a table. True when it worked.</summary>
        public bool Set(string table, string column, long row, byte[] text, bool isBlob)
        {
            const int Done = 101;
            if (sqlite3_prepare_v2(handle, Text("UPDATE " + table + " SET " + column + " = ?1 WHERE rowid = " + row), -1, out IntPtr query, IntPtr.Zero) != 0) return false;
            var copy = new IntPtr(-1);      // SQLite makes a copy of the text
            bool good = (isBlob ? sqlite3_bind_blob(query, 1, text, text.Length, copy) : sqlite3_bind_text(query, 1, text, text.Length, copy)) == 0 && sqlite3_step(query) == Done;
            return sqlite3_finalize(query) == 0 && good;
        }

        /// <summary>Every table with its columns that can contain text, already in quotes.</summary>
        public List<KeyValuePair<string, string>> TextColumns()
        {
            var all = new List<KeyValuePair<string, string>>();
            foreach (var table in Texts("SELECT 0, name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' AND sql NOT LIKE '%WITHOUT ROWID%' AND sql NOT LIKE '%VIRTUAL TABLE%'"))
                foreach (var column in Texts("SELECT 0, name FROM pragma_table_info('" + table.Value.Replace("'", "''") + "') WHERE type LIKE '%CHAR%' OR type LIKE '%TEXT%' OR type LIKE '%JSON%'"))
                    all.Add(new KeyValuePair<string, string>("\"" + table.Value.Replace("\"", "\"\"") + "\"", "\"" + column.Value.Replace("\"", "\"\"") + "\""));
            return all;
        }

        public void Dispose() => sqlite3_close(handle);

        static byte[] Text(string value) => Encoding.UTF8.GetBytes(value + "\0");

        [DllImport("winsqlite3.dll")] static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int flags, IntPtr vfs);
        [DllImport("winsqlite3.dll")] static extern int sqlite3_busy_timeout(IntPtr db, int milliseconds);
        [DllImport("winsqlite3.dll")] static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr callback, IntPtr argument, IntPtr error);
        [DllImport("winsqlite3.dll")] static extern int sqlite3_changes(IntPtr db);
        [DllImport("winsqlite3.dll")] static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int length, out IntPtr query, IntPtr tail);
        [DllImport("winsqlite3.dll")] static extern int sqlite3_step(IntPtr query);
        [DllImport("winsqlite3.dll")] static extern int sqlite3_column_int(IntPtr query, int column);
        [DllImport("winsqlite3.dll")] static extern long sqlite3_column_int64(IntPtr query, int column);
        [DllImport("winsqlite3.dll")] static extern IntPtr sqlite3_column_text16(IntPtr query, int column);
        [DllImport("winsqlite3.dll")] static extern IntPtr sqlite3_column_text(IntPtr query, int column);
        [DllImport("winsqlite3.dll")] static extern IntPtr sqlite3_column_blob(IntPtr query, int column);
        [DllImport("winsqlite3.dll")] static extern int sqlite3_column_bytes(IntPtr query, int column);
        [DllImport("winsqlite3.dll")] static extern int sqlite3_column_type(IntPtr query, int column);
        [DllImport("winsqlite3.dll")] static extern int sqlite3_bind_text(IntPtr query, int number, byte[] text, int length, IntPtr free);
        [DllImport("winsqlite3.dll")] static extern int sqlite3_bind_blob(IntPtr query, int number, byte[] data, int length, IntPtr free);
        [DllImport("winsqlite3.dll")] static extern int sqlite3_finalize(IntPtr query);
        [DllImport("winsqlite3.dll")] static extern int sqlite3_close(IntPtr db);
    }
}
