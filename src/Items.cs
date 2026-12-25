using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace WinDevCleaner
{
    /// <summary>What a cleaning did, in a few words.</summary>
    struct Outcome
    {
        public string Text;
        public bool IsWarning;
        public IEnumerable<string> More;        // lines to show below, for example a list of files

        public static implicit operator Outcome(string text) => new Outcome { Text = text };
        public static Outcome Warning(string text) => new Outcome { Text = text, IsWarning = true };
    }

    /// <summary>One way to clean a line of the list, for example "cache only" or "everything". The left and right arrow keys go through them.</summary>
    sealed class Choice
    {
        public string Name, Text;

        /// <summary>What nobody can get back afterwards. Such a choice is red, and the cleaning only starts after typing DELETE.</summary>
        public string Lost;

        /// <summary>How much space this frees, when that is known.</summary>
        public long Bytes;

        public Func<Outcome> Clean;

        /// <summary>What this choice would remove right now. It is asked again after the cleaning, so the app does not have to trust itself.</summary>
        public Func<IEnumerable<string>> Rest;
    }

    /// <summary>One line of the list: one thing on this PC that can be cleaned.</summary>
    sealed class Item
    {
        public string Group, Name;

        /// <summary>A few words at the end of the line, and a longer text for the description. Slow counting can change them while the list is on the screen.</summary>
        public volatile string Found = "", Detail;

        /// <summary>What stays, whatever is chosen.</summary>
        public string Stays;

        /// <summary>Why this line can never be selected.</summary>
        public string Locked;

        public Choice[] Choices = new Choice[0];
        public int At;
        public volatile bool On, IsEmpty;

        /// <summary>Counts what takes long, while the list is already on the screen. It asks from time to time whether it should stop.</summary>
        public Action<Func<bool>> Later;

        /// <summary>Files that a program which is open now can hold. That program is closed before the cleaning.</summary>
        public Func<IEnumerable<string>> Files;

        /// <summary>The name of a program that is open and that people have to close themselves, or null.</summary>
        public Func<string> CloseFirst;

        public Choice Now => Choices[At];
        public bool CanSelect => Locked == null && !IsEmpty && Choices.Length > 0;
    }

    /// <summary>The headings of the list, in this order.</summary>
    static class Groups
    {
        public const string Browsers = "Browsers", Commands = "Command history", Prompts = "Prompts in AI tools", Sessions = "Saved AI sessions and logs",
            Tools = "Logins of command-line tools", Apps = "Logins of apps", Variables = "API keys in Windows variables", Others = "Other programs with keys",
            Files = "Files with keys", Space = "Free space", Locked = "Locked";

        public static readonly string[][] All =
        {
            new[] { Browsers, "Every browser is found by how its folders are built, not by its name. An open browser is closed before it is cleaned." },
            new[] { Commands, "What you typed in terminals. Keys often end up here by accident." },
            new[] { Prompts, "The prompts you typed. Sessions and chats are other lines." },
            new[] { Sessions, "Sessions, logs and old copies are never deleted. Only the keys inside can be covered." },
            new[] { Tools, "Every tool that has a login on this PC gets its own line, however it was installed, also inside Linux." },
            new[] { Apps, "Apps that keep you signed in on this PC. An open app is closed before it is cleaned." },
            new[] { Variables, "Every variable has its own line, because its value cannot be restored." },
            new[] { Others, "Not known by name, but found by the keys in their files. Every program gets its own line." },
            new[] { Files, "Your own files." },
            new[] { Space, "Programs download or build these files again when they need them." },
            new[] { Locked, "Shown so that you know they were found. They cannot be selected." },
        };
    }

    /// <summary>Looks for everything on this PC and makes the list. Nothing is changed here.</summary>
    static class Finder
    {
        public static List<Item> Look()
        {
            Linux.StartLooking();
            Ui.Try(Browsers.Look, problem => Ui.Row("Browsers", problem, ConsoleColor.Yellow));      // first, because the others leave the folders of browsers alone

            // Everything else looks at the same time. That takes a few seconds instead of half a minute.
            var parts = new List<KeyValuePair<string, Func<IEnumerable<Item>>>>();
            void add(string what, Func<IEnumerable<Item>> find) => parts.Add(new KeyValuePair<string, Func<IEnumerable<Item>>>(what, find));
            add("browsers", Browsers.Items);
            add("terminals", () => { Terminals.Look(); return Terminals.Items(); });
            add("prompts", Prompts.Items);
            add("sessions", Chats.Items);
            add("logins of tools and apps", Logins.Items);
            add(".env files", EnvFiles.Items);
            add("SSH keys", SshKeys.Items);
            foreach (var step in Step.All()) add(step.Name, () => { Ui.Try(step.Look, problem => step.Missing = problem); return step.Missing == null || step.IsHere ? new[] { step.Item() } : new Item[0]; });

            var problems = new ConcurrentQueue<string>();
            var looking = parts.Select(p => Task.Factory.StartNew(() =>
            {
                var own = new List<Item>();
                Ui.Try(() => own.AddRange(p.Value()), problem => problems.Enqueue(p.Key + ": " + problem));
                return own;
            }, TaskCreationOptions.LongRunning)).ToArray();
            for (int i = 0; !Task.WaitAll(looking, 1000); i++)
                Ui.Progress("Looking", "for " + string.Join(", ", parts.Where((p, n) => !looking[n].IsCompleted).Take(3).Select(p => p.Key)) + " ... " + (i + 1) + " s");
            foreach (string problem in problems) Ui.Row("", problem, ConsoleColor.Yellow);
            Ui.EndBusy();
            return Sort(looking.SelectMany(t => t.Result).ToList());
        }

        /// <summary>Keys in logs and other files. This takes longer, so the list is already on the screen. The new lines are added to it.</summary>
        public static List<Item> LookLonger(Func<bool> stop) => Chats.Others(Logins.OtherFiles, stop);

        public static List<Item> Sort(List<Item> items)
        {
            var order = Groups.All.Select(g => g[0]).ToList();
            items = items.OrderBy(i => order.IndexOf(i.Group)).ToList();
            foreach (var same in items.GroupBy(i => i.Group + "|" + i.Name.ToUpperInvariant()).Where(g => g.Count() > 1))
                foreach (var item in same.Select((i, n) => new { i, n }).Where(x => x.n > 0)) item.i.Name += " " + (item.n + 1);
            return items;
        }

        /// <summary>Does everything that otherwise happens while the list is on the screen, and returns the list with the new lines.</summary>
        public static List<Item> CountAll(List<Item> items)
        {
            Ui.Busy("Counting, this can take a minute");
            var longer = Task.Run(() => LookLonger(() => false));
            Parallel.ForEach(items.Where(i => i.Later != null), new ParallelOptions { MaxDegreeOfParallelism = 4 }, item => Ui.Try(() => item.Later(() => false), problem => item.Detail = problem));
            Ui.Try(() => items.AddRange(longer.Result));
            Ui.EndBusy();
            return items;
        }

        /// <summary>For --list: the whole list as text.</summary>
        public static void Show(List<Item> items)
        {
            items = Sort(CountAll(items));
            foreach (var group in items.GroupBy(i => i.Group))
            {
                Ui.Title(group.Key);
                foreach (var item in group)
                {
                    Ui.Row(item.Name, item.Locked ?? item.Detail ?? item.Found, item.Locked != null ? ConsoleColor.DarkGray : ConsoleColor.Gray);
                    var places = item.Choices.Length == 0 || group.Key == Groups.Space || group.Key == Groups.Browsers || group.Key == Groups.Commands ? new List<string>() : item.Choices.Last().Rest?.Invoke().Distinct().ToList() ?? new List<string>();
                    foreach (string place in places.Take(12)) Ui.Row("", place, ConsoleColor.DarkGray);
                    if (places.Count > 12) Ui.Row("", "and " + (places.Count - 12) + " more", ConsoleColor.DarkGray);
                }
            }
        }
    }
}
