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

            // ---- 1. Look. Whatever is not on this PC is reported and skipped. ----
            var caches = new Step[] { new Uv(), new Npm(), new Npx(), CacheFolders.NuGet(), CacheFolders.Pip(), new OldTemp() };
            var docker = new Docker();
            var bin = new RecycleBin();
            Ui.Title("Found on this PC");
            foreach (var step in caches.Concat(new Step[] { docker, bin }))
            {
                Ui.Busy(step.Name);
                Try(step.Look, problem => step.Missing = problem);
                if (step.Missing != null) Ui.Row(step.Name, step.Missing + ", will be skipped", ConsoleColor.DarkGray);
                else if (onlyLook) Try(() => Ui.Row(step.Name, step.Describe()), problem => Ui.Row(step.Name, problem));
                else Ui.Row(step.Name, "found");
            }
            var terminals = LookAt("Terminals", Terminals.Look, () => Terminals.Names);
            var tools = LookAt("AI tools", AiTools.Look, () => AiTools.Names);
            var browsers = LookAt("Browsers", Browsers.Look, () => Browsers.Names);

            if (onlyLook)
            {
                if (terminals.Count > 0) { Ui.Title("Saved in terminals"); Try(Terminals.List); }
                if (tools.Count > 0) { Ui.Title("Saved prompts"); Try(AiTools.List); }
                if (browsers.Count > 0) { Ui.Title("Browser caches"); Try(Browsers.List); }
                SpaceReport.Show();
                return;
            }

            // ---- 2. Ask everything first, so the rest can run on its own. ----
            Ui.Title("What should be cleaned?");
            bool anyCache = browsers.Count > 0 || caches.Any(c => c.Missing == null);
            bool doCaches = anyCache && Ui.Yes("Caches of programs and browsers, and old temp files? They are downloaded again when needed.", enterMeansYes: true);
            bool doDocker = docker.Missing == null && Ui.Yes("Docker? Removes stopped containers with the data inside them, unused images and build cache.\n  Running containers and volumes stay.");
            bool doBin = bin.Missing == null && Ui.Yes("Empty the Recycle Bin (" + bin.Describe() + ")? This cannot be undone.");
            bool doTerminals = terminals.Count > 0 && Ui.Yes("Saved command history of all terminals above? This cannot be undone.");

            string prompts = "N";
            if (tools.Count > 0)
            {
                Ui.Line("  " + string.Join(", ", tools) + " saved the prompts you typed. Sessions and chats are always kept.");
                prompts = Ui.Ask("Enter = remove prompts that look like they contain a key, ALL = remove every prompt, N = skip:") ?? "N";
                if (prompts != "" && !Ui.Is(prompts, "ALL")) prompts = "N";
            }

            bool doBrowsers = browsers.Count > 0 && Ui.Yes("Sign out of all browsers above? Closes them and deletes cookies, logins and site data.");
            bool doPasswords = doBrowsers && Ui.Ask("Type DELETE to also remove saved passwords and autofill for good, or press Enter to keep them:") == "DELETE";

            if (!doCaches && !doDocker && !doBin && !doTerminals && prompts == "N" && !doBrowsers)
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
            Ui.Title("Cleaning (big caches can take several minutes, please keep this window open)");
            if (doCaches || doBrowsers) Try(() => Browsers.Clean(signOut: doBrowsers, passwordsToo: doPasswords));
            foreach (var step in caches.Concat(new Step[] { docker, bin }).Where(s => s == docker ? doDocker : s == bin ? doBin : doCaches && s.Missing == null))
            {
                Ui.Busy(step.Name);
                Try(() => Ui.Row(step.Name, step.Clean()), problem => Ui.Row(step.Name, problem));
            }
            if (doTerminals) Try(Terminals.Clean);
            if (prompts != "N") Try(() => AiTools.Clean(everything: prompts != ""));

            long after = Disk.Free;
            Ui.Line();
            Ui.Line("  Done. Freed " + Ui.Size(Math.Max(0, after - before)) + ", " + drive + " now has " + Ui.Size(after) + " free.", ConsoleColor.Green);

            // ---- 4. Show what else takes space. ----
            SpaceReport.Show();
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
