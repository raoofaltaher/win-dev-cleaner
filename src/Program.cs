using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace WinDevCleaner
{
    static class Program
    {
        static int Main(string[] args)
        {
            string version = Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
            bool onlyLook = args.Length == 1 && args[0] == "--list";
            if (args.Length == 1 && args[0] == "--version") { Console.WriteLine(version); return 0; }
            if (args.Length > 0 && !onlyLook)
            {
                Console.WriteLine("Removes saved logins, tokens and API keys from this PC, and frees space.");
                Console.WriteLine();
                Console.WriteLine("Win-Dev-Cleaner            look for things to clean, then ask before removing anything");
                Console.WriteLine("Win-Dev-Cleaner --list     only show what is found, change nothing");
                Console.WriteLine("Win-Dev-Cleaner --version  show the version");
                Console.WriteLine();
                Console.WriteLine("After a cleaning, a log is saved in " + Log.FilePath);
                Console.WriteLine("The icon \"Geology\" is designed by Magnific from Flaticon (www.flaticon.com).");
                return args.Length == 1 && args[0] == "--help" ? 0 : 2;
            }

            int code = 0;
            try
            {
                if (!Console.IsOutputRedirected) Console.Title = "Win Dev Cleaner";
                App(version, onlyLook);
            }
            catch (Exception e)
            {
                Log.Add("  " + e);
                Log.Start();
                Ui.Line();
                Ui.Line("  Stopped because of an unexpected problem: " + e.Message, ConsoleColor.Red);
                code = 1;
            }
            if (Log.Saved)
            {
                Ui.Line();
                Ui.Line("  Log: " + Log.FilePath, ConsoleColor.DarkGray);
            }

            // Keep the window open after a double-click. In a terminal that was already open there is no need to wait.
            if (!Console.IsInputRedirected && GetConsoleProcessList(new uint[2], 2) == 1) { Ui.Line(); Ui.Ask("Press Enter to close"); }
            return code;
        }

        static void App(string version, bool onlyLook)
        {
            string drive = Places.Drive.TrimEnd('\\');
            Ui.Line();
            Ui.Line("  WIN DEV CLEANER " + version, ConsoleColor.Cyan);
            Ui.Line(onlyLook ? "  Only looking. Nothing will be changed." : "  Nothing is removed until you answer the questions.");
            long before = Disk.Free;
            Ui.Line("  " + drive + " has " + Ui.Size(before) + " free.");

            string choice = "3";
            if (!onlyLook)
            {
                Ui.Title("What do you want to do?");
                Ui.Line("    1  Remove saved logins, tokens and API keys");
                Ui.Line("    2  Free space");
                Ui.Line("    3  Both");
                choice = Ui.Ask("Type 1, 2 or 3:");
            }
            bool logins = choice == "1" || choice == "3", space = choice == "2" || choice == "3";

            // ---- 1. Look. Whatever is not on this PC is reported and skipped. ----
            var caches = new Step[] { new Uv(), new Npm(), new Npx(), CacheFolders.NuGet(), CacheFolders.Pip(), new OldTemp() };
            var docker = new Docker();
            var bin = new RecycleBin();
            List<string> terminals = new List<string>(), prompts = new List<string>(), browsers = new List<string>();
            List<Login> saved = new List<Login>(), maybe = new List<Login>();
            if (logins || space) Ui.Title("Found on this PC");
            if (logins || space) browsers = LookAt("Browsers", Browsers.Look, () => Browsers.Names);
            if (logins)
            {
                terminals = LookAt("Terminals", Terminals.Look, () => Terminals.Names);
                prompts = LookAt("AI prompts", AiTools.Look, () => AiTools.Names);
                Ui.Busy("Tools and apps");
                Try(() => { var all = Logins.Find(); saved = all.Where(l => !l.Unknown).ToList(); maybe = all.Where(l => l.Unknown).ToList(); }, problem => Ui.Row("Tools and apps", problem, ConsoleColor.Yellow));
                if (onlyLook) ShowPlaces("Saved logins of tools and apps", saved);
                else if (saved.Count > 0) Ui.Names("Tools and apps", saved.Select(l => l.Tool).Distinct(StringComparer.OrdinalIgnoreCase));
                else Ui.Row("Tools and apps", "nothing found, will be skipped", ConsoleColor.DarkGray);
                var keys = saved.Where(l => l.Tool == "Windows variables").Select(l => l.Place).ToList();
                if (keys.Count > 0 && !onlyLook) Ui.Names("  variables", keys);
                if (Linux.Distros.Count > 0 && !onlyLook) Ui.Names("Linux", Linux.Distros);
                if (maybe.Count > 0) ShowPlaces("Maybe a login, in programs this app does not know", maybe);
            }
            if (space)
            {
                if (onlyLook) Ui.Title("Caches");
                foreach (var step in caches.Concat(new Step[] { docker, bin }))
                {
                    Ui.Busy(step.Name);
                    Try(step.Look, problem => step.Missing = problem);
                    if (step.Missing != null) Ui.Row(step.Name, step.Missing + ", will be skipped", ConsoleColor.DarkGray);
                    else if (onlyLook) Try(() => Ui.Row(step.Name, step.Describe()), problem => Ui.Row(step.Name, problem));
                    else Ui.Row(step.Name, "found");
                }
            }

            if (onlyLook)
            {
                if (browsers.Count > 0) { Ui.Title("Browser caches"); Try(Browsers.List); }
                if (terminals.Count > 0) { Ui.Title("Saved in terminals"); Try(Terminals.List); }
                if (prompts.Count > 0) { Ui.Title("Saved prompts"); Try(AiTools.List); }
                if (Linux.Distros.Count > 0) Try(() => { foreach (var d in Linux.FindLogins(remove: false)) { Ui.Title("Saved logins in " + d.Key + " (Linux)"); Ui.Names("", d.Value == null ? new List<string> { "did not answer" } : d.Value.Count == 0 ? new List<string> { "none" } : d.Value); } });
                if (Chats.Exist) { Ui.Title("Keys in saved AI sessions and in the file history of editors"); Try(() => Ui.Row("", Chats.Go(cover: false))); }
                Ui.Title("Never touched"); Ui.Names("", Logins.Kept());
                SpaceReport.Show();
                return;
            }

            // ---- 2. Ask everything first, so the rest can run on its own. ----
            bool doTerminals = false, doBrowsers = false, doPasswords = false, doLogins = false, doMaybe = false, doChats = false;
            string doPrompts = "N";
            if (logins)
            {
                Ui.Title("Which logins should be removed?");
                bool all = Ui.Yes("All of the above? You are then signed out everywhere on this PC. You need your passwords to log in again, and API keys\n  that you saved nowhere else have to be created again. y = all, n = choose one by one");
                doBrowsers = browsers.Count > 0 && (all || Ui.Yes("Sign out of all browsers? Closes them and deletes cookies, logins and site data."));
                doPasswords = doBrowsers && Ui.Ask("Type DELETE to also remove the passwords and autofill saved in browsers for good, or press Enter to keep them:") == "DELETE";
                doLogins = saved.Count + Linux.Distros.Count > 0 && (all || Ui.Yes("Sign out of all tools and apps, and remove their tokens and API keys?"));
                if (doLogins) saved = AskWhatStays(saved);
                doTerminals = terminals.Count > 0 && (all || Ui.Yes("Clear the command history of all terminals?"));
                if (all && prompts.Count > 0) doPrompts = "";
                else if (prompts.Count > 0)
                {
                    doPrompts = Ui.Ask("Prompts you typed in AI tools: Enter = remove those with a key, ALL = remove every prompt, N = skip:") ?? "N";
                    if (doPrompts != "" && !Ui.Is(doPrompts, "ALL")) doPrompts = "N";
                }
                doMaybe = maybe.Count > 0 && Ui.Yes("Also empty the " + Ui.Count(maybe.Count, "place") + " under \"Maybe a login\"? A program can need this to read its own data. If you are not sure, say no.");
                doChats = Chats.Exist && Ui.Yes("Also cover API keys inside saved AI sessions with ****? The sessions stay. This can take a few minutes.");
            }

            bool doCaches = false, doDocker = false, doBin = false;
            if (space)
            {
                Ui.Title("What should be cleaned to free space?");
                doCaches = (browsers.Count > 0 || caches.Any(c => c.Missing == null)) && Ui.Yes("Caches of programs and browsers, and old temp files? They are downloaded again when needed.", enterMeansYes: true);
                doDocker = docker.Missing == null && Ui.Yes("Docker? Removes stopped containers with the data inside them, unused images and build cache.\n  Running containers and volumes stay.");
                doBin = bin.Missing == null && Ui.Yes("Empty the Recycle Bin (" + bin.Describe() + ")? This cannot be undone.");
            }

            bool anyLogin = doTerminals || doBrowsers || doLogins || doMaybe || doChats || doPrompts != "N";
            if (!anyLogin && !doCaches && !doDocker && !doBin)
            {
                Ui.Line();
                Ui.Line("  Nothing was selected, so nothing was changed.");
                return;
            }
            if (doTerminals)
            {
                var open = new List<string>();
                Try(() => open = Terminals.Open());
                if (open.Count > 0)
                {
                    Ui.Line("  Still open: " + string.Join(", ", open) + ". Please close them first. Bash saves its commands when it closes.", ConsoleColor.Yellow);
                    Ui.Ask("Press Enter when they are closed, or to go on anyway.");
                }
            }

            // ---- 3. Clean. One step that fails never stops the others. ----
            Log.Start();
            Ui.Title("Cleaning (this can take several minutes, please keep this window open)");
            if (doBrowsers || doCaches) Try(() => Browsers.Clean(signOut: doBrowsers, passwordsToo: doPasswords));
            if (doLogins) Try(() => RemoveLogins(saved));
            if (doMaybe) Try(() => RemoveLogins(maybe));
            if (doLogins && Linux.Distros.Count > 0)
            {
                Ui.Busy("Linux");
                Try(() => { foreach (var d in Linux.FindLogins(remove: true, except: Stays)) Ui.Row(d.Key + " (Linux)", d.Value == null ? "did not answer, skipped" : d.Value.Count == 0 ? "no logins found" : "signed out: " + string.Join(", ", d.Value)); });
            }
            if (doTerminals) Try(Terminals.Clean);
            if (doPrompts != "N") Try(() => AiTools.Clean(everything: doPrompts != ""));
            if (doChats) Try(() => { Ui.Busy("AI sessions"); Ui.Row("AI sessions", Chats.Go(cover: true)); });
            foreach (var step in caches.Concat(new Step[] { docker, bin }).Where(s => s == docker ? doDocker : s == bin ? doBin : doCaches && s.Missing == null))
            {
                Ui.Busy(step.Name);
                Try(() => Ui.Row(step.Name, step.Clean()), problem => Ui.Row(step.Name, problem));
            }

            if (anyLogin) Try(() => CheckAgain(doBrowsers, doPasswords, doLogins, doMaybe, doTerminals, doPrompts != "N"));

            long after = Disk.Free;
            Ui.Line();
            Ui.Line("  Done. Freed " + Ui.Size(Math.Max(0, after - before)) + ", " + drive + " now has " + Ui.Size(after) + " free.", ConsoleColor.Green);

            // ---- 4. Show what else takes space. ----
            if (space) SpaceReport.Show();
        }

        /// <summary>Programs that stay signed in, here and inside Linux.</summary>
        static List<string> stays = new List<string>();

        static List<Login> AskWhatStays(List<Login> saved)
        {
            while (saved.Count > 0)
            {
                string answer = Ui.Ask("Should some stay signed in? Type their names with commas, for example: Git, Docker. Or press Enter for none:");
                stays = (answer ?? "").Split(',').Select(n => n.Trim()).Where(n => n != "").ToList();
                var wrong = stays.Where(n => !saved.Any(l => Ui.Is(l.Tool, n))).ToList();
                if (wrong.Count == 0) break;
                Ui.Line("  Not in the list above: " + string.Join(", ", wrong) + ". Please type the names again.", ConsoleColor.Yellow);
            }
            return saved.Where(l => !Stays(l.Tool)).ToList();
        }

        static bool Stays(string tool) => stays.Any(n => Ui.Is(n, tool));

        /// <summary>Every place on its own line, sorted by program.</summary>
        static void ShowPlaces(string title, List<Login> places)
        {
            Ui.Title(title);
            if (places.Count == 0) Ui.Line("    none", ConsoleColor.DarkGray);
            foreach (var tool in places.GroupBy(l => l.Tool, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                string name = tool.Key;
                // Many files in the same folder are one line
                foreach (var folder in tool.GroupBy(l => l.Place.Contains("\\") ? l.Place.Substring(0, l.Place.LastIndexOf('\\')) : ""))
                    foreach (string text in folder.Key != "" && folder.Count() > 3 ? new[] { folder.Key + " (" + folder.Count() + " places)" } : folder.GroupBy(l => l.Place).Select(p => p.Key + (p.Count() > 1 ? " (" + p.Count() + ")" : "")))
                    {
                        Ui.Row(name, text);
                        name = "";
                    }
            }
        }

        static void RemoveLogins(List<Login> places)
        {
            foreach (var tool in places.GroupBy(l => l.Tool, StringComparer.OrdinalIgnoreCase))
            {
                Ui.Busy(tool.Key);
                var problems = new List<string>();
                foreach (var login in tool)
                {
                    try { string problem = login.Remove(); if (problem != null) problems.Add(problem); }
                    catch (Exception e) { Log.Add("    " + e); problems.Add(login.Place + ": " + e.Message.Split('\r', '\n')[0]); }
                }
                if (tool.Key == "Windows variables") WindowsLogins.VariablesChanged();
                int good = tool.Count() - problems.Count;
                Ui.Row(tool.Key, (good > 0 ? "removed" + (good > 1 ? " from " + good + " places" : "") : "") + (good > 0 && problems.Count > 0 ? ", but it " : "") + string.Join(", ", problems.Distinct()),
                    problems.Count > 0 ? ConsoleColor.Yellow : ConsoleColor.Gray);
            }
        }

        /// <summary>Does not trust the cleaning: looks for everything again and says what is still there.</summary>
        static void CheckAgain(bool browsers, bool passwords, bool logins, bool maybe, bool terminals, bool prompts)
        {
            Ui.Title("Checking again");
            Ui.Busy("Checking");
            var left = new List<KeyValuePair<string, string>>();
            void add(string name, string what) => left.Add(new KeyValuePair<string, string>(name, what));
            if (browsers) foreach (string b in Browsers.Left(passwords)) add(b, "still has logins. Close it and run this again");
            if (logins || maybe) foreach (var l in Logins.Find().Where(l => l.Unknown ? maybe : logins && !Stays(l.Tool))) add(l.Tool, "still there: " + l.Place);
            if (logins) foreach (var d in Linux.FindLogins(remove: false, except: Stays)) foreach (string l in d.Value ?? new List<string> { "did not answer" }) add(d.Key + " (Linux)", d.Value == null ? l : "still there: " + l);
            if (terminals) foreach (string t in Terminals.Left()) add(t, "still has a command history");
            if (prompts) foreach (string t in AiTools.Left()) add(t, "still has a prompt with a key");

            if (left.Count == 0) Ui.Line("    Nothing is left in the places above.", ConsoleColor.Green);
            foreach (var l in left) Ui.Row(l.Key, l.Value, ConsoleColor.Yellow);

            var kept = Logins.Kept();
            if (kept.Count > 0)
            {
                Ui.Title("Never touched, because it would be lost for good or belongs to Windows");
                Ui.Names("", kept);
                Ui.Line("    Sign out inside these programs if you need to. Keys in your own projects, such as .env files, also stay.");
            }
            Ui.Title("Do you think that malware was on this PC?");
            Ui.Line("    Then this is not enough: whoever copied a login before can still use it. From another device, change your");
            Ui.Line("    passwords (e-mail first), sign out of all sessions, and replace your API keys. After that, clean this PC");
            Ui.Line("    with a virus scanner or reinstall Windows.");
        }
        static List<string> LookAt(string name, Action look, Func<List<string>> names)
        {
            string problem = null;
            Ui.Busy(name);
            Try(look, p => problem = p);
            var all = names();
            if (all.Count > 0) Ui.Row(name, string.Join(", ", all));
            else Ui.Row(name, (problem ?? "nothing found") + ", will be skipped", ConsoleColor.DarkGray);
            return all;
        }

        /// <summary>Runs one step. A problem in it is shown in one line and never stops the app.</summary>
        static void Try(Action action, Action<string> onProblem = null)
        {
            try { action(); }
            catch (Exception e)
            {
                Log.Add("    " + e);
                string problem = "problem: " + (e.InnerException ?? e).Message.Split('\r', '\n')[0];
                if (onProblem != null) onProblem(problem); else Ui.Row("", problem, ConsoleColor.Yellow);
            }
        }

        [DllImport("kernel32.dll")]
        static extern uint GetConsoleProcessList(uint[] ids, uint size);
    }
}
