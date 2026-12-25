using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace WinDevCleaner
{
    /// <summary>One place on this PC where a login, token or API key is saved.</summary>
    sealed class Login
    {
        public string Tool, Place;

        /// <summary>Found by its content only, in a program this app does not know. Has a question of its own.</summary>
        public bool Unknown;

        /// <summary>Removes the login. Returns null when that worked, otherwise the reason why not.</summary>
        public Func<string> Remove;
    }

    /// <summary>
    /// Finds the saved logins of command-line tools, editors and apps. It does not ask which programs are installed: it looks for the logins
    /// themselves, so it also finds what an uninstalled program left behind. Known programs are listed in logins.txt.
    /// </summary>
    static class Logins
    {
        public const string InUse = "is open. Close it and run this again";

        sealed class Line { public string Tool, Action, Where; public string[] Places => Where.Split(',').Select(p => p.Trim()).ToArray(); }

        static readonly List<Line> table = ReadTable();

        static List<Line> ReadTable()
        {
            using (var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("logins.txt")))
                return reader.ReadToEnd().Split('\n').Select(l => l.Trim()).Where(l => l != "" && l[0] != '#').Select(l => l.Split(new[] { '|' }, 3))
                    .Select(p => new Line { Tool = p[0].Trim(), Action = p[1].Trim(), Where = p[2].Trim() }).ToList();
        }

        /// <summary>The lines of the table that also count inside Linux: "D" deletes, "K" empties the keys, "S" does that in a script.</summary>
        public static string ForLinux => string.Join("\n", table.Where(l => l.Action == "delete" || l.Action == "keys" || l.Action == "script")
            .SelectMany(l => l.Places.Where(p => p.StartsWith("~/") && !p.Contains("Documents")).Select(p => char.ToUpperInvariant(l.Action[0]) + "|" + l.Tool + "|" + p.Substring(2))));

        // ---------------------------------------------------------------- looking

        /// <summary>Everything that is saved right now. Looking again after the cleaning shows what is left.</summary>
        public static List<Login> Find()
        {
            var all = new List<Login>();
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);       // files that are already covered
            foreach (var line in table)
            {
                switch (line.Action)
                {
                    case "delete": foreach (string p in line.Places.SelectMany(Expand)) AddFile(all, known, line.Tool, p); break;
                    case "keys": foreach (string p in line.Places.SelectMany(Expand)) AddSettings(all, known, line.Tool, p, Keys.Empty); break;
                    case "script": foreach (string p in line.Places.SelectMany(Expand)) AddSettings(all, known, line.Tool, p, Keys.EmptyScript); break;
                    case "session": foreach (string p in line.Places.SelectMany(Expand)) AddSession(all, known, line.Tool, p, true); break;
                    case "rows": AddRows(all, line); break;
                    case "registry": AddRegistry(all, line); break;
                    case "keep": foreach (string p in line.Places.SelectMany(Expand)) known.Add(p); break;
                }
            }
            AddEditors(all);
            AddVariables(all);
            AddWindows(all);
            Search(all, known);
            return all;
        }

        /// <summary>Things that are never touched, because deleting them would lose something for good.</summary>
        public static List<string> Kept()
        {
            var kept = table.Where(l => l.Action == "keep" && l.Places.SelectMany(Expand).Any(p => File.Exists(p) || Disk.FilesBelow(p).Any(f => !Regex.IsMatch(f.Name, @"\.pub$|^(known_hosts|config|authorized_keys)")))).Select(l => l.Tool).ToList();
            if (WindowsLogins.All().Any(t => IsMatch("keep-windows", t.Name, "Password managers"))) kept.Add("Password managers");
            return kept.Distinct().ToList();
        }

        /// <summary>The files and folders on this PC that a place in the table stands for.</summary>
        static List<string> Expand(string place)
        {
            string root = null;
            foreach (var start in new[] { new[] { "~/", Places.Home }, new[] { "%APPDATA%/", Places.Roaming }, new[] { "%LOCALAPPDATA%/", Places.Local },
                                          new[] { "%ProgramFiles(x86)%/", Places.ProgramFiles + " (x86)" } })
                if (place.StartsWith(start[0])) { root = start[1]; place = place.Substring(start[0].Length); }
            if (root == null) throw new FormatException("logins.txt: " + place);

            IEnumerable<string> found = new[] { root };
            foreach (string part in place.Split('/'))
                found = part.Contains("*")
                    ? found.SelectMany(f => Disk.Children(f).Where(c => Like(part, Path.GetFileName(c))))
                    : found.Select(f => Path.Combine(f, part));
            return found.Where(f => File.Exists(f) || Directory.Exists(f)).ToList();
        }

        static bool Like(string pattern, string text) => Regex.IsMatch(text, "^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);

        static string Short(string path) => path.StartsWith(Places.Home, StringComparison.OrdinalIgnoreCase) ? "~" + path.Substring(Places.Home.Length) : path;

        // ---------------------------------------------------------------- files

        static void AddFile(List<Login> all, HashSet<string> known, string tool, string path)
        {
            known.Add(path);
            string real = Disk.Plain(Disk.RealPath(path) ?? path);      // several profiles can share one file with a link
            if (!known.Add(real) && real != path) return;
            if (File.Exists(real) ? Disk.FileSize(real) == 0 : !Disk.FilesBelow(real).Any()) return;
            all.Add(new Login { Tool = tool, Place = Short(path), Remove = () =>
            {
                var tally = new Tally();
                Disk.Delete(real, tally);
                if (real != path) Disk.Delete(path, tally);
                return tally.Skipped == 0 ? null : InUse;
            } });
        }

        static void AddSettings(List<Login> all, HashSet<string> known, string tool, string path, Func<string, string> empty)
        {
            known.Add(path);
            string real = Disk.Plain(Disk.RealPath(path) ?? path);
            if (!known.Add(real) && real != path) return;
            string text = Read(real, 20 << 20);
            if (text == null || empty(text) == text) return;
            all.Add(new Login { Tool = tool, Place = Short(path), Remove = () => Change(real, empty) });
        }

        /// <summary>One byte becomes one character, so every byte that is not a key stays exactly the same. Null when the file is too big or in use.</summary>
        static string Read(string path, long limit)
        {
            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (file.Length > limit) return null;
                    var data = new MemoryStream((int)file.Length);
                    file.CopyTo(data);
                    return Bytes.GetString(data.ToArray());
                }
            }
            catch (Exception e) when (Disk.IsFileProblem(e)) { return null; }
        }

        static readonly Encoding Bytes = Encoding.GetEncoding(28591);

        static string Change(string path, Func<string, string> change)
        {
            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
                {
                    var data = new MemoryStream((int)file.Length);
                    file.CopyTo(data);
                    byte[] changed = Bytes.GetBytes(change(Bytes.GetString(data.ToArray())));
                    file.Position = 0;
                    file.Write(changed, 0, changed.Length);
                    file.SetLength(changed.Length);
                    file.Flush(true);
                    return null;
                }
            }
            catch (UnauthorizedAccessException) { return "is protected against changes"; }
            catch (Exception e) when (Disk.IsFileProblem(e)) { return InUse; }
        }

        // ---------------------------------------------------------------- databases and editors

        static void AddRows(List<Login> all, Line line)
        {
            string[] parts = line.Where.Split('>');
            foreach (string path in Expand(parts[0].Trim()))
            {
                var tables = parts[1].Split(',').Select(t => t.Trim()).ToList();
                using (var db = Database.Open(path, readOnly: true))
                    if (db != null) tables = tables.Where(t => db.Number("SELECT count(*) FROM " + t) > 0).ToList();
                if (tables.Count > 0) all.Add(new Login { Tool = line.Tool, Place = Short(path), Remove = () => DeleteRows(path, tables) });
            }
        }

        static string DeleteRows(string path, IEnumerable<string> from)
        {
            using (var db = Database.Open(path))
            {
                // secure_delete overwrites the text. VACUUM and the checkpoint drop older copies from unused parts of the files.
                if (db == null || !db.Run("PRAGMA secure_delete=ON; " + string.Concat(from.Select(f => "DELETE FROM " + f + ";")))) return InUse;
                return db.Run("VACUUM") && db.Run("PRAGMA wal_checkpoint(TRUNCATE)") ? null : "removed, but older copies can be left in the database";
            }
        }

        const string EditorLogins = "ItemTable WHERE key LIKE 'secret://%' OR key IN ('cursorAuth/accessToken', 'cursorAuth/refreshToken', 'windsurfAuthStatus') OR key LIKE '%windsurf_auth%'";

        /// <summary>VS Code, Cursor and similar editors keep the logins of all their extensions in one small database.</summary>
        static void AddEditors(List<Login> all)
        {
            var folders = Disk.Folders(Places.Roaming).Select(f => f.FullName).ToList();
            foreach (string app in folders)
                foreach (string name in new[] { "state.vscdb", "state.vscdb.backup" })
                {
                    string path = Path.Combine(app, @"User\globalStorage", name), program = Path.GetFileName(app);
                    if (!File.Exists(path)) continue;
                    using (var db = Database.Open(path, readOnly: true))
                        if (db == null || db.Number("SELECT count(*) FROM " + EditorLogins) == 0) continue;
                    all.Add(new Login { Tool = program == "Code" ? "VS Code" : program, Place = Short(Disk.Plain(path)), Remove = () =>
                        Process.GetProcessesByName(program).Length > 0 ? InUse : DeleteRows(path, new[] { EditorLogins }) });
                }
        }

        // ---------------------------------------------------------------- Windows: variables, registry, Credential Manager

        // The test uses keys of its own, so it never touches the settings of the person who runs it.
        static readonly string Root = Places.Testing ? @"Software\WinDevCleanerTest\" : "";

        static void AddVariables(List<Login> all)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(Root + "Environment"))
                foreach (string name in key?.GetValueNames() ?? new string[0])
                {
                    string value = key.GetValue(name) as string ?? "";
                    bool named = Regex.IsMatch(name, "(KEY|TOKEN|SECRET|PASSW(OR)?D|_PAT|CREDENTIALS?)$", RegexOptions.IgnoreCase) && value.Length >= 8 && !Regex.IsMatch(value, @"^[A-Za-z]:\\|^\\\\|^%");
                    if (!named && !Keys.HasCertain(value)) continue;
                    all.Add(new Login { Tool = "Windows variables", Place = name, Remove = () =>
                    {
                        using (var open = Registry.CurrentUser.OpenSubKey(Root + "Environment", true)) open.DeleteValue(name, false);
                        return null;
                    } });
                }
        }

        static void AddRegistry(List<Login> all, Line line)
        {
            string[] parts = line.Where.Split('>');
            IEnumerable<string> keys = new[] { Root.TrimEnd('\\') };
            foreach (string part in parts[0].Trim().Split('/'))
                keys = keys.SelectMany(k =>
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(k))
                        return (key?.GetSubKeyNames() ?? new string[0]).Where(n => Like(part, n)).Select(n => (k + "\\" + n).TrimStart('\\')).ToList();
                });
            foreach (string path in keys.ToList())
                foreach (string name in parts[1].Split(',').Select(v => v.Trim()))
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(path)) if (key?.GetValue(name) == null) continue;
                    all.Add(new Login { Tool = line.Tool, Place = Path.GetFileName(path), Remove = () =>
                    {
                        using (var open = Registry.CurrentUser.OpenSubKey(path, true)) open.DeleteValue(name, false);
                        return null;
                    } });
                }
        }

        static bool IsMatch(string action, string target, string tool = null) =>
            table.Any(l => l.Action == action && (tool == null || l.Tool == tool) && l.Places.Any(p => Like(p, target)));

        static void AddWindows(List<Login> all)
        {
            foreach (var entry in WindowsLogins.All())
            {
                if (IsMatch("keep-windows", entry.Name)) continue;
                var line = table.FirstOrDefault(l => l.Action == "windows" && l.Places.Any(p => Like(p, entry.Name)));
                string name = Regex.Replace(entry.Name, @"[0-9A-Fa-f-]{24,}|[A-Za-z0-9_-]{40,}|[\w.+-]+@[\w-]+\.[\w.-]+", "...");      // no names of people in the log
                all.Add(new Login { Tool = line?.Tool ?? "Windows logins", Place = name, Unknown = line == null, Remove = () => WindowsLogins.Remove(entry) ? null : "could not be removed" });
            }
        }

        // ---------------------------------------------------------------- everything the table does not know

        static readonly string[] Cookies = { @"Network\Cookies", @"Network\Cookies-journal", "Cookies", "Cookies-journal", @"Network\Trust Tokens", @"Network\Trust Tokens-journal", @"Network\Device Bound Sessions", @"Network\Device Bound Sessions-journal" };
        static readonly string[] WebStorage = { "Local Storage", "Session Storage", "IndexedDB", "WebStorage", @"Service Worker\CacheStorage", "Login Data", "Login Data-journal", "Web Data", "Web Data-journal" };

        /// <summary>
        /// An app that is built like a browser. Cookies can always go. The web storage of an app can also contain notes or drafts that exist
        /// nowhere else, so it is only removed for apps in the table.
        /// </summary>
        static void AddSession(List<Login> all, HashSet<string> known, string tool, string folder, bool everything)
        {
            folder = Disk.Plain(folder);
            if (!known.Add(folder)) return;
            var items = Cookies.Concat(everything ? WebStorage : new string[0]).Select(i => Path.Combine(folder, i)).Concat(File.Exists(Path.Combine(Path.GetDirectoryName(folder), "Local State")) ? new[] { Path.Combine(Path.GetDirectoryName(folder), "Snapshots") } : new string[0]).Where(i => File.Exists(i) || Directory.Exists(i)).ToList();
            bool used = everything && WebStorage.Any(i => Directory.Exists(Path.Combine(folder, i))) || items.Where(i => i.EndsWith("Cookies")).Any(HasCookies);
            if (!used) return;
            all.Add(new Login { Tool = tool, Place = Short(folder), Remove = () =>
            {
                var tally = new Tally();
                foreach (string item in items) Disk.Delete(item, tally);
                return tally.Skipped == 0 ? null : InUse;
            } });
        }

        static bool HasCookies(string path)
        {
            using (var db = Database.Open(path, readOnly: true)) return db == null || !db.Run("SELECT 1 FROM cookies LIMIT 1") || db.Number("SELECT count(*) FROM cookies") > 0;
        }

        // Folders with program code, copies of other people's files, or millions of small files
        static readonly HashSet<string> Boring = new HashSet<string>(("node_modules .git site-packages cache caches cacheddata cachedextensionvsixs code\u00A0cache gpucache cache2 logs log extensions extensions_cache " +
            "package\u00A0cache crashdumps crashpad packages registry toolchains vendor dist models blobs programs user\u00A0data workspacestorage history projects sessions archived_sessions file-history " +
            "plugins marketplaces skills worktrees component_crx_cache extensions_crx_cache service\u00A0worker indexeddb local\u00A0storage session\u00A0storage blob_storage videodecodestats optimizationguidepredictionmodels " +
            "cachestorage webstorage inetcache aggmru wheels archive-v0 simple-v18 _npx _cacache content-v2 docker wsl python pyenv rustup go nvm volta conda miniconda3 anaconda3 pkgs envs lib libs include share bin doc docs locales resources assets themes icons fonts").Split(' ').Select(n => n.Replace('\u00A0', ' ')),
            StringComparer.OrdinalIgnoreCase);

        static bool IsBoring(string folder) => Boring.Contains(folder) || folder.EndsWith("-cache", StringComparison.Ordinal) || folder == "go-build";

        /// <summary>The name of the file says what is in it, for example auth.json, credentials.json or mcp-secrets.env.</summary>
        static readonly Regex LoginName = new Regex(@"(^|[._-])(auth|oauth|credentials?|creds|tokens?|secrets?|login)([._-]|$)|\.env$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        static string Simple(string name) => Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]|cli$", "");

        static bool IsSettings(string name)
        {
            if (name.EndsWith(".signature.json", StringComparison.OrdinalIgnoreCase)) return false;
            string extension = Path.GetExtension(name);
            return extension == "" || extension == name ? name[0] == '.' || LoginName.IsMatch(name) || name == "config" : SettingsFiles.Contains(extension);
        }

        /// <summary>The program a path belongs to: the first folder after AppData or the home folder that is not a collection of many programs.</summary>
        static string ToolOf(string path)
        {
            foreach (string root in new[] { Path.Combine(Places.Local, "Packages"), Places.Roaming, Places.Local, Places.Home })
            {
                if (!path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                var parts = path.Substring(root.Length + 1).Split('\\').SkipWhile(p => Regex.IsMatch(p, @"^(\.config|\.cache|\.local|share|state|xdg\.\w+)$")).ToList();
                string name = Regex.Replace(Regex.Replace(parts.FirstOrDefault() ?? "", "_[a-z0-9]{13}$", ""), "^[0-9A-F]{8}[.]|^[.]", "");
                return name == "Code" ? "VS Code" : table.FirstOrDefault(l => Simple(l.Tool) == Simple(name))?.Tool ?? name;
            }
            return path;
        }

        static readonly HashSet<string> SettingsFiles = new HashSet<string>(new[] { ".json", ".jsonc", ".yml", ".yaml", ".toml", ".ini", ".cfg", ".conf", ".config", ".env", ".properties", ".xml", ".rc", ".cnf", ".plist", ".token", ".credentials" }, StringComparer.OrdinalIgnoreCase);

        /// <summary>Walks once through AppData and the hidden folders of the home folder, and finds app logins and settings files with keys.</summary>
        static void Search(List<Login> all, HashSet<string> known)
        {
            var starts = Disk.Folders(Places.Roaming).Concat(Disk.Folders(Places.Local)).Concat(Disk.Folders(Places.Home).Where(f => f.Name.StartsWith(".")))
                .Concat(Disk.Folders(Path.Combine(Places.Local, "Packages"))).Concat(Disk.Folders(Path.Combine(Places.Local, "Temp"))).Select(f => Disk.Plain(f.FullName))
                .Where(f => !Browsers.Owns(f) && !Regex.IsMatch(Path.GetFileName(f), @"^(MicrosoftWindows|Microsoft\.Windows)\.|^WindowsOobeAppHost$") && !(IsBoring(Path.GetFileName(f)) || f.EndsWith(@"\Temp", StringComparison.OrdinalIgnoreCase) || f.EndsWith(@"\claude", StringComparison.OrdinalIgnoreCase) && f.Contains(@"\Temp\"))).ToList();

            var found = new ConcurrentBag<Login>();
            Parallel.ForEach(starts, new ParallelOptions { MaxDegreeOfParallelism = 8 }, start =>
            {
                                bool isTemp = start.StartsWith(Path.Combine(Places.Local, "Temp") + "\\", StringComparison.OrdinalIgnoreCase);
                var todo = new Stack<KeyValuePair<string, int>>();
                todo.Push(new KeyValuePair<string, int>(start, 0));
                while (todo.Count > 0)
                {
                    var next = todo.Pop();
                    lock (known) if (Browsers.Owns(next.Key) || known.Contains(next.Key) && !File.Exists(Path.Combine(next.Key, "Preferences"))) continue;
                    if (File.Exists(Path.Combine(next.Key, @"Network\Cookies")) || File.Exists(Path.Combine(next.Key, "Cookies")) && Path.GetFileName(next.Key) != "Network")
                    {
                        var one = new List<Login>();
                        lock (known) AddSession(one, known, isTemp ? "Browsers of other programs" : ToolOf(next.Key), next.Key, isTemp);
                        foreach (var login in one) found.Add(login);
                    }
                    if (!isTemp && !File.Exists(Path.Combine(next.Key, "Preferences")))      // that is the inside of a browser
                        foreach (var file in Disk.Files(next.Key).Where(f => f.Length > 20 && f.Length < 512 << 10 && IsSettings(f.Name)))
                        {
                            bool isLogin = LoginName.IsMatch(file.Name);
                            string path = Disk.Plain(file.FullName);
                            lock (known) if (known.Contains(path)) continue;
                            string text = Read(path, 512 << 10);
                            if (text != null && Keys.HasCertain(text)) 
                                found.Add(new Login { Tool = ToolOf(path), Place = Short(path), Unknown = !isLogin, Remove = () => Change(path, t => Keys.EmptyCertain(isLogin ? Keys.Empty(t) : t)) });
                        }
                    if (next.Value < 5)
                        foreach (var sub in Disk.Folders(next.Key).Where(f => !IsBoring(f.Name))) todo.Push(new KeyValuePair<string, int>(Disk.Plain(sub.FullName), next.Value + 1));
                }
            });
            all.AddRange(found.OrderBy(l => l.Tool, StringComparer.OrdinalIgnoreCase).ThenBy(l => l.Place));
        }
    }
}
