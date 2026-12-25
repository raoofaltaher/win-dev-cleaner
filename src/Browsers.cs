using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace WinDevCleaner
{
    /// <summary>
    /// Removes the caches of every browser. When asked, it also signs out by deleting cookies, sessions and site storage, and removes saved passwords.
    /// Bookmarks, history, open tabs, settings and extensions stay. Apps such as VS Code, Discord or Teams store their
    /// logins in a similar way, but they are not browsers and are never touched.
    /// </summary>
    static class Browsers
    {
        sealed class Browser
        {
            public string Name;
            public string[] Programs;
            public bool IsFirefox;
            public string Shared;               // the folder that all profiles have in common, null for Firefox
            public List<string> Profiles;

            /// <summary>An open browser keeps a file in its folder locked. This also works for browsers that are not in the list below.</summary>
            public bool IsOpen => IsFirefox
                ? Profiles.Any(p => Disk.IsLocked(Path.Combine(p, "parent.lock")))
                : Disk.IsLocked(Path.Combine(Shared, "lockfile"));
        }

        static readonly List<Browser> found = new List<Browser>();

        // Word in the folder name, name to show, programs to close. Other browsers are found too, but have to be closed by hand.
        static readonly string[][] Known =
        {
            new[] { "Brave", "Brave", "brave" }, new[] { "Chrome", "Chrome", "chrome" }, new[] { "Chromium", "Chromium", "chrome", "chromium" },
            new[] { "Edge", "Edge", "msedge" }, new[] { "Opera GX", "Opera GX", "opera" }, new[] { "Opera", "Opera", "opera" }, new[] { "Vivaldi", "Vivaldi", "vivaldi" },
            new[] { "Arc", "Arc", "arc" }, new[] { "Comet", "Comet", "comet" }, new[] { "Thorium", "Thorium", "thorium" }, new[] { "YandexBrowser", "Yandex Browser", "browser" },
            new[] { "Firefox", "Firefox", "firefox" }, new[] { "librewolf", "LibreWolf", "librewolf" }, new[] { "MullvadBrowser", "Mullvad Browser", "mullvadbrowser" },
            new[] { "zen", "Zen", "zen" }, new[] { "Waterfox", "Waterfox", "waterfox" }, new[] { "Floorp", "Floorp", "floorp" },
        };

        // The browser makes these again, and removing them signs nobody out. Some are in each profile, some in the folder above.
        // "Service Worker\ScriptCache" is not here on purpose: it contains the code of extensions.
        static readonly string[] ChromiumCaches =
        {
            "Cache", "Code Cache", "System Cache", "Shared Dictionary", "GPUCache", "DawnGraphiteCache", "DawnWebGPUCache",
            "GPUPersistentCache", "GraphiteDawnCache", "GrShaderCache", "ShaderCache", "component_crx_cache", "extensions_crx_cache",
        };
        static readonly string[] FirefoxCaches = { "cache2", "startupCache", "thumbnails" };

        // Chromium keeps the storage of extensions, such as password managers, in other folders. Those are left alone.
        static readonly string[] ChromiumSessions =
        {
            @"Network\Cookies", @"Network\Cookies-journal", "Cookies", "Cookies-journal", @"Network\Trust Tokens", @"Network\Trust Tokens-journal",
            @"Network\Device Bound Sessions", @"Network\Device Bound Sessions-journal", "Vpn Tokens", "Vpn Tokens-journal", "auth_account",
            "Local Storage", "Session Storage", @"Service Worker\CacheStorage", "File System", "WebStorage",
        };
        static readonly string[] ChromiumPasswords =
        {
            "Login Data", "Login Data-journal", "Login Data For Account", "Login Data For Account-journal", "Web Data", "Web Data-journal",
            "Account Web Data", "Account Web Data-journal",
        };
        static readonly string[] FirefoxSessions =
        {
            "cookies.sqlite", "cookies.sqlite-wal", "cookies.sqlite-shm", "webappsstore.sqlite", "webappsstore.sqlite-wal", "sessionstore.jsonlz4", "sessionstore-backups",
        };
        static readonly string[] FirefoxPasswords =
        {
            "logins.json", "logins-backup.json", "key4.db", "formhistory.sqlite", "formhistory.sqlite-wal", "autofill-profiles.json",
        };

        // The history stays, but some addresses in it contain a login token.
        static readonly string[] ChromiumAddresses = { "History", "Favicons", "Top Sites", "Shortcuts", "Network Action Predictor" };
        static readonly string[] FirefoxAddresses = { "places.sqlite", "favicons.sqlite" };

        public static List<string> Names => found.Select(b => b.Name).ToList();

        // ---------------------------------------------------------------- looking

        public static void Look()
        {
            // Chrome and its relatives: <LocalAppData>\...\User Data, with one folder per profile
            foreach (var a in Disk.Folders(Places.Local).Where(f => f.Name != "Temp" && f.Name != "Packages"))
            {
                LookForChromium(a);
                foreach (var b in Disk.Folders(a.FullName).Where(f => f.Name != "User Data"))
                {
                    LookForChromium(b);
                    foreach (var c in Disk.Folders(b.FullName).Where(f => f.Name != "User Data")) LookForChromium(c);
                }
            }
            foreach (var app in Disk.Folders(Path.Combine(Places.Local, "Packages")).Where(f => f.Name.StartsWith("TheBrowserCompany.Arc")))
                LookForChromium(new DirectoryInfo(Path.Combine(app.FullName, @"LocalCache\Local\Arc")));

            // Opera keeps its profile in <AppData>\Opera Software\<edition>
            foreach (var edition in Disk.Folders(Path.Combine(Places.Roaming, "Opera Software")))
            {
                if (!File.Exists(Path.Combine(edition.FullName, "Local State"))) continue;
                var profiles = new List<string> { edition.FullName };
                profiles.AddRange(Profiles(edition.FullName));
                profiles.AddRange(Disk.Folders(Path.Combine(edition.FullName, "_side_profiles")).Select(f => f.FullName));
                Add(edition.Name, profiles, edition.FullName);
            }

            // Firefox and its relatives: a profiles.ini that lists the profile folders
            foreach (var ini in Disk.FilesBelow(Places.Roaming, 2).Where(f => f.Name == "profiles.ini"))
            {
                var profiles = File.ReadAllLines(ini.FullName)
                    .Select(l => Regex.Match(l, "^Path=(.+)$")).Where(m => m.Success)
                    .Select(m => Path.Combine(ini.DirectoryName, m.Groups[1].Value.Trim().Replace('/', '\\')))
                    .Where(Directory.Exists).ToList();
                // Mail programs such as Thunderbird use the same layout, but they are not browsers.
                bool isMail = profiles.Any(p => Directory.Exists(Path.Combine(p, "Mail")) || Directory.Exists(Path.Combine(p, "ImapMail")));
                if (profiles.Count > 0 && !isMail && !ini.DirectoryName.EndsWith("Thunderbird")) Add(ini.Directory.Name, profiles, null);
            }
        }

        static void LookForChromium(DirectoryInfo folder)
        {
            string data = Path.Combine(folder.FullName, "User Data");
            if (!File.Exists(Path.Combine(data, "Local State"))) return;
            var profiles = Profiles(data).ToList();
            if (profiles.Count > 0) Add(folder.Name, profiles, data);
        }

        static IEnumerable<string> Profiles(string folder)
        {
            return Disk.Folders(folder).Where(f => f.Name == "Default" || f.Name.StartsWith("Profile ") || f.Name == "Guest Profile" || f.Name == "System Profile").Select(f => f.FullName);
        }

        static void Add(string folder, List<string> profiles, string shared)
        {
            var known = Known.FirstOrDefault(k => Regex.IsMatch(folder, @"\b" + k[0] + @"\b", RegexOptions.IgnoreCase));
            string edition = Regex.Match(folder, " (Beta|Dev|SxS|Nightly|Canary)$").Value;
            found.Add(new Browser
            {
                Name = known == null ? folder : known[1] + edition,
                Programs = known == null ? new string[0] : known.Skip(2).ToArray(),
                IsFirefox = shared == null,
                Shared = shared,
                Profiles = profiles,
            });
        }

        static string UnderLocal(string folder) =>
            folder.StartsWith(Places.Roaming + "\\", StringComparison.OrdinalIgnoreCase) ? Places.Local + folder.Substring(Places.Roaming.Length) : null;

        /// <summary>True for a folder that belongs to one of these browsers, so nobody else has to look into it.</summary>
        public static bool Owns(string folder)
        {
            var roots = found.SelectMany(b => b.IsFirefox ? b.Profiles.Select(Path.GetDirectoryName) : new[] { b.Shared }).Select(Disk.Plain).ToList();
            return roots.Concat(roots.Select(UnderLocal)).Any(r => r != null && (folder + "\\").StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The caches that exist. Some browsers, such as Opera and Firefox, keep the profile under Roaming but the cache in the same place under Local.</summary>
        static IEnumerable<string> Caches(Browser browser)
        {
            var folders = browser.Profiles.Concat(new[] { browser.Shared }).Where(f => f != null).Select(Disk.Plain).Distinct().ToList();
            var underLocal = folders.Select(UnderLocal).Where(f => f != null);
            return folders.Concat(underLocal).SelectMany(f => (browser.IsFirefox ? FirefoxCaches : ChromiumCaches).Select(name => Path.Combine(f, name))).Where(Directory.Exists);
        }

        public static void List()
        {
            foreach (var browser in found) Ui.Row(browser.Name, Ui.Size(Caches(browser).Sum(Disk.Size)) + (browser.IsOpen ? ", open now" : ""));
        }

        // ---------------------------------------------------------------- cleaning

        /// <summary>Always removes the caches. The rest only when the person agreed to it.</summary>
        public static void Clean(bool signOut, bool passwordsToo)
        {
            if (signOut) Close();
            foreach (var browser in found)
            {
                Ui.Busy(browser.Name);
                if (!signOut && browser.IsOpen)
                {
                    Ui.Row(browser.Name, "is open, maybe in the background, so its cache stays. Close it and run this again");
                    continue;
                }
                var tally = new Tally();
                foreach (string cache in Caches(browser).ToList()) Disk.Delete(cache, tally);
                if (signOut)
                {
                    // Before every update Chrome, Edge and Brave copy the whole profile to this folder, with the logins and passwords of that day.
                    if (browser.Shared != null) Disk.Delete(Path.Combine(browser.Shared, "Snapshots"), tally);
                    foreach (string profile in browser.Profiles)
                    {
                        if (browser.IsFirefox) CleanFirefox(profile, passwordsToo, tally);
                        else CleanChromium(profile, passwordsToo, tally);
                        foreach (string file in browser.IsFirefox ? FirefoxAddresses : ChromiumAddresses) CleanAddresses(Path.Combine(profile, file), tally);
                    }
                }
                Ui.Row(browser.Name, (signOut ? "signed out, " : "cache: ") + tally + (passwordsToo ? ", also saved passwords and autofill" : "")
                    + (tally.Skipped > 0 ? ". Close it and run this again" : ""));
            }
        }

        static void CleanChromium(string profile, bool passwordsToo, Tally tally)
        {
            foreach (string item in ChromiumSessions) Disk.Delete(Path.Combine(profile, item), tally);
            foreach (var site in Disk.Folders(Path.Combine(profile, "IndexedDB")).Where(f => !f.Name.StartsWith("chrome-extension_"))) Disk.Delete(site.FullName, tally);

            if (passwordsToo)
            {
                foreach (string item in ChromiumPasswords) Disk.Delete(Path.Combine(profile, item), tally);
                return;
            }
            // The browser's own account (for example Google in Chrome) would sign in to websites again by itself.
            string webData = Path.Combine(profile, "Web Data");
            if (!File.Exists(webData)) return;
            using (var db = Database.Open(webData))
            {
                bool done = db != null && (db.Number("SELECT count(*) FROM sqlite_master WHERE name = 'token_service'") == 0 || db.Run("PRAGMA secure_delete=ON; DELETE FROM token_service"));
                if (!done) tally.Skipped++;
            }
        }

        static void CleanFirefox(string profile, bool passwordsToo, Tally tally)
        {
            foreach (string item in FirefoxSessions) Disk.Delete(Path.Combine(profile, item), tally);
            foreach (var site in Disk.Folders(Path.Combine(profile, @"storage\default")).Where(f => !f.Name.StartsWith("moz-extension"))) Disk.Delete(site.FullName, tally);
            if (passwordsToo) foreach (string item in FirefoxPasswords) Disk.Delete(Path.Combine(profile, item), tally);
        }

        /// <summary>Cuts login tokens out of the web addresses in the history. The rest of the address and the history stay.</summary>
        static void CleanAddresses(string path, Tally tally)
        {
            if (!File.Exists(path)) return;
            using (var db = Database.Open(path))
            {
                if (db == null) { tally.Skipped++; return; }
                bool changed = false;
                foreach (string table in db.Texts("SELECT 0, name FROM sqlite_master WHERE type = 'table' AND sql NOT LIKE '%WITHOUT ROWID%' AND sql NOT LIKE '%VIRTUAL TABLE%'").Select(t => t.Value).ToList())
                    foreach (string column in db.Texts("SELECT 0, name FROM pragma_table_info('" + table + "') WHERE type LIKE '%CHAR%' OR type LIKE '%TEXT%'").Select(c => c.Value).ToList())
                        foreach (var row in db.Texts("SELECT rowid, \"" + column + "\" FROM \"" + table + "\" WHERE \"" + column + "\" LIKE '%://%'").ToList())
                        {
                            string clean = Keys.EmptyAddress(row.Value);
                            if (clean == row.Value) continue;
                            if (!changed) { changed = true; db.Run("PRAGMA secure_delete=ON"); }
                            if (!db.Run("UPDATE \"" + table + "\" SET \"" + column + "\" = '" + clean.Replace("'", "''") + "' WHERE rowid = " + row.Key))
                                db.Run("DELETE FROM \"" + table + "\" WHERE rowid = " + row.Key);       // the same address without the token exists already
                        }
                if (changed && !(db.Run("VACUUM") && db.Run("PRAGMA wal_checkpoint(TRUNCATE)"))) tally.Skipped++;
            }
        }

        /// <summary>Looks again after signing out and returns the browsers that still have a file with logins.</summary>
        public static List<string> Left(bool passwordsToo)
        {
            bool has(string profile, IEnumerable<string> items) => items.Any(i => File.Exists(Path.Combine(profile, i)) || Disk.FilesBelow(Path.Combine(profile, i)).Any());
            return found.Where(b => b.Shared != null && Directory.Exists(Path.Combine(b.Shared, "Snapshots")) || b.Profiles.Any(p =>
                has(p, b.IsFirefox ? FirefoxSessions : ChromiumSessions) || passwordsToo && has(p, b.IsFirefox ? FirefoxPasswords : ChromiumPasswords))).Select(b => b.Name).ToList();
        }

        static void Close()
        {
            if (Places.Testing) return;
            var programs = found.SelectMany(b => b.Programs).Distinct().ToList();
            List<Process> open() => programs.SelectMany(name => Process.GetProcessesByName(name)).ToList();

            var windows = open();
            if (windows.Count == 0) return;
            Ui.Line("    Closing open browsers...", ConsoleColor.DarkGray);
            foreach (var p in windows) Ignore(() => p.CloseMainWindow());
            for (int i = 0; i < 20 && open().Count > 0; i++) Thread.Sleep(250);
            foreach (var p in open()) Ignore(p.Kill);
            Thread.Sleep(1000);
        }

        static void Ignore(Action action)
        {
            try { action(); }
            catch (InvalidOperationException) { }                       // it closed by itself in the meantime
            catch (System.ComponentModel.Win32Exception) { }            // it belongs to another user
        }
    }
}
