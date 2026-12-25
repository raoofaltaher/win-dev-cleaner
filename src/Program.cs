using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace WinDevCleaner
{
    static class Program
    {
        static int Main(string[] args)
        {
            int code = Start(args);
            // Something can still be counting in the background. It changes nothing, and nobody waits for the result any more.
            TerminateProcess(GetCurrentProcess(), (uint)code);
            return code;
        }

        static int Start(string[] args)
        {
            string version = Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
            bool onlyLook = args.Length == 1 && args[0] == "--list";
            if (args.Length == 1 && args[0] == "--version") { Console.WriteLine(version); return 0; }
            if (args.Length > 0 && !onlyLook)
            {
                Console.WriteLine("Removes saved logins, tokens and API keys from this PC, and frees space.");
                Console.WriteLine();
                Console.WriteLine("Win-Dev-Cleaner            show a list of everything that was found, and clean what you select");
                Console.WriteLine("Win-Dev-Cleaner --list     only show what is found, change nothing");
                Console.WriteLine("Win-Dev-Cleaner --version  show the version");
                Console.WriteLine();
                Console.WriteLine("After a cleaning, a log is saved in " + Log.FilePath);
                Console.WriteLine("The icon \"Geology\" is designed by Magnific from Flaticon (www.flaticon.com).");
                return args.Length == 1 && args[0] == "--help" ? 0 : 2;
            }

            int code = 0;
            bool wait = true;
            try
            {
                if (!Console.IsOutputRedirected) Console.Title = "Win Dev Cleaner";
                wait = App(version, onlyLook);
            }
            catch (Exception e)
            {
                Screen.Close();
                Log.Add("  " + e);
                Log.Start();
                Ui.Line();
                Ui.Line("  Stopped because of an unexpected problem: " + e.Message, ConsoleColor.Red);
                if (Log.Saved) Ui.Line("  Log: " + Log.FilePath, ConsoleColor.DarkGray);
                code = 1;
            }

            // Keep the window open after a double-click. In a terminal that was already open there is no need to wait.
            if (wait && Ui.HasKeyboard && GetConsoleProcessList(new uint[2], 2) == 1) { Ui.Line(); Ui.Ask("Press Enter to close"); }
            return code;
        }

        /// <summary>Returns whether there is something to read before the window closes.</summary>
        static bool App(string version, bool onlyLook)
        {
            while (true)
            {
                Ui.Line();
                Ui.Line("  WIN DEV CLEANER " + version, ConsoleColor.Cyan);
                Ui.Line(onlyLook ? "  Only looking. Nothing will be changed." : "  Looking at this PC. Nothing is removed until you select it and start the cleaning.");
                var items = Finder.Look();
                if (onlyLook)
                {
                    Finder.Show(items);
                    SpaceReport.Show();
                    return true;
                }
                if (!items.Any(i => i.Locked == null))
                {
                    Ui.Line("  Nothing to clean was found on this PC.");
                    return true;
                }

                List<Item> chosen;
                do
                {
                    if (!Menu.Choose(items, version)) { Ui.Line("  Nothing was changed."); return false; }
                    chosen = items.Where(i => i.On).ToList();
                } while (!Confirm(chosen));

                Clean(chosen);
                if (!Ui.HasKeyboard || Ui.Ask("Press Enter to look again, or Esc to close:") == null) return false;
            }
        }

        // ---------------------------------------------------------------- before the cleaning

        /// <summary>Shows the selection once more. What cannot be restored needs a typed word.</summary>
        static bool Confirm(List<Item> chosen)
        {
            Ui.Title("Please check your selection. This will be cleaned:");
            foreach (var item in chosen) Ui.Row(item.Name, item.Now.Name, item.Now.Lost != null ? ConsoleColor.Red : ConsoleColor.Gray);

            Ui.Busy("Looking for open programs");
            var open = new List<string>();
            var first = new List<string>();
            Ui.Try(() => open = OpenPrograms(chosen).Select(Programs.NameOf).Distinct().ToList());
            Ui.Try(() => first = chosen.Where(i => i.CloseFirst != null).Select(i => i.CloseFirst()).Where(n => n != null)
                .Concat(Terminals.Open(chosen.Where(i => i.Group == Groups.Commands).Select(i => i.Name).ToList())).Distinct().ToList());
            Ui.EndBusy();
            if (open.Count + first.Count > 0) Ui.Line();
            if (open.Count > 0) Ui.Line("  These programs will be closed, so save your work first: " + string.Join(", ", open) + ".", ConsoleColor.Yellow);
            if (first.Count > 0) Ui.Line("  Please close these yourself now: " + string.Join(", ", first) + ". What is still open is skipped, or saves its commands again when it closes.", ConsoleColor.Yellow);

            Ui.Line();
            if (Ui.HasKeyboard && chosen.Count > Console.WindowHeight - 8) Ui.Line("  " + chosen.Count + " lines are selected. Scroll up to see all of them.");
            int lost = chosen.Count(i => i.Now.Lost != null);
            if (lost == 0) { string enter = Ui.Ask("Press Enter to start, or Esc to go back:"); return enter == "" || Ui.Is(enter, "DELETE"); }
            Ui.Line("  " + (lost == 1 ? "The red line" : "The " + lost + " red lines") + " cannot be restored afterwards.", ConsoleColor.Red);
            while (true)
            {
                string answer = Ui.Ask("Type DELETE and press Enter to start, or press Esc to go back:");
                if (string.IsNullOrEmpty(answer)) return false;
                if (Ui.Is(answer, "DELETE")) return true;
            }
        }

        /// <summary>The programs that hold a file of the selected lines. Windows is asked for many files at once, because every question takes a moment.</summary>
        static List<System.Diagnostics.Process> OpenPrograms(List<Item> chosen)
        {
            var files = chosen.Where(i => i.Files != null).SelectMany(i => i.Files()).SelectMany(f => System.IO.Directory.Exists(f) ? Disk.FilesBelow(f).Take(200).Select(x => x.FullName) : new[] { f })
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var open = new List<System.Diagnostics.Process>();
            for (int i = 0; i < files.Count; i += 400) open.AddRange(Programs.Using(files.Skip(i).Take(400)));
            return open.GroupBy(p => p.Id).Select(g => g.First()).ToList();
        }

        // ---------------------------------------------------------------- cleaning

        static void Clean(List<Item> chosen)
        {
            long before = Disk.Free;
            Log.Start();
            Ui.Title("Cleaning (this can take several minutes, please keep this window open)");
            Ui.Try(() =>
            {
                var open = OpenPrograms(chosen);
                if (open.Count > 0) Ui.Busy("Closing open programs");
                Programs.Close(open);
            });
            foreach (var item in chosen)
            {
                Ui.Busy(item.Name);
                Ui.Try(() =>
                {
                    var done = item.Now.Clean();
                    Ui.Row(item.Name, item.Now.Name + ": " + done.Text, done.IsWarning ? ConsoleColor.Yellow : ConsoleColor.Gray);
                    foreach (string line in done.More ?? new string[0]) Ui.Row("", line);
                }, problem => Ui.Row(item.Name, problem, ConsoleColor.Yellow));
            }
            WindowsLogins.TellEveryone();

            var secrets = chosen.Where(i => i.Group != Groups.Space).ToList();
            if (secrets.Count > 0) CheckAgain(secrets);

            long after = Disk.Free;
            string drive = Places.Drive.TrimEnd('\\');
            Ui.Line();
            Ui.Line("  Done. Freed " + Ui.Size(Math.Max(0, after - before)) + ", " + drive + " now has " + Ui.Size(after) + " free.", ConsoleColor.Green);
            if (secrets.Count > 0)
            {
                Ui.Title("Do you think that malware was on this PC?");
                Ui.Line("    Then this is not enough: whoever copied a login before can still use it. From another device, change your");
                Ui.Line("    passwords (e-mail first), sign out of all sessions, and replace your API keys. After that, clean this PC");
                Ui.Line("    with a virus scanner or reinstall Windows.");
            }
            if (chosen.Any(i => i.Group == Groups.Space)) SpaceReport.Show();
            if (!Log.Saved) return;
            Ui.Line();
            Ui.Line("  Log: " + Log.FilePath, ConsoleColor.DarkGray);
        }

        /// <summary>Does not trust the cleaning: looks for everything again and says what is still there.</summary>
        static void CheckAgain(List<Item> chosen)
        {
            Ui.Title("Checking again");
            var now = Finder.Look();
            // The lines for logs are not looked for again, because that takes long. They know themselves in which files they covered keys.
            now.AddRange(chosen.Where(i => i.Group == Groups.Sessions && !now.Any(n => n.Name == i.Name)));
            int left = 0;
            foreach (var item in chosen.Where(i => i.Now.Rest != null))
            {
                var same = now.FirstOrDefault(i => i.Group == item.Group && i.Name == item.Name);
                // A tool that had a login and API keys can have only one of them now, so its options can have other names.
                var choice = same?.Choices.FirstOrDefault(c => c.Name == item.Now.Name) ?? (item.At == item.Choices.Length - 1 ? same?.Choices.LastOrDefault(c => c.Rest != null) : null);
                var rest = new List<string>();
                Ui.Try(() => rest = choice?.Rest?.Invoke().Distinct().ToList() ?? rest, problem => Ui.Row(item.Name, "could not be checked again, " + problem, ConsoleColor.Yellow));
                if (rest.Count == 0) continue;
                left++;
                Ui.Row(item.Name, "still there: " + string.Join(", ", rest.Take(3).Select(r => Logins.Short(Disk.Plain(r)))) + (rest.Count > 3 ? " and " + (rest.Count - 3) + " more" : ""), ConsoleColor.Yellow);
            }
            if (left == 0) Ui.Line("    Nothing is left of what you selected.", ConsoleColor.Green);
        }

        [DllImport("kernel32.dll")] static extern uint GetConsoleProcessList(uint[] ids, uint size);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr process, uint code);
    }
}
