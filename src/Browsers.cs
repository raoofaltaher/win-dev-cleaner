using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace WinDevCleaner
{
    /// <summary>
    /// Finds every browser by how its folders are built, not by its name, so it also finds browsers that did not exist when this was written.
    /// Removes the cache, the logins (cookies, sessions, site data) or the saved passwords. Bookmarks, history, open tabs, settings and extensions stay.
    /// Apps such as VS Code, Discord or Teams store their logins in a similar way, but they are not browsers and have lines of their own.
    /// </summary>
    static class Browsers
    {
        [Flags]
        enum Parts { Cache = 1, Logins = 2, Passwords = 4 }

        sealed class Browser
        {
            public string Name;
            public bool IsFirefox;
            public string Shared;               // the folder that all profiles have in common, null for Firefox
            public List<string> Profiles;

            /// <summary>An open browser holds these files.</summary>
            public IEnumerable<string> Locks => IsFirefox ? Profiles.Select(p => Path.Combine(p, "parent.lock")) : new[] { Path.Combine(Shared, "lockfile") };

            public bool IsOpen => Locks.Any(Disk.IsLocked);
        }

        static readonly List<Browser> found = new List<Browser>();

        // Word in the folder name, and the name to show. Every other browser gets the name of its folder.
        static readonly string[][] Known =
        {
            new[] { "Brave", "Brave" }, new[] { "Chrome", "Chrome" }, new[] { "Chromium", "Chromium" }, new[] { "Edge", "Edge" }, new[] { "Opera GX", "Opera GX" }, new[] { "Opera", "Opera" }, new[] { "Vivaldi", "Vivaldi" },
            new[] { "Arc", "Arc" }, new[] { "Comet", "Comet" }, new[] { "Thorium", "Thorium" }, new[] { "YandexBrowser", "Yandex Browser" }, new[] { "Firefox", "Firefox" }, new[] { "librewolf", "LibreWolf" },
            new[] { "MullvadBrowser", "Mullvad Browser" }, new[] { "zen", "Zen" }, new[] { "Waterfox", "Waterfox" }, new[] { "Floorp", "Floorp" },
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

        // ---------------------------------------------------------------- looking

        public static void Look()
        {
            found.Clear();
            // Browsers from the Microsoft Store have an AppData folder of their own: Packages\<name>\LocalCache\Local and \Roaming
            var packages = Disk.Folders(Path.Combine(Places.Local, "Packages")).Select(f => Path.Combine(f.FullName, "LocalCache")).Where(Directory.Exists).ToList();

            // Chrome and its relatives: <LocalAppData>\...\User Data, with one folder per profile
            foreach (string local in new[] { Places.Local }.Concat(packages.Select(p => Path.Combine(p, "Local"))))
                foreach (var a in Disk.Folders(local).Where(f => f.Name != "Temp" && f.Name != "Packages"))
                {
                    LookForChromium(a);
                    foreach (var b in Disk.Folders(a.FullName).Where(f => f.Name != "User Data"))
                    {
                        LookForChromium(b);
                        foreach (var c in Disk.Folders(b.FullName).Where(f => f.Name != "User Data")) LookForChromium(c);
                    }
                }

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
            foreach (var ini in new[] { Places.Roaming }.Concat(packages.Select(p => Path.Combine(p, "Roaming"))).SelectMany(r => Disk.FilesBelow(r, 2)).Where(f => f.Name == "profiles.ini"))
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
            found.Add(new Browser { Name = known == null ? folder : known[1] + edition, IsFirefox = shared == null, Shared = shared, Profiles = profiles });
        }

        static string UnderLocal(string folder) => folder.StartsWith(Places.Roaming + "\\", StringComparison.OrdinalIgnoreCase) ? Places.Local + folder.Substring(Places.Roaming.Length)
            : folder.Contains(@"\LocalCache\Roaming\") ? folder.Replace(@"\LocalCache\Roaming\", @"\LocalCache\Local\") : null;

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

        /// <summary>How many passwords are saved. An open browser does not always tell.</summary>
        static int Passwords(Browser browser)
        {
            int count = 0;
            foreach (string profile in browser.Profiles)
            {
                if (browser.IsFirefox) count += Regex.Matches(Logins.Read(Path.Combine(profile, "logins.json"), 50 << 20) ?? "", "\"encryptedPassword\"").Count;
                else foreach (string name in new[] { "Login Data", "Login Data For Account" })
                    if (File.Exists(Path.Combine(profile, name)))
                        using (var db = Database.Open(Path.Combine(profile, name), readOnly: true, wait: 100)) count += db?.Number("SELECT count(*) FROM logins WHERE blacklisted_by_user = 0") ?? 0;
            }
            return count;
        }

        // ---------------------------------------------------------------- the lines of the list

        public static List<Item> Items() => found.AsParallel().AsOrdered().Select(browser =>
        {
            const string lost = "Saved passwords cannot be restored, unless your browser account has a copy.";
            long cache = Caches(browser).Sum(c => Disk.Size(c));
            int passwords = Passwords(browser);
            bool hasLogins = Rest(browser, Parts.Logins).Any();
            Choice make(string name, string text, Parts parts, string loses = null) => new Choice { Name = name, Text = text, Lost = loses, Bytes = parts.HasFlag(Parts.Cache) ? cache : 0, Clean = () => Clean(browser, parts), Rest = () => Rest(browser, parts) };
            return new Item
            {
                Group = Groups.Browsers, Name = browser.Name, Found = Ui.Size(cache), Stays = "bookmarks, history, extensions", At = 1, Files = () => browser.Locks,
                Detail = Ui.Size(cache) + " of cache, " + (hasLogins ? "logins" : "no logins") + (passwords > 0 ? ", " + Ui.Count(passwords, "saved password") : "") + (browser.IsOpen ? ". It is open now" : ""),
                Choices = new[]
                {
                    make("cache only", "Removes saved web pages and pictures. You stay signed in everywhere.", Parts.Cache),
                    make("sign out", "Removes cookies, sessions, site data, old copies of the profile, and login tokens in the history. You log in to websites again. The cache and saved passwords stay.", Parts.Logins),
                    make("sign out + passwords", "The same, and also removes all saved passwords and autofill. The cache stays.", Parts.Logins | Parts.Passwords, lost),
                    make("everything", "All three together: the cache, all logins, and all saved passwords and autofill.", Parts.Cache | Parts.Logins | Parts.Passwords, lost),
                },
            };
        }).ToList();

        // ---------------------------------------------------------------- cleaning

        static Outcome Clean(Browser browser, Parts parts)
        {
            if (browser.IsOpen) return Outcome.Warning("is still open, maybe in the background, so nothing was changed. Close it and run this again");
            var tally = new Tally();
            if (parts.HasFlag(Parts.Cache)) foreach (string cache in Caches(browser).ToList()) Disk.Delete(cache, tally);
            // Before every update Chrome, Edge and Brave copy the whole profile to this folder, with the logins and passwords of that day.
            if (parts != Parts.Cache && browser.Shared != null) Disk.Delete(Path.Combine(browser.Shared, "Snapshots"), tally);
            foreach (string profile in browser.Profiles)
            {
                if (parts.HasFlag(Parts.Logins)) SignOut(browser, profile, parts, tally);
                if (parts.HasFlag(Parts.Passwords)) foreach (string item in browser.IsFirefox ? FirefoxPasswords : ChromiumPasswords) Disk.Delete(Path.Combine(profile, item), tally);
            }
            string text = (parts.HasFlag(Parts.Logins) ? "signed out, " : "") + (parts.HasFlag(Parts.Passwords) ? "passwords and autofill removed, " : "") + tally;
            return tally.Skipped > 0 ? Outcome.Warning(text + ". Close it and run this again") : text;
        }

        static void SignOut(Browser browser, string profile, Parts parts, Tally tally)
        {
            foreach (string item in browser.IsFirefox ? FirefoxSessions : ChromiumSessions) Disk.Delete(Path.Combine(profile, item), tally);
            string storage = browser.IsFirefox ? @"storage\default" : "IndexedDB", extension = browser.IsFirefox ? "moz-extension" : "chrome-extension_";
            foreach (var site in Disk.Folders(Path.Combine(profile, storage)).Where(f => !f.Name.StartsWith(extension))) Disk.Delete(site.FullName, tally);
            foreach (string file in browser.IsFirefox ? FirefoxAddresses : ChromiumAddresses) CleanAddresses(Path.Combine(profile, file), tally);

            // The browser's own account (for example Google in Chrome) would sign in to websites again by itself.
            string webData = Path.Combine(profile, "Web Data");
            if (browser.IsFirefox || parts.HasFlag(Parts.Passwords) || !File.Exists(webData)) return;
            using (var db = Database.Open(webData))
            {
                bool done = db != null && (db.Number("SELECT count(*) FROM sqlite_master WHERE name = 'token_service'") == 0 || db.Run("PRAGMA secure_delete=ON; DELETE FROM token_service"));
                if (!done) tally.Skipped++;
            }
        }

        /// <summary>Cuts login tokens out of the web addresses in the history. The rest of the address and the history stay.</summary>
        static void CleanAddresses(string path, Tally tally)
        {
            if (!File.Exists(path)) return;
            using (var db = Database.Open(path))
            {
                if (db == null) { tally.Skipped++; return; }
                bool changed = false;
                foreach (var column in db.TextColumns())
                    foreach (var row in db.Texts("SELECT rowid, " + column.Value + " FROM " + column.Key + " WHERE " + column.Value + " LIKE '%://%'"))
                    {
                        string clean = Keys.EmptyAddress(row.Value);
                        if (clean == row.Value) continue;
                        if (!changed) { changed = true; db.Run("PRAGMA secure_delete=ON"); }
                        if (!db.Run("UPDATE " + column.Key + " SET " + column.Value + " = '" + clean.Replace("'", "''") + "' WHERE rowid = " + row.Key))
                            db.Run("DELETE FROM " + column.Key + " WHERE rowid = " + row.Key);       // the same address without the token exists already
                    }
                if (changed && !(db.Run("VACUUM") && db.Run("PRAGMA wal_checkpoint(TRUNCATE)"))) tally.Skipped++;
            }
        }

        /// <summary>What is still there of the chosen parts.</summary>
        static IEnumerable<string> Rest(Browser browser, Parts parts)
        {
            var places = new List<string>();
            if (parts.HasFlag(Parts.Cache)) places.AddRange(Caches(browser));
            if (parts != Parts.Cache && browser.Shared != null) places.Add(Path.Combine(browser.Shared, "Snapshots"));
            foreach (string profile in browser.Profiles)
            {
                if (parts.HasFlag(Parts.Logins)) places.AddRange((browser.IsFirefox ? FirefoxSessions : ChromiumSessions).Select(i => Path.Combine(profile, i)));
                if (parts.HasFlag(Parts.Passwords)) places.AddRange((browser.IsFirefox ? FirefoxPasswords : ChromiumPasswords).Select(i => Path.Combine(profile, i)));
            }
            return places.Where(p => File.Exists(p) || Disk.FilesBelow(p).Any()).Select(Disk.Plain);
        }
    }
}
