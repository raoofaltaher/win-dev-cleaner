using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace WinDevCleaner
{
    /// <summary>
    /// Finds the command-line shells on this PC and clears the history they saved. It only clears places it knows,
    /// because Python, conda, browsers and many apps have files called "history" that they need.
    /// Plain cmd.exe never writes its history to disk, so there is nothing to clear for it.
    /// </summary>
    static class Terminals
    {
        sealed class HistoryFile
        {
            public string Tool, Path;
            public bool Delete;         // databases are deleted, text files are emptied
        }

        sealed class Editor
        {
            public string Name, Program;
            public List<string> Databases;
            public int Entries;

            public bool IsOpen => Process.GetProcessesByName(Program).Length > 0;
        }

        static readonly List<HistoryFile> files = new List<HistoryFile>();
        static readonly List<FileInfo> screens = new List<FileInfo>();
        static readonly List<Editor> editors = new List<Editor>();
        static readonly List<string> distros = new List<string>();
        static readonly HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Every terminal that has something saved. A Linux distro is listed without looking inside, because that starts it.</summary>
        public static List<string> Names
        {
            get
            {
                var names = files.Select(f => f.Tool).ToList();
                if (screens.Count > 0) names.Add("Windows Terminal");
                names.AddRange(editors.Where(e => e.Entries > 0).Select(e => e.Name));
                names.AddRange(distros.Select(d => d + " (Linux)"));
                return names.Distinct().ToList();
            }
        }

        // ---------------------------------------------------------------- looking

        public static void Look()
        {
            foreach (var f in Disk.Files(Path.Combine(Places.Roaming, @"Microsoft\Windows\PowerShell\PSReadLine")))
                if (f.Name.EndsWith("_history.txt", StringComparison.OrdinalIgnoreCase)) Add("PowerShell", f.FullName);

            foreach (string home in Homes())
            {
                // By convention shells and prompts use a file like .bash_history or .python_history in the home folder,
                // so tools that this app has never heard of are found as well.
                foreach (var f in Disk.Files(home))
                {
                    if (Regex.IsMatch(f.Name, @"^\.[\w.-]*[_-]history(-\d+\.tmp)?$") || f.Name == ".histfile" || f.Name == ".zhistory" || f.Name == ".lesshst")
                        Add(ToolName(f.Name), f.FullName);
                }
                Add("fish", Path.Combine(home, @".local\share\fish\fish_history"));
                Add("mongosh", Path.Combine(home, @".mongodb\mongosh\mongosh_repl_history"));
                AddAll("atuin", Path.Combine(home, @".local\share\atuin"), "history.db", true);
                foreach (var profile in Disk.Folders(Path.Combine(home, ".ipython"))) AddAll("IPython", profile.FullName, "history.sqlite", true);
                foreach (string moved in MovedHistoryFiles(home)) Add("Git Bash", moved);
            }

            Add("Nushell", Path.Combine(Places.Roaming, @"nushell\history.txt"));
            AddAll("Nushell", Path.Combine(Places.Roaming, "nushell"), "history.sqlite3", true);
            AddAll("cmd with Clink", Path.Combine(Places.Local, "clink"), "clink_history", false);
            Add("psql", Path.Combine(Places.Roaming, @"postgresql\psql_history"));
            Add("pgcli", Path.Combine(Places.Local, @"dbcli\pgcli\history"));
            Add("Deno", Path.Combine(Places.Local, @"deno\deno_history.txt"));

            LookForSavedScreens();
            LookForEditors();
            LookForLinux();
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

        static void Add(string tool, string path, bool delete = false)
        {
            string real = Disk.RealPath(path);
            if (real != null && Disk.FileSize(real) > 0 && seen.Add(real)) files.Add(new HistoryFile { Tool = tool, Path = real, Delete = delete });
        }

        static void AddAll(string tool, string folder, string start, bool delete)
        {
            foreach (var f in Disk.Files(folder).Where(f => f.Name.StartsWith(start, StringComparison.OrdinalIgnoreCase))) Add(tool, f.FullName, delete);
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
                    Name = app.Name == "Code" ? "VS Code" : app.Name,
                    Program = app.Name,
                    Databases = folders.SelectMany(f => new[] { Path.Combine(f, "state.vscdb"), Path.Combine(f, "state.vscdb.backup") }).Where(File.Exists).ToList(),
                };
                foreach (string file in editor.Databases)
                    using (var db = Database.Open(file, readOnly: true))
                        if (db != null) editor.Entries += db.Number("SELECT count(*) " + TerminalRows);
                editors.Add(editor);
            }
        }

        const string TerminalRows = "FROM ItemTable WHERE key LIKE 'terminal.history.%' OR key = 'terminal.integrated.bufferState'";

        // ---------------------------------------------------------------- Linux (WSL)

        static void LookForLinux()
        {
            if (Places.Testing) return;
            using (var all = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss"))
            {
                foreach (string id in all?.GetSubKeyNames() ?? new string[0])
                    using (var one = all.OpenSubKey(id))
                        if (one?.GetValue("DistributionName") is string name && !Regex.IsMatch(name, "^(docker-desktop|rancher-desktop|podman-machine)")) distros.Add(name);
            }
        }

        /// <summary>Runs inside a distro as root, so it reaches every account. Mode is list, wipe or open. test.ps1 can pass its own PASSWD file.</summary>
        const string LinuxScript = """
            mode=$1; files=0; lines=0
            if [ "$mode" = open ]; then
              for p in /proc/[0-9]*; do
                case "$(cat "$p/comm" 2>/dev/null)" in bash|zsh|fish|sh|dash|ash|ksh) ;; *) continue;; esac
                case "$(readlink "$p/fd/0" 2>/dev/null)" in /dev/pts/*) ;; *) continue;; esac
                # WSL keeps one hidden login session per user running; that is not a window
                parent=$(sed 's/.*) . \([0-9]*\) .*/\1/' "$p/stat" 2>/dev/null)
                [ "$(cat "/proc/$parent/comm" 2>/dev/null)" = login ] || { echo OPEN; exit 0; }
              done
              exit 0
            fi
            clear_one() {
              [ -f "$1" ] && [ -s "$1" ] || return 0
              c=$(wc -l < "$1"); files=$((files+1)); lines=$((lines+c))
              if [ "$mode" = wipe ]; then
                case "$1" in *.sqlite*|*.db) rm -f -- "$1";; *) : > "$1";; esac
              fi
            }
            while IFS=: read -r _ _ id _ _ home _; do
              [ "$id" = 0 ] || { [ "$id" -ge 1000 ] && [ "$id" -lt 60000 ]; } || continue
              [ -n "$home" ] && [ "$home" != / ] && [ -d "$home" ] || continue
              for f in "$home"/.*[_-]history "$home"/.*[_-]history-*.tmp "$home"/.histfile "$home"/.zhistory "$home"/.history "$home"/.lesshst \
                       "$home"/.local/share/fish/fish_history "$home"/.config/nushell/history.txt "$home"/.config/nushell/history.sqlite3 \
                       "$home"/.local/share/powershell/PSReadLine/*_history.txt "$home"/.ipython/profile_*/history.sqlite \
                       "$home"/.mongodb/mongosh/mongosh_repl_history "$home"/.local/share/atuin/history.db; do clear_one "$f"; done
              # a history file moved with HISTFILE=... in a start-up file (only inside the home folder)
              for rc in .bashrc .bash_profile .profile .zshrc .zshenv; do
                [ -f "$home/$rc" ] || continue
                for p in $(sed -n "s/^[[:space:]]*\(export[[:space:]][[:space:]]*\)\{0,1\}HISTFILE=[\"']\{0,1\}\([^\"' ;]*\).*/\2/p" "$home/$rc"); do
                  case "$p" in '~/'*) p="$home/${p#??}";; '$HOME/'*) p="$home/${p#??????}";; '${HOME}/'*) p="$home/${p#????????}";; esac
                  case "$p" in *..*) ;; "$home"/*) clear_one "$p";; esac
                done
              done
            done < "${PASSWD:-/etc/passwd}"
            echo "TOTAL $files $lines"
            """;

        /// <summary>Runs the script in all given distros at the same time and returns what each one printed.</summary>
        static Dictionary<string, string> RunInLinux(IEnumerable<string> names, string mode)
        {
            string wsl = Path.Combine(Environment.SystemDirectory, "wsl.exe");
            // No quotes around the name: wsl.exe would treat them as part of it.
            // The empty first line catches an invisible mark that Windows can put in front when it uses UTF-8.
            string script = "\n" + LinuxScript.Replace("\r\n", "\n") + "\n";
            var runs = names.ToDictionary(n => n, n => Task.Run(() => Cmd.Run(wsl, "-d " + n + " -u root -e sh -s " + mode, 90, script).Text));
            return runs.ToDictionary(r => r.Key, r => { try { return r.Value.Result; } catch (AggregateException) { return ""; } });
        }

        // ---------------------------------------------------------------- questions and results

        /// <summary>Terminals that are open right now. Bash saves the commands of a window when that window closes.</summary>
        public static List<string> Open()
        {
            var open = editors.Where(e => e.Entries > 0 && e.IsOpen).Select(e => e.Name).ToList();
            if (Places.Testing) return open;

            var shells = Cmd.Running() ?? new List<KeyValuePair<string, string>>();
            bool isShell(string program) => Regex.IsMatch(program, @"^(bash|mintty|zsh|fish)\.exe$", RegexOptions.IgnoreCase);
            if (shells.Any(p => isShell(p.Key) && !Regex.IsMatch(p.Value, @"\s-\w*c(\s|$)"))) open.Add("Git Bash");     // "bash -c" is a program, not a window

            if (distros.Count > 0)
            {
                var running = Cmd.Run(Path.Combine(Environment.SystemDirectory, "wsl.exe"), "--list --running --quiet", 30).Text.Split('\n').Select(l => l.Trim()).ToList();
                open.AddRange(RunInLinux(distros.Where(running.Contains), "open").Where(r => r.Value.Contains("OPEN")).Select(r => r.Key + " (Linux)"));
            }
            return open;
        }

        public static void List()
        {
            foreach (var tool in files.GroupBy(f => f.Tool)) Ui.Row(tool.Key, tool.Any(f => f.Delete) ? "history database" : Ui.Count(tool.Sum(f => Lines(f.Path)), "saved command"));
            if (screens.Count > 0) Ui.Row("Windows Terminal", Ui.Count(screens.Count, "saved screen"));
            foreach (var e in editors.Where(e => e.Entries > 0)) Ui.Row(e.Name, Ui.Count(e.Entries, "saved entry", "saved entries") + (e.IsOpen ? ", open now" : ""));
            foreach (var r in RunInLinux(distros, "list")) Ui.Row(r.Key + " (Linux)", Total(r.Value, out int lines) ? Ui.Count(lines, "saved command") : "did not answer");
        }

        public static void Clean()
        {
            foreach (var tool in files.GroupBy(f => f.Tool))
            {
                int lines = 0, failed = 0;
                foreach (var f in tool)
                {
                    try
                    {
                        if (f.Delete) { File.Delete(f.Path); continue; }
                        int count = Lines(f.Path);
                        MakeEmpty(f.Path);
                        lines += count;
                    }
                    catch (Exception e) when (Disk.IsFileProblem(e)) { failed++; }
                }
                Ui.Row(tool.Key, failed > 0 ? "in use, skipped" : lines > 0 ? "cleared " + Ui.Count(lines, "command") : "cleared");
            }

            if (screens.Count > 0)
            {
                var tally = new Tally();
                foreach (var screen in screens) Disk.Delete(screen, tally);
                Ui.Row("Windows Terminal", tally.Skipped == 0 ? "removed " + Ui.Count(screens.Count, "saved screen") : "some saved screens are in use, skipped");
            }

            foreach (var editor in editors.Where(e => e.Entries > 0))
            {
                if (editor.IsOpen) { Ui.Row(editor.Name, "is open, skipped. Close it and run this again", ConsoleColor.Yellow); continue; }
                Ui.Busy(editor.Name);
                int removed = 0, failed = 0, notRebuilt = 0;
                foreach (string file in editor.Databases)
                {
                    using (var db = Database.Open(file))
                    {
                        // secure_delete overwrites the text, and VACUUM drops older copies from unused parts of the file.
                        if (db == null || !db.Run("PRAGMA secure_delete=ON; DELETE " + TerminalRows)) { failed++; continue; }
                        int changed = db.Changed;
                        removed += changed;
                        if ((changed > 0 || db.Number("PRAGMA freelist_count") > 0) && !db.Run("VACUUM")) notRebuilt++;
                    }
                }
                Ui.Row(editor.Name, "cleared " + Ui.Count(removed, "entry", "entries")
                    + (failed > 0 ? ", " + failed + " could not be opened" : "")
                    + (notRebuilt > 0 ? ", not enough free space to remove older copies" : ""));
            }

            if (distros.Count > 0) Ui.Busy("Linux");
            foreach (var r in RunInLinux(distros, "wipe"))
                Ui.Row(r.Key + " (Linux)", !Total(r.Value, out int lines) ? "did not answer, skipped" : lines > 0 ? "cleared " + Ui.Count(lines, "command") : "nothing saved");
        }

        static bool Total(string text, out int lines)
        {
            var m = Regex.Match(text, @"TOTAL \d+ (\d+)");
            lines = m.Success ? int.Parse(m.Groups[1].Value) : 0;
            return m.Success;
        }

        /// <summary>Counts lines, also while another program has the file open.</summary>
        public static int Lines(string path)
        {
            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(file))
                {
                    int lines = 0;
                    while (reader.ReadLine() != null) lines++;
                    return lines;
                }
            }
            catch (Exception e) when (Disk.IsFileProblem(e)) { return 0; }
        }

        /// <summary>Empties a file in place, so its permissions and any links to it stay as they are.</summary>
        public static void MakeEmpty(string path)
        {
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) file.SetLength(0);
        }
    }
}
