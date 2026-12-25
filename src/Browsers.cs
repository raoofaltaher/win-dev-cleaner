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
    /// Signs out of every browser by deleting cookies, sessions and site storage. Saved passwords only when asked.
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
            public List<string> Profiles;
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

        // Chromium keeps the storage of extensions, such as password managers, in other folders. Those are left alone.
        static readonly string[] ChromiumSessions =
        {
            @"Network\Cookies", @"Network\Cookies-journal", "Cookies", "Cookies-journal", @"Network\Trust Tokens", @"Network\Trust Tokens-journal",
            "Local Storage", "Session Storage", @"Service Worker\CacheStorage", "File System", "WebStorage", "Cache", "Code Cache", "GPUCache",
        };
        static readonly string[] ChromiumPasswords =
        {
            "Login Data", "Login Data-journal", "Login Data For Account", "Login Data For Account-journal", "Web Data", "Web Data-journal",
        };
        static readonly string[] FirefoxSessions =
        {
            "cookies.sqlite", "cookies.sqlite-wal", "cookies.sqlite-shm", "webappsstore.sqlite", "webappsstore.sqlite-wal", "sessionstore.jsonlz4", "sessionstore-backups",
        };
        static readonly string[] FirefoxPasswords =
        {
            "logins.json", "logins-backup.json", "key4.db", "formhistory.sqlite", "formhistory.sqlite-wal", "autofill-profiles.json",
        };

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
                Add(edition.Name, profiles, false);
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
                if (profiles.Count > 0 && !isMail && !ini.DirectoryName.EndsWith("Thunderbird")) Add(ini.Directory.Name, profiles, true);
            }
        }

        static void LookForChromium(DirectoryInfo folder)
        {
            string data = Path.Combine(folder.FullName, "User Data");
            if (!File.Exists(Path.Combine(data, "Local State"))) return;
            var profiles = Profiles(data).ToList();
            if (profiles.Count > 0) Add(folder.Name, profiles, false);
        }

        static IEnumerable<string> Profiles(string folder)
        {
            return Disk.Folders(folder).Where(f => f.Name == "Default" || f.Name.StartsWith("Profile ")).Select(f => f.FullName);
        }

        static void Add(string folder, List<string> profiles, bool isFirefox)
        {
            var known = Known.FirstOrDefault(k => Regex.IsMatch(folder, @"\b" + k[0] + @"\b", RegexOptions.IgnoreCase));
            string edition = Regex.Match(folder, " (Beta|Dev|SxS|Nightly|Canary)$").Value;
            found.Add(new Browser
            {
                Name = known == null ? folder : known[1] + edition,
                Programs = known == null ? new string[0] : known.Skip(2).ToArray(),
                IsFirefox = isFirefox,
                Profiles = profiles,
            });
        }

        // ---------------------------------------------------------------- cleaning

        public static void Clean(bool passwordsToo)
        {
            Close();
            foreach (var browser in found)
            {
                Ui.Busy(browser.Name);
                var tally = new Tally();
                foreach (string profile in browser.Profiles)
                {
                    if (browser.IsFirefox) CleanFirefox(profile, passwordsToo, tally);
                    else CleanChromium(profile, passwordsToo, tally);
                }
                Ui.Row(browser.Name, "signed out" + (passwordsToo ? ", saved passwords and autofill removed" : "")
                    + (tally.Skipped > 0 ? ". " + Ui.Count(tally.Skipped, "file") + " in use: close it and run this again" : ""));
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

            // Firefox keeps its web cache in the same place under LocalAppData.
            profile = Disk.Plain(profile);
            if (profile.StartsWith(Places.Roaming, StringComparison.OrdinalIgnoreCase))
                Disk.Delete(Path.Combine(Places.Local + profile.Substring(Places.Roaming.Length), "cache2"), tally);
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
