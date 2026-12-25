using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace WinDevCleaner
{
    /// <summary>
    /// Finds the command-line shells on this PC and the history they saved. It only touches places it knows,
    /// because Python, conda, browsers and many apps have files called "history" that they need.
    /// Plain cmd.exe never writes its history to disk, so there is nothing to clear for it.
    /// </summary>
    static class Terminals
    {
        sealed class HistoryFile
        {
            public string Tool, Path;
            public string[] Tables;         // only for a history that is a database
        }

        sealed class Editor
        {
            public string Name, Program;
            public List<string> Databases;
            public int Commands, WithKey;

            public bool IsOpen => Process.GetProcessesByName(Program).Length > 0;
        }

        static readonly List<HistoryFile> files = new List<HistoryFile>();
        static readonly List<FileInfo> screens = new List<FileInfo>();
        static readonly List<Editor> editors = new List<Editor>();
        static readonly HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // ---------------------------------------------------------------- looking

        public static void Look()
        {
            files.Clear(); screens.Clear(); editors.Clear(); seen.Clear();
            foreach (var line in Table.With("typed"))
                foreach (string path in line.Places.SelectMany(Table.Expand)) Add(line.Tool, path);
            foreach (var line in Table.With("commands"))
                foreach (string path in Table.Expand(line.Where.Split('>')[0].Trim())) Add(line.Tool, path, line.Where.Split('>')[1].Split(',').Select(t => t.Trim()).ToArray());

            foreach (string home in Homes())
            {
                // By convention shells and prompts use a file like .bash_history or .python_history in the home folder,
                // so tools that this app has never heard of are found as well.
                foreach (var f in Disk.Files(home))
                {
                    if (Regex.IsMatch(f.Name, @"^\.[\w.-]*[_-]history(-\d+\.tmp)?$") || f.Name == ".histfile" || f.Name == ".zhistory" || f.Name == ".lesshst")
                        Add(ToolName(f.Name), f.FullName);
                }
                foreach (string moved in MovedHistoryFiles(home)) Add("Git Bash", moved);
            }

            LookForSavedScreens();
            LookForEditors();
        }

        static IEnumerable<string> Homes()
        {
            var homes = new List<string> { Places.Home };
            string other = Environment.GetEnvironmentVariable("HOME");
            if (!string.IsNullOrEmpty(other) && Directory.Exists(other)) homes.Add(other);
            if (!Places.Testing)
                foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
                    foreach (string name in new[] { "msys64", "msys32", "cygwin64", "cygwin" })
                        homes.AddRange(Disk.Folders(Path.Combine(drive.Name, name, "home")).Select(f => f.FullName));
            return homes;
        }

        static string ToolName(string file)
        {
            string name = Regex.Replace(Regex.Replace(file.TrimStart('.'), @"[_-]history(-\d+\.tmp)?$", ""), "_repl$", "");
            switch (name)
            {
                case "bash": return "Git Bash";
                case "python": return "Python";
                case "node": return "Node.js";
                case "histfile": case "zhistory": return "zsh";
                case "lesshst": return "less";
                default: return name;
            }
        }

        /// <summary>History files that were moved with HISTFILE=... in a start-up file. Only inside the home folder.</summary>
        static IEnumerable<string> MovedHistoryFiles(string home)
        {
            foreach (string name in new[] { ".bashrc", ".bash_profile", ".profile", ".zshrc" })
            {
                string[] lines;
                try { lines = File.ReadAllLines(Path.Combine(home, name)); }
                catch (Exception e) when (Disk.IsFileProblem(e)) { continue; }
                foreach (string line in lines)
                {
                    var m = Regex.Match(line, @"^\s*(?:export\s+)?HISTFILE=[""']?(?:~|\$HOME|\$\{HOME\})/([^""'\s;]+)");
                    if (m.Success && !m.Groups[1].Value.Contains("..")) yield return Path.Combine(home, m.Groups[1].Value.Replace('/', '\\'));
                }
            }
        }

        static void Add(string tool, string path, string[] tables = null)
        {
            string real = Disk.RealPath(path);
            if (real != null && Disk.FileSize(real) > 0 && seen.Add(real)) files.Add(new HistoryFile { Tool = tool, Path = Disk.Plain(real), Tables = tables });
        }

        /// <summary>Windows Terminal can save what was on screen, to show it again next time ("elevated" = administrator windows).</summary>
        static void LookForSavedScreens()
        {
            var folders = Disk.Folders(Path.Combine(Places.Local, "Packages"))
                .Where(f => f.Name.StartsWith("Microsoft.WindowsTerminal", StringComparison.OrdinalIgnoreCase))
                .Select(f => Path.Combine(f.FullName, "LocalState")).ToList();
            folders.Add(Path.Combine(Places.Local, @"Microsoft\Windows Terminal"));
            foreach (string folder in folders)
                screens.AddRange(Disk.Files(folder).Where(f => Regex.IsMatch(f.Name, @"^(buffer|elevated)_.*\.txt$", RegexOptions.IgnoreCase)));
        }

        /// <summary>VS Code, Cursor and similar editors keep the history and the screens of their own terminal in small databases.</summary>
        static void LookForEditors()
        {
            foreach (var app in Disk.Folders(Places.Roaming))
            {
                string user = Path.Combine(app.FullName, "User"), global = Path.Combine(user, "globalStorage");
                if (!File.Exists(Path.Combine(global, "state.vscdb"))) continue;
                var folders = new List<string> { global };
                folders.AddRange(Disk.Folders(Path.Combine(user, "workspaceStorage")).Select(f => f.FullName));
                var editor = new Editor
                {
                    Name = Table.EditorName(app.Name),
                    Program = app.Name,
                    Databases = folders.SelectMany(f => new[] { Path.Combine(f, "state.vscdb"), Path.Combine(f, "state.vscdb.backup") }).Where(File.Exists).ToList(),
                };
                foreach (string file in editor.Databases)
                    using (var db = Database.Open(file, readOnly: true))
                        foreach (var row in db?.Texts("SELECT rowid, CAST(value AS TEXT) " + TerminalRows) ?? new List<KeyValuePair<long, string>>())
                        {
                            Entries.InEditor(row.Value, out int all, out int withKey);
                            editor.Commands += all; editor.WithKey += withKey;
                        }
                if (editor.Commands > 0) editors.Add(editor);
            }
        }

        const string TerminalRows = "FROM ItemTable WHERE key LIKE 'terminal.history.%' OR key = 'terminal.integrated.bufferState'";

        // ---------------------------------------------------------------- the lines of the list

        static Choice[] Choices(Func<bool, Outcome> clean, Func<bool, IEnumerable<string>> rest) => new[]
        {
            new Choice { Name = "only with a key", Text = "Removes only the commands that contain a password, a token or an API key.", Clean = () => clean(false), Rest = () => rest(false) },
            new Choice { Name = "all commands", Text = "Clears everything that the up-arrow shows.", Clean = () => clean(true), Rest = () => rest(true) },
        };

        static string Counted(int all, int withKey) => Ui.Count(all, "command") + ", " + withKey + " with a key";

        public static IEnumerable<Item> Items()
        {
            const string stays = "the settings of the terminal";
            foreach (var tool in files.GroupBy(f => f.Tool))
            {
                var own = tool.ToList();
                int all = 0, withKey = 0;
                foreach (var f in own) { withKey += Look(f, out int n); all += n; }
                yield return new Item { Group = Groups.Commands, Name = tool.Key, Found = Ui.Count(all, "line"), Detail = Counted(all, withKey), Stays = stays, Choices = Choices(a => Clean(own, a), a => own.Where(f => Rest(f, a)).Select(f => f.Path)) };
            }
            foreach (var editor in editors)
                yield return new Item { Group = Groups.Commands, Name = editor.Name + " terminal", Found = Ui.Count(editor.Commands, "line"), Detail = Counted(editor.Commands, editor.WithKey), Stays = "settings, extensions and your files",
                    CloseFirst = () => editor.IsOpen ? editor.Name : null, Choices = Choices(a => Clean(editor, a), a => (a ? editor.Commands : editor.WithKey) > 0 ? editor.Databases : new List<string>()) };

            if (screens.Count > 0)
            {
                var own = screens.ToList();
                yield return new Item { Group = Groups.Commands, Name = "Windows Terminal", Found = Ui.Count(own.Count, "screen"), Detail = Ui.Count(own.Count, "saved screen"), Stays = stays, Choices = new[] { new Choice { Name = "all saved screens",
                    Text = "Removes the text of old windows that Windows Terminal has saved.", Clean = () => Delete(own), Rest = () => own.Where(f => File.Exists(f.FullName)).Select(f => Disk.Plain(f.FullName)) } } };
            }

            foreach (string distro in Linux.Distros)
            {
                var own = Linux.Files.Where(f => f.Distro == distro && f.Kind == "H").ToList();
                if (Linux.Silent.Contains(distro)) { yield return new Item { Group = Groups.Commands, Name = distro + " (Linux)", Found = "no answer", Detail = "it did not answer, so nothing inside it is in this list", IsEmpty = true }; continue; }
                if (own.Count == 0) continue;
                int all = 0, withKey = 0;
                foreach (var f in own.Where(f => !IsDatabase(f))) { Entries.Count(f.Path, f.Data, out int n, out int k); all += n; withKey += k; }
                yield return new Item { Group = Groups.Commands, Name = distro + " (Linux)", Found = Ui.Count(all, "line"), Detail = Counted(all, withKey) + ", in " + Ui.Count(own.Count, "file"), Stays = stays,
                    Choices = Choices(a => Clean(own, a), a => own.Where(f => a || Contains(f)).Select(f => f.Place)) };
            }
        }

        // ---------------------------------------------------------------- files

        static byte[] Read(string path)
        {
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var data = new MemoryStream()) { file.CopyTo(data); return data.ToArray(); }
        }

        /// <summary>How many entries contain a key.</summary>
        static int Look(HistoryFile file, out int all)
        {
            int withKey;
            all = 0;
            try
            {
                if (file.Tables != null) return Entries.InDatabase(file.Path, file.Tables, false, false, out all);
                Entries.Count(file.Path, Read(file.Path), out all, out withKey);
                return withKey;
            }
            catch (Exception e) when (Disk.IsFileProblem(e)) { return 0; }
        }

        static bool Rest(HistoryFile file, bool everything)
        {
            int withKey = Look(file, out int all);
            return Disk.FileSize(file.Path) > 0 && (everything ? all : withKey) > 0;
        }

        static Outcome Clean(List<HistoryFile> own, bool everything)
        {
            int removed = 0, failed = 0;
            foreach (var f in own)
                try
                {
                    int withKey = Look(f, out int all);
                    if (f.Tables != null) { if ((everything ? all : withKey) > 0) Entries.InDatabase(f.Path, f.Tables, true, everything, out _); }
                    else if (everything) MakeEmpty(f.Path);
                    else if (withKey > 0) Rewrite(f.Path, data => Entries.WithoutKeys(f.Path, data));
                    removed += everything ? all : withKey;
                }
                catch (Exception e) when (Disk.IsFileProblem(e)) { failed++; }
            return failed > 0 ? Outcome.Warning("in use, skipped. Close it and run this again") : "removed " + Ui.Count(removed, "command");
        }

        static Outcome Delete(List<FileInfo> own)
        {
            var tally = new Tally();
            foreach (var screen in own) Disk.Delete(screen, tally);
            return tally.Skipped > 0 ? Outcome.Warning("some are in use, skipped") : "removed " + Ui.Count(own.Count, "saved screen");
        }

        /// <summary>Empties a file in place, so its permissions and any links to it stay as they are.</summary>
        public static void MakeEmpty(string path)
        {
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) file.SetLength(0);
        }

        /// <summary>Changes a file in place. Nobody else can write to it in the meantime.</summary>
        public static void Rewrite(string path, Func<byte[], byte[]> change)
        {
            using (var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
            using (var data = new MemoryStream((int)file.Length))
            {
                file.CopyTo(data);
                byte[] old = data.ToArray(), changed = change(old);
                if (ReferenceEquals(changed, old)) return;      // nothing to write
                file.Position = 0;
                file.Write(changed, 0, changed.Length);
                file.SetLength(changed.Length);
                file.Flush(true);
            }
        }

        // ---------------------------------------------------------------- editors

        static Outcome Clean(Editor editor, bool everything)
        {
            if (editor.IsOpen) return Outcome.Warning("is open, skipped. Close it and run this again");
            int removed = 0, failed = 0, notRebuilt = 0;
            foreach (string file in editor.Databases)
            {
                using (var db = Database.Open(file))
                {
                    // secure_delete overwrites the text, and VACUUM drops older copies from unused parts of the file.
                    if (db == null || !db.Run("PRAGMA secure_delete=ON")) { failed++; continue; }
                    foreach (var row in db.Texts("SELECT rowid, CAST(value AS TEXT) " + TerminalRows))
                    {
                        string left = Entries.InEditor(row.Value, out int all, out int withKey);
                        if (everything) left = null;
                        if (left == row.Value) continue;
                        if (db.Run(left == null ? "DELETE FROM ItemTable WHERE rowid = " + row.Key : "UPDATE ItemTable SET value = '" + left.Replace("'", "''") + "' WHERE rowid = " + row.Key)) removed += everything ? all : withKey;
                        else failed++;
                    }
                    if (!db.Run("VACUUM")) notRebuilt++;
                }
            }
            string text = "removed " + Ui.Count(removed, "command");
            return failed > 0 ? Outcome.Warning(text + ", " + failed + " could not be changed") : notRebuilt > 0 ? Outcome.Warning(text + ", not enough free space to remove older copies") : text;
        }

        // ---------------------------------------------------------------- Linux

        static bool IsDatabase(LinuxFile f) => f.Path.EndsWith(".db") || Regex.IsMatch(f.Path, @"\.sqlite3?$");

        static bool Contains(LinuxFile f)
        {
            if (IsDatabase(f)) return Keys.InPrompt(System.Text.Encoding.GetEncoding(28591).GetString(f.Data));
            Entries.Count(f.Path, f.Data, out _, out int withKey);
            return withKey > 0;
        }

        static Outcome Clean(List<LinuxFile> own, bool everything)
        {
            int removed = 0;
            var problems = new List<string>();
            foreach (var f in own.Where(f => everything || Contains(f)))
            {
                int all = 0, withKey = 0;
                string problem = IsDatabase(f) ? everything ? Linux.Delete(f) : "a history database can only be cleared with \"all commands\""
                    : Linux.Change(f, data => { var left = Entries.WithoutKeys(f.Path, data, out all, out withKey); return everything ? new byte[0] : left; });
                if (problem != null) problems.Add(problem);
                removed += everything ? all : withKey;
            }
            string text = "removed " + Ui.Count(removed, "command");
            return problems.Count > 0 ? Outcome.Warning(text + ", but " + string.Join(", ", problems.Distinct())) : text;
        }

        /// <summary>Terminals of these lines that are open right now and save their commands when they close.</summary>
        public static List<string> Open(List<string> names)
        {
            var open = new List<string>();
            if (Places.Testing) return open;
            if (names.Contains("Git Bash") || names.Contains("zsh") || names.Contains("fish"))
            {
                var shells = Cmd.Running() ?? new List<KeyValuePair<string, string>>();
                bool isShell(string program) => Regex.IsMatch(program, @"^(bash|mintty|zsh|fish)\.exe$", RegexOptions.IgnoreCase);
                if (shells.Any(p => isShell(p.Key) && !Regex.IsMatch(p.Value, @"\s-\w*c(\s|$)"))) open.Add("Git Bash");     // "bash -c" is a program, not a window
            }
            if (names.Any(n => n.EndsWith(" (Linux)"))) open.AddRange(Linux.Open().Select(d => d + " (Linux)").Where(names.Contains));
            return open;
        }
    }
}
