using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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

        /// <summary>An app with a window, not a command-line tool.</summary>
        public bool IsApp;

        /// <summary>Keys that people typed into the settings themselves, for example for MCP servers.</summary>
        public bool IsApiKey;

        /// <summary>Found by its content only, in a program that is not in the table.</summary>
        public bool IsUnknown;

        /// <summary>An app found by how it is built. Only its cookies are removed, because its other data can contain notes or drafts.</summary>
        public bool OnlyCookies;

        /// <summary>Files or folders that an open program can hold.</summary>
        public string[] Held;

        /// <summary>Removes the login. Returns null when that worked, otherwise the reason why not. No function when the app can only say where it is.</summary>
        public Func<string> Remove;
    }

    /// <summary>
    /// Finds the saved logins of command-line tools, editors and apps. It does not ask which programs are installed: it looks for the logins
    /// themselves, so it does not matter how a program was installed, and it also finds what an uninstalled program left behind.
    /// </summary>
    static class Logins
    {
        const string InUse = "is open. Close it and run this again";

        // ---------------------------------------------------------------- the lines of the list

        public static IEnumerable<Item> Items()
        {
            var all = Find();
            foreach (var tool in all.GroupBy(l => l.Tool, StringComparer.OrdinalIgnoreCase).Where(g => g.Any(l => !l.IsUnknown)).OrderBy(g => { int i = Table.Lines.FindIndex(l => Ui.Is(l.Tool, g.Key)); return i < 0 ? int.MaxValue : i; }).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
                yield return ForTool(tool.Key, tool.ToList());

            var windows = WindowsEntries(known: false);
            if (windows.Count > 0) yield return ForUnknown(Groups.Apps, "Other Windows logins", windows, "remove them", "Removes them from the Windows Credential Manager.", "login");

            foreach (var item in Variables()) yield return item;

            foreach (var tool in all.GroupBy(l => l.Tool, StringComparer.OrdinalIgnoreCase).Where(g => g.All(l => l.IsUnknown)).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
                yield return ForUnknown(Groups.Others, tool.Key, tool.ToList(), "empty the keys", "Empties what looks like a key in its settings, and covers it with **** in its other files.", "place");

            foreach (var line in Table.With("keep").Where(l => l.Places.SelectMany(Table.Expand).Any(p => File.Exists(p) || Disk.FilesBelow(p).Any())).Concat(WindowsLogins.All().Any(t => IsMatch("keep-windows", t.Name, "Password managers")) ? Table.With("keep-windows").Where(l => l.Tool == "Password managers") : new Table.Line[0])
                .GroupBy(l => l.Tool).Select(g => g.First()))
                yield return new Item { Group = Groups.Locked, Name = line.Tool, Locked = Table.Text(line.Tool, "why") ?? "Without it, you could lose access to something for good." };
        }

        static Item ForTool(string tool, List<Login> own)
        {
            own = own.Where(l => l.Remove != null).ToList();
            var logins = own.Where(l => !l.IsApiKey && !l.IsUnknown).ToList();
            var keys = own.Where(l => l.IsApiKey || l.IsUnknown).ToList();
            bool onlyCookies = logins.Count > 0 && logins.All(l => l.OnlyCookies), isGuess = keys.All(l => l.IsUnknown), isApp = Table.Lines.FirstOrDefault(l => Ui.Is(l.Tool, tool))?.IsApp ?? own.Any(l => l.IsApp);
            string lost = Table.Text(tool, "lost");
            var choices = new List<Choice>();
            if (logins.Count > 0)
                choices.Add(new Choice
                {
                    Name = Table.Text(tool, "name") ?? (onlyCookies ? "cookies only" : keys.Count > 0 ? "login only" : "sign out"), Lost = lost,
                    Text = Table.Text(tool, "about") ?? (onlyCookies ? "Removes its cookies. If it still opens afterwards, sign out inside the app."
                        : keys.Count > 0 ? "Signs you out. API keys that you entered in the settings yourself stay." : "Removes the saved login. You log in again when you need it."),
                    Clean = () => Remove(logins), Rest = () => logins.Select(l => l.Place),
                });
            if (keys.Count > 0)
                choices.Add(new Choice
                {
                    Name = logins.Count == 0 ? "empty the API keys" : onlyCookies ? "cookies + keys" : "login + API keys",
                    Lost = isGuess ? "They cannot be restored, and a program can need such a key to read its own data." : "The keys cannot be restored. Save the ones you still need first.",
                    Text = (logins.Count > 0 ? "Also empties" : "Empties") + (isGuess ? " what looks like a key in its files." : " the API keys in its settings, for example the keys of MCP servers."),
                    Clean = () => Remove(own), Rest = () => own.Select(l => l.Place),
                });
            // Some programs write their login again when they close, so they have to be closed before.
            string program = Table.Text(tool, "process");
            Func<bool> isRunning = () => program != null && !Places.Testing && Process.GetProcessesByName(program).Length > 0;
            foreach (var choice in choices)
            {
                var clean = choice.Clean;
                choice.Clean = () => isRunning() ? Outcome.Warning("is open, so nothing was changed. Close it and run this again") : clean();
            }
            string found = logins.Count == 0 ? "API keys" : onlyCookies ? "cookies" : Ui.Count(logins.Count, "login");
            return new Item
            {
                Group = isApp ? Groups.Apps : Groups.Tools, Name = tool, Found = found, Choices = choices.ToArray(), Stays = Table.Text(tool, "stays") ?? (isApp ? "settings and your files" : "all other settings"),
                Detail = found + (logins.Count > 0 && keys.Count > 0 ? ", and API keys in " + Ui.Count(keys.Count, "file") : ""), Files = () => own.Where(l => l.Held != null).SelectMany(l => l.Held),
                CloseFirst = () => isRunning() ? tool : null,
            };
        }

        static Item ForUnknown(string group, string name, List<Login> own, string action, string text, string word)
        {
            var can = own.Where(l => l.Remove != null).ToList();
            var choices = new List<Choice> { new Choice { Name = "only list them", Text = "Shows where they are. Nothing is changed.",
                Clean = () => new Outcome { Text = "nothing changed, " + Ui.Count(own.Count, word) + ":", More = own.Select(l => l.Place + (l.Remove == null ? "  (in a database, sign out inside the program)" : "")).Distinct() } } };
            if (can.Count > 0) choices.Add(new Choice { Name = action, Text = text, Lost = "They cannot be restored, and a program can need them to read its own data.", Clean = () => Remove(can), Rest = () => can.Select(l => l.Place) });
            return new Item { Group = group, Name = name, Found = Ui.Count(own.Count, word), Detail = Ui.Count(own.Count, word) + (group == Groups.Others ? " with something that looks like a key" : " of programs that are not known by name"), Stays = "all other files and settings",
                Choices = choices.ToArray(), Files = () => own.Where(l => l.Held != null).SelectMany(l => l.Held) };
        }

        static Outcome Remove(List<Login> own)
        {
            var problems = new List<string>();
            foreach (var login in own)
            {
                try { string problem = login.Remove(); if (problem != null) problems.Add(problem); }
                catch (Exception e) { Log.Add("    " + e); problems.Add(login.Place + ": " + e.Message.Split('\r', '\n')[0]); }
            }
            int good = own.Count - problems.Count;
            string text = (good > 0 ? "removed" + (good > 1 ? " from " + good + " places" : "") : "") + (good > 0 && problems.Count > 0 ? ", but it " : "") + string.Join(", ", problems.Distinct());
            return problems.Count > 0 ? Outcome.Warning(text) : text;
        }

        // ---------------------------------------------------------------- looking

        /// <summary>Every login that is saved right now.</summary>
        static List<Login> Find()
        {
            var all = new List<Login>();
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);       // files that are already covered
            foreach (var line in Table.Lines)
            {
                switch (line.Action)
                {
                    case "delete": foreach (string p in line.Places.SelectMany(Table.Expand)) AddFile(all, known, line, p); break;
                    case "keys": case "apikeys": foreach (string p in line.Places.SelectMany(Table.Expand)) AddSettings(all, known, line, p, Keys.Empty); break;
                    case "script": foreach (string p in line.Places.SelectMany(Table.Expand)) AddSettings(all, known, line, p, Keys.EmptyScript); break;
                    case "block": foreach (string p in Table.Expand(line.Where.Split('>')[0].Trim())) AddSettings(all, known, line, p, t => Keys.EmptyBlock(t, line.Where.Split('>')[1].Trim())); break;
                    case "session": foreach (string p in line.Places.SelectMany(Table.Expand)) AddSession(all, known, line.Tool, p, true); break;
                    case "rows": AddRows(all, line); foreach (string p in Table.Expand(line.Where.Split('>')[0].Trim())) known.Add(p); break;
                    case "registry": AddRegistry(all, line); break;
                    case "commands": foreach (string p in Table.Expand(line.Where.Split('>')[0].Trim())) known.Add(p); break;
                    case "keep": case "own": case "prompts": case "typed": case "chats": case "copies": foreach (string p in line.Places.SelectMany(Table.Expand)) known.Add(p); break;
                }
            }
            AddEditors(all);
            all.AddRange(WindowsEntries(known: true));
            AddLinux(all);
            Search(all, known);
            return all;
        }

        public static string Short(string path) => path.StartsWith(Places.Home, StringComparison.OrdinalIgnoreCase) ? "~" + path.Substring(Places.Home.Length) : path;

        /// <summary>One line of the table can stand for several editors.</summary>
        static string NameOf(Table.Line line, string path) => line.Tool == "VS Code and similar" ? Table.EditorName(path.Substring(Places.Roaming.Length + 1).Split('\\')[0]) : line.Tool;

        // ---------------------------------------------------------------- files

        static void AddFile(List<Login> all, HashSet<string> known, Table.Line line, string path)
        {
            known.Add(path);
            string real = Disk.Plain(Disk.RealPath(path) ?? path);      // several profiles can share one file with a link
            bool isLink = !Ui.Is(real, path);                           // Windows does not care about capitals, so the same name in other capitals is the same file
            if (!known.Add(real) && isLink) return;
            if (File.Exists(real) ? Disk.FileSize(real) == 0 : !Disk.FilesBelow(real).Any()) return;
            all.Add(new Login { Tool = line.Tool, Place = Short(path), IsApp = line.IsApp, Held = line.IsApp ? new[] { real } : null, Remove = () =>
            {
                var tally = new Tally();
                Disk.Delete(real, tally);
                if (isLink) Disk.Delete(path, tally);
                return tally.Skipped == 0 ? null : InUse;
            } });
        }

        static void AddSettings(List<Login> all, HashSet<string> known, Table.Line line, string path, Func<string, string> empty)
        {
            known.Add(path);
            string real = Disk.Plain(Disk.RealPath(path) ?? path);
            if (!known.Add(real) && !Ui.Is(real, path)) return;
            string text = Read(real, 20 << 20);
            if (text == null || empty(text) == text) return;
            all.Add(new Login { Tool = NameOf(line, path), Place = Short(path), IsApp = line.IsApp, IsApiKey = line.Action == "apikeys", Remove = () => Change(real, empty) });
        }

        /// <summary>One byte becomes one character, so every byte that is not a key stays exactly the same. Null when the file is too big or in use.</summary>
        public static string Read(string path, long limit)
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

        public const string Refused = "could not be emptied without damaging the file, so it was left as it is";

        /// <summary>The changed content, or null when the file was valid JSON before and would not be afterwards. Then nothing is written.</summary>
        public static byte[] Changed(byte[] data, Func<string, string> change)
        {
            byte[] changed = Bytes.GetBytes(change(Bytes.GetString(data)));
            return Json.IsValid(data) && !Json.IsValid(changed) ? null : changed;
        }

        public static string Change(string path, Func<string, string> change)
        {
            try
            {
                bool refused = false;
                Terminals.Rewrite(path, data => { var changed = Changed(data, change); refused = changed == null; return changed ?? data; });
                return refused ? Refused : null;
            }
            catch (UnauthorizedAccessException) { return "is protected against changes"; }
            catch (Exception e) when (Disk.IsFileProblem(e)) { return InUse; }
        }

        // ---------------------------------------------------------------- databases and editors

        static void AddRows(List<Login> all, Table.Line line)
        {
            string[] parts = line.Where.Split('>');
            foreach (string path in Table.Expand(parts[0].Trim()))
            {
                var tables = parts[1].Split(',').Select(t => t.Trim()).ToList();
                using (var db = Database.Open(path, readOnly: true))
                    if (db != null) tables = tables.Where(t => db.Number("SELECT count(*) FROM " + t) > 0).ToList();
                if (tables.Count > 0) all.Add(new Login { Tool = line.Tool, Place = Short(path), IsApp = line.IsApp, Remove = () => DeleteRows(path, tables) });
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
                    all.Add(new Login { Tool = Table.EditorName(program), Place = Short(Disk.Plain(path)), IsApp = true, Remove = () =>
                        Process.GetProcessesByName(program).Length > 0 ? InUse : DeleteRows(path, new[] { EditorLogins }) });
                }
        }

        // ---------------------------------------------------------------- Windows: variables, registry, Credential Manager

        // The test uses keys of its own, so it never touches the settings of the person who runs it.
        static readonly string Root = Places.Testing ? @"Software\WinDevCleanerTest" + Places.TestNumber + "\\" : "";

        static IEnumerable<Item> Variables()
        {
            foreach (var item in Variables(Registry.CurrentUser, Root + "Environment", "a variable in Windows that contains a key")) yield return item;
            if (!Places.Testing) foreach (var item in Variables(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment", "a variable for all users of this PC that contains a key")) yield return item;
        }

        static List<Item> Variables(RegistryKey root, string path, string about)
        {
            var items = new List<Item>();
            using (var key = root.OpenSubKey(path))
                foreach (string name in key?.GetValueNames() ?? new string[0])
                {
                    string value = key.GetValue(name) as string ?? "";
                    bool named = Regex.IsMatch(name, "(KEY|TOKEN|SECRET|PASSW(OR)?D|_PAT|CREDENTIALS?)$", RegexOptions.IgnoreCase) && value.Length >= 8 && !Regex.IsMatch(value, @"^[A-Za-z]:\\|^\\\\|^%");
                    if (!named && !Keys.HasCertain(value)) continue;
                    items.Add(new Item { Group = Groups.Variables, Name = name, Found = "Windows", Detail = about, Choices = new[] { new Choice
                    {
                        Name = "remove", Text = "Removes this variable from Windows. Programs that use it stop working until you set it again.", Lost = "The value cannot be restored. Save it first if you still need it.",
                        Clean = () =>
                        {
                            try { using (var open = root.OpenSubKey(path, true)) open.DeleteValue(name, false); }
                            catch (Exception e) when (e is System.Security.SecurityException || e is UnauthorizedAccessException) { return Outcome.Warning("needs an administrator. Right-click the app and choose \"Run as administrator\""); }
                            WindowsLogins.HaveVariablesChanged = true;
                            return "removed";
                        },
                        Rest = () => new[] { name },
                    } } });
                }
            return items;
        }

        static void AddRegistry(List<Login> all, Table.Line line)
        {
            string[] parts = line.Where.Split('>');
            IEnumerable<string> keys = new[] { Root.TrimEnd('\\') };
            foreach (string part in parts[0].Trim().Split('/'))
                keys = keys.SelectMany(k =>
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(k))
                        return (key?.GetSubKeyNames() ?? new string[0]).Where(n => Table.Like(part, n)).Select(n => (k + "\\" + n).TrimStart('\\')).ToList();
                });
            foreach (string path in keys.ToList())
                foreach (string name in parts[1].Split(',').Select(v => v.Trim()))
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(path)) if (key?.GetValue(name) == null) continue;
                    all.Add(new Login { Tool = line.Tool, Place = "Registry: " + Path.GetFileName(path), IsApp = line.IsApp, Remove = () =>
                    {
                        using (var open = Registry.CurrentUser.OpenSubKey(path, true)) open.DeleteValue(name, false);
                        return null;
                    } });
                }
        }

        static bool IsMatch(string action, string target, string tool = null) => Table.With(action).Any(l => (tool == null || l.Tool == tool) && l.Places.Any(p => Table.Like(p, target)));

        static List<Login> WindowsEntries(bool known)
        {
            var found = new List<Login>();
            foreach (var entry in WindowsLogins.All().Where(e => !IsMatch("keep-windows", e.Name)))
            {
                var line = Table.With("windows").FirstOrDefault(l => l.Places.Any(p => Table.Like(p, entry.Name)));
                if (line != null != known) continue;
                string name = Regex.Replace(entry.Name, @"[0-9A-Fa-f-]{24,}|[A-Za-z0-9_-]{40,}|[\w.+-]+@[\w-]+\.[\w.-]+", "...");      // no names of people in the log
                found.Add(new Login { Tool = line?.Tool, Place = "Credential Manager: " + name, IsApp = line?.IsApp ?? false, Remove = () => WindowsLogins.Remove(entry) ? null : "could not be removed" });
            }
            return found;
        }

        // ---------------------------------------------------------------- Linux

        static void AddLinux(List<Login> all)
        {
            var done = new HashSet<string>();
            var keep = Table.With("keep", "own").SelectMany(l => l.Places).Where(p => p.StartsWith("~/")).Select(p => p.Substring(2)).ToList();
            foreach (var file in Linux.Files.Where(f => "DKASPU".Contains(f.Kind)).OrderBy(f => f.Kind == "U"))
            {
                bool isNew = done.Add(file.Distro + file.Path);
                if (file.Kind == "P" || !isNew) continue;
                if (file.Kind == "D") { all.Add(new Login { Tool = file.Tool, Place = file.Place, Remove = () => Linux.Delete(file) }); continue; }
                string text = Bytes.GetString(file.Data);
                if (file.Kind != "U")
                {
                    Func<string, string> empty = file.Kind == "S" ? Keys.EmptyScript : Keys.Empty;
                    if (empty(text) != text) all.Add(new Login { Tool = file.Tool, Place = file.Place, IsApiKey = file.Kind == "A", Remove = () => ChangeInLinux(file, empty) });
                    continue;
                }
                string name = file.Below.Split('/').Last();
                if (keep.Any(k => Table.Like(k, file.Below) || file.Below.StartsWith(k + "/")) || !IsSettings(name) || !Keys.HasCertain(text)) continue;
                Add(all, file.Below, file.Place, LoginName.IsMatch(name), change => ChangeInLinux(file, change));
            }
        }

        static string ChangeInLinux(LinuxFile file, Func<string, string> change)
        {
            bool refused = false;
            string problem = Linux.Change(file, data => { var changed = Changed(data, change); refused = changed == null; return changed ?? data; });
            return refused ? Refused : problem;
        }

        /// <summary>A settings file with something that is certainly a key. When its name says that it is a login, all keys in it go.</summary>
        static void Add(ICollection<Login> all, string below, string place, bool isLogin, Func<Func<string, string>, string> change)
        {
            string tool = Table.ToolOf(below, out bool isKnown);
            all.Add(new Login { Tool = tool, Place = place, IsUnknown = !isLogin && !isKnown, IsApiKey = !isLogin && isKnown, Remove = () => change(t => Keys.EmptyCertain(isLogin ? Keys.Empty(t) : t)) });
        }

        // ---------------------------------------------------------------- everything the table does not know

        static readonly string[] Cookies = { @"Network\Cookies", @"Network\Cookies-journal", "Cookies", "Cookies-journal", @"Network\Trust Tokens", @"Network\Trust Tokens-journal", @"Network\Device Bound Sessions", @"Network\Device Bound Sessions-journal" };
        static readonly string[] WebStorage = { "Local Storage", "Session Storage", "IndexedDB", "WebStorage", @"Service Worker\CacheStorage", "Login Data", "Login Data-journal", "Web Data", "Web Data-journal" };

        /// <summary>
        /// An app that is built like a browser. Cookies can always go. The web storage of an app can also contain notes or drafts that exist
        /// nowhere else, so it is only removed for apps in the table.
        /// </summary>
        static void AddSession(ICollection<Login> all, HashSet<string> known, string tool, string folder, bool everything)
        {
            folder = Disk.Plain(folder);
            lock (known) if (!known.Add(folder + "|session")) return;
            var items = Cookies.Concat(everything ? WebStorage : new string[0]).Select(i => Path.Combine(folder, i)).Concat(File.Exists(Path.Combine(Path.GetDirectoryName(folder), "Local State")) ? new[] { Path.Combine(Path.GetDirectoryName(folder), "Snapshots") } : new string[0]).Where(i => File.Exists(i) || Directory.Exists(i)).ToList();
            bool used = everything && WebStorage.Any(i => Directory.Exists(Path.Combine(folder, i))) || items.Where(i => i.EndsWith("Cookies")).Any(HasCookies);
            if (!used) return;
            all.Add(new Login { Tool = tool, Place = Short(folder), IsApp = true, OnlyCookies = !everything, Held = items.ToArray(), Remove = () =>
            {
                var tally = new Tally();
                foreach (string item in items) Disk.Delete(item, tally);
                return tally.Skipped == 0 ? null : InUse;
            } });
        }

        static bool HasCookies(string path)
        {
            using (var db = Database.Open(path, readOnly: true, wait: 200)) return db == null || !db.Run("SELECT 1 FROM cookies LIMIT 1") || db.Number("SELECT count(*) FROM cookies") > 0;
        }

        /// <summary>Logs, histories, sessions and databases that the last search saw, with the name of their program. They are searched for keys afterwards.</summary>
        public static List<KeyValuePair<string, string>> OtherFiles = new List<KeyValuePair<string, string>>();

        static HashSet<string> Set(string names) => new HashSet<string>(names.Split(' ').Select(n => n.Replace('+', ' ')), StringComparer.OrdinalIgnoreCase);

        // Folders with program code, copies of other people's files, or millions of small files
        static readonly HashSet<string> Boring = Set("node_modules .git site-packages cache caches cacheddata cachedextensionvsixs code+cache gpucache cache2 extensions extensions_cache " +
            "package+cache crashdumps crashpad packages registry toolchains vendor dist models blobs programs user+data workspacestorage " +
            "plugins marketplaces skills worktrees component_crx_cache extensions_crx_cache service+worker indexeddb local+storage session+storage blob_storage videodecodestats optimizationguidepredictionmodels " +
            "cachestorage webstorage inetcache aggmru wheels archive-v0 simple-v18 _npx _cacache content-v2 docker wsl python pyenv rustup go nvm volta conda miniconda3 anaconda3 pkgs envs lib libs include share bin doc docs locales resources assets themes icons fonts");

        // Folders in which AI tools and other programs keep what was said or done. An unknown AI tool is found by the keys in here.
        static readonly HashSet<string> Talks = Set("history projects sessions archived_sessions file-history conversations conversation chats chat threads transcripts messages logs log tasks checkpoints");

        static readonly HashSet<string> SettingsFiles = Set(".json .jsonc .yml .yaml .toml .ini .cfg .conf .config .env .properties .xml .rc .cnf .plist .token .credentials");
        static readonly HashSet<string> TextFiles = Set(".jsonl .ndjson .txt .md .log");
        static readonly HashSet<string> DatabaseFiles = Set(".db .sqlite .sqlite3");

        // Folders in which Windows keeps its own keys and data. Nothing in there is the login of a program, and nothing in there may change.
        static readonly HashSet<string> PartsOfWindows = Set("Windows Protect Crypto Credentials SystemCertificates Vault Network TokenBroker OneAuth IdentityCache WindowsApps Windows+Defender Event+Viewer Internet+Explorer");

        static bool IsPartOfWindows(string path) => PartsOfWindows.Contains(Path.GetFileName(path)) && Ui.Is(Path.GetFileName(Path.GetDirectoryName(path)), "Microsoft");

        static bool IsBoring(string folder) => Boring.Contains(folder) || folder.EndsWith("-cache", StringComparison.Ordinal) || folder == "go-build";

        /// <summary>The name of the file says what is in it, for example auth.json, credentials.json or mcp-secrets.env.</summary>
        static readonly Regex LoginName = new Regex(@"(^|[._-])(auth|oauth|credentials?|creds|tokens?|secrets?|login)([._-]|$)|\.env$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        static bool IsSettings(string name)
        {
            if (name.EndsWith(".signature.json", StringComparison.OrdinalIgnoreCase)) return false;
            string extension = Path.GetExtension(name);
            return extension == "" || extension == name ? name[0] == '.' || LoginName.IsMatch(name) || name == "config" : SettingsFiles.Contains(extension);
        }

        static bool IsText(string name, bool isTalk)
        {
            string extension = Path.GetExtension(name);
            return TextFiles.Contains(extension) || isTalk && (extension == "" || SettingsFiles.Contains(extension)) || extension != name && (extension == "" || extension == ".json") && name.IndexOf("history", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>The path below AppData or the home folder, where the name of the program begins.</summary>
        static string BelowStart(string path)
        {
            foreach (string root in new[] { Path.Combine(Places.Local, "Packages"), Places.Roaming, Places.Local, Places.Home })
                if (path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) return path.Substring(root.Length + 1);
            return path;
        }

        sealed class Folder { public string Path; public int Level; public bool IsTalk; }

        /// <summary>
        /// Walks once through AppData and the hidden folders of the home folder. Finds apps that are built like a browser and settings files with keys,
        /// and remembers the logs, histories and sessions of all programs for later.
        /// </summary>
        static void Search(List<Login> all, HashSet<string> known)
        {
            var starts = Disk.Folders(Places.Roaming).Concat(Disk.Folders(Places.Local)).Concat(Disk.Folders(Places.Home).Where(f => f.Name.StartsWith(".")))
                .Concat(Disk.Folders(Path.Combine(Places.Local, "Packages"))).Concat(Disk.Folders(Path.Combine(Places.Local, "Temp"))).Select(f => Disk.Plain(f.FullName))
                .Where(f => !Browsers.Owns(f) && !Regex.IsMatch(Path.GetFileName(f), @"^(MicrosoftWindows|Microsoft\.Windows)\.|^WindowsOobeAppHost$") && !(IsBoring(Path.GetFileName(f)) || f.EndsWith(@"\Temp", StringComparison.OrdinalIgnoreCase)
                    || f.EndsWith(@"\Win-Dev-Cleaner", StringComparison.OrdinalIgnoreCase) || f.EndsWith(@"\claude", StringComparison.OrdinalIgnoreCase) && f.Contains(@"\Temp\"))).ToList();
            var found = new ConcurrentBag<Login>();
            var texts = new ConcurrentBag<string>();
            bool isKnown(string path) { lock (known) return known.Contains(path); }

            void look(FileInfo file, bool isTalk)
            {
                string path = Disk.Plain(file.FullName);
                if (file.Length <= 20 || isKnown(path)) return;
                if (!isTalk && file.Length < 512 << 10 && IsSettings(file.Name))
                {
                    string text = Read(path, 512 << 10);
                    if (text == null || !Keys.HasCertain(text)) return;
                    var one = new List<Login>();
                    Add(one, BelowStart(path), Short(path), LoginName.IsMatch(file.Name), change => Change(path, change));
                    found.Add(one[0]);
                }
                else if (file.Length < 200 << 20 && (IsText(file.Name, isTalk) || DatabaseFiles.Contains(file.Extension))) texts.Add(path);
            }

            // files such as .newtool.json directly in the home folder
            foreach (var file in Disk.Files(Places.Home).Where(f => f.Name.StartsWith(".") && IsSettings(f.Name) && !Regex.IsMatch(f.Name, "history|histfile|lesshst|viminfo"))) look(file, false);

            Parallel.ForEach(starts, new ParallelOptions { MaxDegreeOfParallelism = 8 }, start =>
            {
                bool isTemp = start.StartsWith(Path.Combine(Places.Local, "Temp") + "\\", StringComparison.OrdinalIgnoreCase);
                var todo = new Stack<Folder>();
                todo.Push(new Folder { Path = start });
                while (todo.Count > 0)
                {
                    var next = todo.Pop();
                    if (Browsers.Owns(next.Path) || isKnown(next.Path)) continue;
                    bool isBrowser = File.Exists(Path.Combine(next.Path, "Preferences"));
                    if (File.Exists(Path.Combine(next.Path, @"Network\Cookies")) || File.Exists(Path.Combine(next.Path, "Cookies")) && Path.GetFileName(next.Path) != "Network")
                    {
                        var one = new List<Login>();
                        AddSession(one, known, isTemp ? "Temporary browsers" : Table.ToolOf(BelowStart(next.Path) + "\\x", out _), next.Path, isTemp);
                        foreach (var login in one) found.Add(login);
                    }
                    if (!isTemp && !(isBrowser && File.Exists(Path.Combine(next.Path, "History")))) foreach (var file in Disk.Files(next.Path)) look(file, next.IsTalk);
                    if (next.Level >= (next.IsTalk ? 12 : 5)) continue;
                    foreach (var sub in Disk.Folders(next.Path))
                    {
                        string path = Disk.Plain(sub.FullName);
                        bool isTalk = next.IsTalk || !isTemp && Talks.Contains(sub.Name), isShare = path.EndsWith(@"\.local\share", StringComparison.OrdinalIgnoreCase);
                        if ((!IsBoring(sub.Name) || isShare) && !IsPartOfWindows(path)) todo.Push(new Folder { Path = path, Level = next.Level + 1, IsTalk = isTalk });
                    }
                }
            });

            OtherFiles = texts.Select(path => new KeyValuePair<string, string>(Table.ToolOf(BelowStart(path), out bool isInTable), isInTable && DatabaseFiles.Contains(Path.GetExtension(path)) ? null : path)).Where(f => f.Value != null).ToList();
            all.AddRange(found.OrderBy(l => l.Tool, StringComparer.OrdinalIgnoreCase).ThenBy(l => l.Place));
        }
    }
}
