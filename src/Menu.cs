using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace WinDevCleaner
{
    /// <summary>The list on the screen. Keys change what is selected; nothing is cleaned here.</summary>
    static class Menu
    {
        /// <summary>A heading, or one line below it.</summary>
        sealed class Row
        {
            public string Heading, About;
            public int Number;
            public List<Item> Items;            // the line itself, or all lines below the heading
            public Item Item => Heading == null ? Items[0] : null;
        }

        const string Normal = "39", Dim = "38;2;140;140;140", Bright = "97", Cyan = "96", Green = "92", Yellow = "93", Red = "38;2;255;107;120", Marked = "48;2;29;57;80";

        static List<Row> rows;
        static int now, top;
        static string note;

        /// <summary>Lets people choose. False when they close the list instead.</summary>
        public static bool Choose(List<Item> items, string version)
        {
            if (!Ui.HasKeyboard || !Screen.Open()) return ChooseWithText(items);

            top = 0; note = null;
            MakeRows(items);
            now = Math.Min(1, rows.Count - 1);

            // Everything slow happens in the background. New lines are added when they are found. Coming back to the same list does not start over.
            bool stop = false;
            int changes = 0, seen = 0;
            List<Item> more = null;
            if (!ReferenceEquals(list, items)) { list = items; searching = true; }
            if (searching) Task.Run(() =>
            {
                var found = new List<Item>();
                Ui.Try(() => found = Finder.LookLonger(() => Volatile.Read(ref stop)), problem => { });
                if (!Volatile.Read(ref stop)) Volatile.Write(ref more, found);
                Interlocked.Increment(ref changes);
            });
            var slow = items.Where(i => i.Later != null).ToList();
            Task.Run(() => Parallel.ForEach(slow, new ParallelOptions { MaxDegreeOfParallelism = 4 }, item =>
            {
                if (Volatile.Read(ref stop)) return;
                Ui.Try(() => item.Later(() => Volatile.Read(ref stop)), problem => { item.Found = ""; item.Detail = problem; });
                if (item.IsEmpty) item.On = false;
                if (!Volatile.Read(ref stop)) item.Later = null;
                Interlocked.Increment(ref changes);
            }));

            try
            {
                Draw(items, version);
                while (true)
                {
                    while (!Console.KeyAvailable)
                    {
                        Thread.Sleep(40);
                        if (!Screen.Resized() && seen == Volatile.Read(ref changes)) continue;
                        seen = Volatile.Read(ref changes);
                        var found = Volatile.Read(ref more);
                        if (found != null && searching)
                        {
                            searching = false;
                            var current = rows[now];
                            items.AddRange(found);
                            var sorted = Finder.Sort(items);
                            items.Clear(); items.AddRange(sorted);
                            MakeRows(items);
                            now = Math.Max(0, rows.FindIndex(r => current.Heading != null ? r.Heading == current.Heading : r.Item == current.Item));
                        }
                        Draw(items, version);
                    }
                    while (Console.KeyAvailable)
                    {
                        var key = Console.ReadKey(true);
                        note = null;
                        switch (key.Key)
                        {
                            case ConsoleKey.UpArrow: now--; break;
                            case ConsoleKey.DownArrow: now++; break;
                            case ConsoleKey.PageUp: now -= 10; break;
                            case ConsoleKey.PageDown: now += 10; break;
                            case ConsoleKey.Home: now = 0; break;
                            case ConsoleKey.End: now = rows.Count - 1; break;
                            case ConsoleKey.LeftArrow: Turn(rows[now].Items, -1); break;
                            case ConsoleKey.RightArrow: Turn(rows[now].Items, 1); break;
                            case ConsoleKey.Spacebar: Toggle(rows[now].Items); break;
                            case ConsoleKey.Escape: return false;
                            case ConsoleKey.Enter:
                                if (items.Any(i => i.On)) return true;
                                note = "Select at least one line with Space first.";
                                break;
                            default:
                                if (key.KeyChar == '1') Preset(items, "logins");
                                else if (key.KeyChar == '2') Preset(items, "space");
                                else if (key.KeyChar == 'n' || key.KeyChar == 'N') Preset(items, "none");
                                else if (key.KeyChar == '\u0003') return false;       // Ctrl+C
                                break;
                        }
                        now = Math.Max(0, Math.Min(rows.Count - 1, now));
                    }
                    Draw(items, version);
                }
            }
            finally
            {
                Volatile.Write(ref stop, true);
                Screen.Close();
            }
        }

        static List<Item> list;         // the list that was on the screen last
        static bool searching;

        static void MakeRows(List<Item> items)
        {
            rows = new List<Row>();
            int number = 0;
            foreach (var group in Groups.All)
            {
                var own = items.Where(i => i.Group == group[0]).ToList();
                if (own.Count == 0) continue;
                rows.Add(new Row { Heading = group[0], About = group[1], Items = own });
                rows.AddRange(own.Select(i => new Row { Items = new List<Item> { i }, Number = ++number }));
            }
        }

        // ---------------------------------------------------------------- what the keys do

        static void Toggle(List<Item> items)
        {
            var own = items.Where(i => i.CanSelect).ToList();
            if (own.Count == 0) note = items.All(i => i.IsEmpty) ? "There is nothing to clean here." : "This is locked and cannot be selected.";
            bool on = !own.All(i => i.On);
            foreach (var item in own) item.On = on;
        }

        /// <summary>On a heading, this changes all lines below it to the same option.</summary>
        static void Turn(List<Item> items, int by)
        {
            var own = items.Where(i => i.CanSelect && i.Choices.Length > 1).ToList();
            if (own.Count == 0) return;
            int next = (own[0].At + by + own[0].Choices.Length) % own[0].Choices.Length;
            foreach (var item in own.Where(i => next < i.Choices.Length)) item.At = next;
        }

        static void Preset(List<Item> items, string what)
        {
            foreach (var item in items.Where(i => i.CanSelect))
            {
                bool isSpace = item.Group == Groups.Space, isBrowser = item.Group == Groups.Browsers;
                if (what == "none") item.On = false;
                else if (what == "everything") { item.On = true; item.At = item.Choices.Length - 1; }
                else if (what == "space" && isBrowser && !item.On) { item.On = true; item.At = 0; }        // its cache
                else if (isSpace == (what == "space"))
                {
                    item.On = true;
                    if (isBrowser && item.At == 0) item.At = 1;
                }
            }
        }

        // ---------------------------------------------------------------- drawing

        static string Paint(string color, string text) => "\x1b[" + color + "m" + text;

        static string Box(Row row)
        {
            var own = row.Items.Where(i => i.CanSelect).ToList();
            int on = own.Count(i => i.On);
            return own.Count == 0 ? (row.Heading == null ? " - " : "   ") : on == own.Count ? "[*]" : on > 0 ? "[~]" : "[ ]";
        }

        static string Line(Row row, bool isNow, int width)
        {
            int nameWidth = width < 70 ? 20 : 25, foundWidth = width < 70 ? 10 : 13;
            string mark = isNow ? "\x1b[" + Marked + "m" : "", end = "\x1b[0m";
            if (row.Heading != null) return mark + Paint(Cyan, "      " + Box(row) + " " + Screen.Fit(row.Heading, width - 10)) + end;

            var item = row.Item;
            string main = isNow ? Bright : item.On ? Normal : Dim;
            bool canTurn = item.CanSelect && item.Choices.Length > 1;
            string option = item.Locked != null ? "never removed" : item.IsEmpty || item.Choices.Length == 0 ? "" : item.Now.Name;
            string optionColor = item.On && item.Now.Lost != null ? Red : main, arrow = isNow || item.On ? Yellow : Dim;
            int rest = Math.Max(4, width - 10 - nameWidth - foundWidth - 1 - 4);
            return mark + Paint(main, row.Number.ToString().PadLeft(5) + " ") + Paint(item.On ? Green : main, Box(row)) + Paint(main, " " + Screen.Fit(item.Name, nameWidth))
                + Paint(arrow, canTurn ? "\u2039 " : "  ") + Paint(optionColor, canTurn ? option.Length > rest ? Screen.Fit(option, rest) : option : Screen.Fit(option, rest)) + Paint(arrow, canTurn ? " \u203A" : "  ")
                + new string(' ', canTurn && option.Length < rest ? rest - option.Length : 0) + Paint(main, Screen.Fit(item.Found, foundWidth, right: true) + " ") + end;
        }

        /// <summary>The description of the current line: what every option does, what stays, and what would be lost.</summary>
        static List<string> About(Row row, int width, int height)
        {
            var lines = new List<string>();
            void add(string color, string text, int indent = 0) { foreach (string part in Screen.Wrap(text, width - indent)) lines.Add(Paint(color, new string(' ', indent) + Screen.Fit(part, width - indent))); }
            var item = row.Item;
            add(Bright, row.Heading ?? item.Name);
            if (item == null)
            {
                add(Normal, row.About);
                lines.Add("");
                if (row.Items.Any(i => i.CanSelect)) add(Dim, "Space selects or clears all lines of this group. \u2190 \u2192 change the option of all of them.");
                return lines;
            }
            if (item.Locked != null)
            {
                add(Red, item.Locked);
                lines.Add("");
                add(Dim, "Sign out inside the program itself if you need to.");
                return lines;
            }
            if (!string.IsNullOrEmpty(item.Detail ?? item.Found)) add(Dim, "Found: " + (item.Detail ?? item.Found));

            int start = lines.Count;
            foreach (bool full in new[] { true, false })        // when it does not fit, only the current option is explained
            {
                lines.RemoveRange(start, lines.Count - start);
                for (int i = 0; i < item.Choices.Length; i++)
                {
                    var choice = item.Choices[i];
                    bool isNow = i == item.At;
                    if (full || isNow || i == item.At + 1) lines.Add("");
                    lines.Add(Paint(isNow ? Bright : Dim, isNow ? "\u25CF " : "\u25CB ") + Paint(isNow ? Yellow : Dim, Screen.Fit(choice.Name, width - 2)));
                    if (!full && !isNow) continue;
                    add(isNow ? Normal : Dim, choice.Text, 2);
                    if (isNow && choice.Lost != null) add(Red, choice.Lost, 2);
                }
                if (item.Stays != null) { lines.Add(""); add(Dim, "Always stays: " + item.Stays); }
                if (lines.Count <= height) break;
            }
            return lines;
        }

        static void Draw(List<Item> items, string version)
        {
            int width = Screen.Width, height = Screen.Height;
            bool isWide = width >= 100;
            int aboutWidth = isWide ? 40 : width - 2, below = isWide ? 0 : Math.Min(11, (height - 6) / 2);
            int listWidth = isWide ? width - aboutWidth - 3 : width, listHeight = Math.Max(3, height - 5 - (below > 0 ? below + 1 : 0));

            // one empty row before every heading
            var visible = new List<int>();
            for (int i = 0; i < rows.Count; i++) { if (rows[i].Heading != null && i > 0) visible.Add(-1); visible.Add(i); }
            int position = visible.IndexOf(now);
            top = Math.Max(0, Math.Min(Math.Max(0, visible.Count - listHeight), position < top + 1 ? (position <= 1 ? 0 : position - 1) : position >= top + listHeight ? position - listHeight + 1 : top));

            var page = new List<string>();
            string bar = Paint(Dim, new string('\u2500', width)), empty = new string(' ', listWidth);
            string title = " WIN DEV CLEANER " + version;
            page.Add(Paint(Cyan, title) + Paint(Normal, Screen.Fit(width < 70 ? "  What should be cleaned?" : "  Found on this PC. What should be cleaned?", isWide ? 43 : width - title.Length)) + Paint(Dim, searching && isWide ? "  Still searching in logs" : ""));
            page.Add(bar);
            var about = About(rows[now], aboutWidth, isWide ? listHeight : below);
            for (int i = 0; i < listHeight; i++)
            {
                int row = top + i < visible.Count ? visible[top + i] : -1;
                string left = row < 0 ? empty : Line(rows[row], row == now, listWidth);
                page.Add(isWide ? left + Paint(Dim, "\u2502 ") + (i < about.Count ? about[i] : "") : left);
            }
            page.Add(bar);
            if (!isWide) { for (int i = 0; i < below; i++) page.Add(" " + (i < about.Count ? about[i] : "")); page.Add(bar); }

            var chosen = items.Where(i => i.On).ToList();
            long bytes = chosen.Sum(i => i.Now.Bytes);
            int lost = chosen.Count(i => i.Now.Lost != null);
            page.Add(note != null ? Paint(Red, " " + note) : chosen.Count == 0 ? Paint(Normal, " Nothing selected yet") : Paint(Bright, " Selected: " + chosen.Count + (width < 80 ? "" : " of " + items.Count(i => i.CanSelect))
                + (bytes > 0 ? (width < 80 ? "   " : "   Frees about ") + Ui.Size(bytes) : "")) + (lost > 0 ? Paint(Red, "   " + lost + " cannot be restored") : ""));
            var keys = new List<string[]> { new[] { "\u2191 \u2193", "move" }, new[] { "Space", "select" }, new[] { "\u2190 \u2192", "option" }, new[] { "1", isWide ? "all logins and keys" : "logins" }, new[] { "2", isWide ? "all free space" : "space" },
                new[] { "N", "none" }, new[] { "Enter", "start" }, new[] { "Esc", "close" } };
            foreach (string key in new[] { "N", "2", "1" })        // a small window has no room for all of them
                if (keys.Sum(k => k[0].Length + k[1].Length + 3) > width) keys.RemoveAll(k => k[0] == key);
            page.Add(string.Concat(keys.Select(k => Paint(Normal, " " + k[0] + " ") + Paint(Dim, k[1] + " "))));
            Screen.Draw(page);
        }

        // ---------------------------------------------------------------- without a keyboard or a modern terminal

        /// <summary>The same list with typed answers. Also used by the tests.</summary>
        static bool ChooseWithText(List<Item> items)
        {
            if (!ReferenceEquals(list, items))
            {
                list = items;
                var all = Finder.Sort(Finder.CountAll(items));
                items.Clear(); items.AddRange(all);
            }
            int number = 0;
            foreach (var group in items.GroupBy(i => i.Group))
            {
                Ui.Title(group.Key);
                foreach (var item in group)
                    Ui.Row(++number + "  " + item.Name, (item.Locked != null ? "never removed" : string.Join(" / ", item.Choices.Select(c => c.Name))) + (item.Found != "" ? "   (" + item.Found + ")" : ""),
                        item.Locked != null ? ConsoleColor.DarkGray : ConsoleColor.Gray);
            }
            Ui.Line();
            Ui.Line("  Type what should be cleaned, one on each line: a number or a name, and an option after \"=\" if you like.");
            Ui.Line("  For example:  3   or   Chrome = everything   or   Browsers = cache only");
            Ui.Line("  logins = all logins and keys, space = all free space, everything = all lines at their last option, none = nothing.");
            Ui.Line("  An empty line starts, \"quit\" closes.");
            while (true)
            {
                Console.Write("  > ");
                string answer = Console.ReadLine()?.Trim();
                if (answer == null || Ui.Is(answer, "quit")) { Console.WriteLine(); return false; }
                if (answer == "" && items.Any(i => i.On)) return true;
                if (answer == "" ) { Ui.Line("  Nothing is selected yet.", ConsoleColor.Yellow); continue; }
                string preset = new[] { "logins", "space", "none", "everything" }.FirstOrDefault(p => Ui.Is(p, answer));
                if (preset != null) { Preset(items, preset); Ui.Line("  Selected: " + items.Count(i => i.On)); continue; }

                int at = answer.LastIndexOf('=');
                string name = (at < 0 ? answer : answer.Substring(0, at)).Trim(), option = at < 0 ? null : answer.Substring(at + 1).Trim();
                // The same name can be in two groups, for example Docker. Then "Free space > Docker" says which one.
                var chosen = int.TryParse(name, out int n) ? items.Skip(n - 1).Take(n > 0 ? 1 : 0).ToList() : items.Where(i => Ui.Is(i.Name, name) || Ui.Is(i.Group, name) || Ui.Is(i.Group + " > " + i.Name, name)).ToList();
                bool good = chosen.Count > 0;
                foreach (var item in chosen.Where(i => i.CanSelect))
                {
                    int choice = option == null ? item.At : Ui.Is(option, "last") ? item.Choices.Length - 1 : int.TryParse(option, out int o) ? o - 1 : Array.FindIndex(item.Choices, c => Ui.Is(c.Name, option));
                    if (choice < 0 || choice >= item.Choices.Length) { good = false; continue; }
                    item.At = choice; item.On = true;
                    Ui.Line("  Selected: " + item.Group + " > " + item.Name + " = " + item.Now.Name);
                }
                if (chosen.Count > 0 && !chosen.Any(i => i.CanSelect)) Ui.Line("  This is locked and cannot be selected.", ConsoleColor.Yellow);
                else if (!good) Ui.Line("  Not in the list. Please type it as shown above.", ConsoleColor.Yellow);       // without the answer, because it could be a password
            }
        }
    }

    /// <summary>Draws whole pages in the terminal and puts back afterwards what was there before. Only rows that changed are written.</summary>
    static class Screen
    {
        static IntPtr output;
        static uint oldMode;
        static string[] shown = new string[0];
        static bool isOpen;

        public static int Width { get; private set; }
        public static int Height { get; private set; }

        /// <summary>False in a terminal that is too old or too small.</summary>
        public static bool Open()
        {
            const int StandardOutput = -11;
            const uint Processed = 1, Sequences = 4;
            output = GetStdHandle(StandardOutput);
            if (!GetConsoleMode(output, out oldMode) || !SetConsoleMode(output, oldMode | Processed | Sequences)) return false;
            Resized();
            shown = new string[Height];         // the page is new, so every row has to be drawn
            if (Width < 60 || Height < 15) { SetConsoleMode(output, oldMode); return false; }
            Write("\x1b[?1049h\x1b[?25l\x1b[2J");       // a second page that leaves the text of the terminal alone, and no cursor
            Console.TreatControlCAsInput = true;
            isOpen = true;
            return true;
        }

        public static void Close()
        {
            if (!isOpen) return;
            isOpen = false;
            Write("\x1b[0m\x1b[?25h\x1b[?1049l");
            SetConsoleMode(output, oldMode);
            Console.TreatControlCAsInput = false;
        }

        public static bool Resized()
        {
            int width, height;
            try { width = Console.WindowWidth; height = Console.WindowHeight; }
            catch (System.IO.IOException) { return false; }
            if (width == Width && height == Height && shown.Length == height) return false;
            Width = width; Height = height; shown = new string[height];
            if (isOpen) Write("\x1b[0m\x1b[2J");
            return true;
        }

        public static void Draw(List<string> page)
        {
            var text = new StringBuilder();
            for (int i = 0; i < Height && i < shown.Length; i++)
            {
                string row = i < page.Count ? page[i] : "";
                if (row == shown[i]) continue;
                shown[i] = row;
                text.Append("\x1b[").Append(i + 1).Append(";1H\x1b[0m").Append(row).Append("\x1b[0m\x1b[K");
            }
            if (text.Length > 0) Write(text.ToString());
        }

        static void Write(string text) => WriteConsoleW(output, text, text.Length, out _, IntPtr.Zero);

        // ---------------------------------------------------------------- text of an exact width

        /// <summary>Chinese, Japanese and Korean characters are two columns wide.</summary>
        static int Columns(char c) => c >= 0x1100 && (c <= 0x115F || c >= 0x2E80 && c <= 0xA4CF || c >= 0xAC00 && c <= 0xD7A3 || c >= 0xF900 && c <= 0xFAFF || c >= 0xFE30 && c <= 0xFE6F || c >= 0xFF00 && c <= 0xFF60 || c >= 0xFFE0 && c <= 0xFFE6) ? 2 : 1;

        /// <summary>Cuts or fills a text to an exact width. Names come from files and the registry, so control characters are replaced.</summary>
        public static string Fit(string text, int width, bool right = false)
        {
            var fit = new StringBuilder();
            int used = 0;
            text = Clean(text);
            int all = text.Sum(Columns);
            foreach (char c in text)
            {
                if (used + Columns(c) > (all > width ? width - 1 : width)) break;
                fit.Append(c);
                used += Columns(c);
            }
            if (all > width && used < width) { fit.Append('\u2026'); used++; }
            string fill = new string(' ', Math.Max(0, width - used));
            return right ? fill + fit : fit + fill;
        }

        public static string Clean(string text) => new string((text ?? "").Select(c => char.IsControl(c) ? '?' : c).ToArray());

        public static IEnumerable<string> Wrap(string text, int width)
        {
            string line = "";
            foreach (string word in Clean(text).Split(' '))
            {
                if (line != "" && line.Length + 1 + word.Length > width) { yield return line; line = ""; }
                line += (line == "" ? "" : " ") + word;
            }
            yield return line;
        }

        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr GetStdHandle(int which);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetConsoleMode(IntPtr handle, out uint mode);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetConsoleMode(IntPtr handle, uint mode);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool WriteConsoleW(IntPtr handle, string text, int length, out int written, IntPtr reserved);
    }
}
