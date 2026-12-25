using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace WinDevCleaner
{
    /// <summary>The list of known programs in programs.txt: where each one keeps its logins, prompts, sessions and caches.</summary>
    static class Table
    {
        public sealed class Line
        {
            public string Tool, Action, Where;
            public bool IsApp;
            public string[] Places => Where.Split(',').Select(p => p.Trim()).ToArray();
        }

        public static readonly List<Line> Lines = Read();

        static List<Line> Read()
        {
            var lines = new List<Line>();
            bool isApp = false;
            using (var reader = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("programs.txt")))
                foreach (string line in reader.ReadToEnd().Split('\n').Select(l => l.Trim()).Where(l => l != "" && l[0] != '#'))
                {
                    if (line[0] == '[') { isApp = line == "[apps]"; continue; }
                    var part = line.Split(new[] { '|' }, 3);
                    lines.Add(new Line { Tool = part[0].Trim(), Action = part[1].Trim(), Where = part[2].Trim(), IsApp = isApp });
                }
            return lines;
        }

        public static IEnumerable<Line> With(params string[] actions) => Lines.Where(l => actions.Contains(l.Action));

        /// <summary>A text for one tool, for example why it is locked. Null when there is none.</summary>
        public static string Text(string tool, string action) => Lines.FirstOrDefault(l => l.Action == action && Ui.Is(l.Tool, tool))?.Where;

        /// <summary>The lines that also count inside Linux: D deletes, K and A empty the keys, S does that in a script, P is a history of prompts.</summary>
        public static string ForLinux => string.Join("\n", Lines.Where(l => LinuxKinds.ContainsKey(l.Action))
            .SelectMany(l => l.Places.Where(p => p.StartsWith("~/") && !p.Contains("Documents") && !p.Contains(" ")).Select(p => LinuxKinds[l.Action] + "|" + l.Tool + "|" + p.Substring(2))));

        static readonly Dictionary<string, string> LinuxKinds = new Dictionary<string, string> { ["delete"] = "D", ["keys"] = "K", ["apikeys"] = "A", ["script"] = "S", ["prompts"] = "P" };

        // Some tools let people move their folder with a variable.
        static readonly string[][] Moved = { new[] { "~/.claude*/", "CLAUDE_CONFIG_DIR" }, new[] { "~/.codex/", "CODEX_HOME" }, new[] { "~/.copilot/", "COPILOT_HOME" }, new[] { "~/.cargo/", "CARGO_HOME" }, new[] { "~/.gradle/", "GRADLE_USER_HOME" }, new[] { "~/.bun/", "BUN_INSTALL" } };

        /// <summary>The files and folders on this PC that a place in the table stands for.</summary>
        public static List<string> Expand(string place)
        {
            var found = new List<string>();
            foreach (var start in new[] { new[] { "~/", Places.Home }, new[] { "%APPDATA%/", Places.Roaming }, new[] { "%LOCALAPPDATA%/", Places.Local }, new[] { "%ProgramFiles(x86)%/", Places.ProgramFiles + " (x86)" }, new[] { "%STEAM%/", Steam } })
                if (place.StartsWith(start[0])) found.AddRange(Below(start[1], place.Substring(start[0].Length)));
            if (place[0] != '~' && place[0] != '%') throw new FormatException("programs.txt: " + place);
            foreach (var moved in Moved.Where(m => place.StartsWith(m[0])))
            {
                string folder = Environment.GetEnvironmentVariable(moved[1]);
                if (!string.IsNullOrEmpty(folder) && Path.IsPathRooted(folder)) found.AddRange(Below(folder, place.Substring(moved[0].Length)));
            }
            return found.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        static IEnumerable<string> Below(string root, string place)
        {
            IEnumerable<string> found = new[] { root };
            foreach (string part in place.Split('/'))
                found = part.Contains("*")
                    ? found.SelectMany(f => Disk.Children(f).Where(c => Like(part, Path.GetFileName(c))))
                    : found.Select(f => Path.Combine(f, part));
            return found.Where(f => File.Exists(f) || Directory.Exists(f)).ToList();
        }

        static string Steam
        {
            get
            {
                if (!Places.Testing)
                    using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                        if (key?.GetValue("SteamPath") is string path && Directory.Exists(path)) return Path.GetFullPath(path);
                return Places.ProgramFiles + @" (x86)\Steam";
            }
        }

        /// <summary>"*" stands for any text.</summary>
        public static bool Like(string pattern, string text) =>
            Regex.IsMatch(text, "^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);

        // ---------------------------------------------------------------- which program does a file belong to?

        static readonly Regex Collection = new Regex(@"^(\.config|\.cache|\.local|share|state|xdg\.\w+|Microsoft|Google|NVIDIA Corporation|Programs)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>The folder of the program: the first one that is not a collection of many programs. Null for a file that lies directly in the home folder.</summary>
        static string Owner(string below)
        {
            var parts = below.Split('\\', '/').SkipWhile(p => Collection.IsMatch(p)).ToList();
            return parts.Count > 1 ? parts[0] : null;
        }

        static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> names = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
        static readonly List<KeyValuePair<string, string>> owners = Lines.Where(l => "delete keys apikeys session prompts chats rows".Split(' ').Contains(l.Action))
            .SelectMany(l => l.Places.Select(p => new KeyValuePair<string, string>(Owner(p.Substring(p.IndexOf('/') + 1).Split('>')[0].Trim()), l.Tool))).Where(o => o.Key != null && o.Key != "*")
            .Concat(Lines.Where(l => l.Action == "folder").SelectMany(l => l.Places.Select(p => new KeyValuePair<string, string>(p, l.Tool)))).ToList();

        static readonly HashSet<string> known = new HashSet<string>(Lines.Where(l => l.Action != "folder").Select(l => l.Tool), StringComparer.OrdinalIgnoreCase);

        static string Simple(string name) => Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]|(cli|[0-9]+)$", "");

        /// <summary>The name of the program a file belongs to, and whether it is in the table. The path starts below the home folder or AppData.</summary>
        public static string ToolOf(string below, out bool isKnown)
        {
            string owner = Owner(below) ?? Regex.Replace(below.Split('\\', '/').Last(), @"(?<=.)\.(json|jsonc|ya?ml|toml|ini|cfg|conf|config|env|xml)$", "");
            string tool = names.GetOrAdd(owner, o =>
            {
                string name = Regex.Replace(o, @"^([^\\]+[.])?([^.\\]+)_[a-z0-9]{13}$", "$2").TrimStart('.');       // Microsoft Store: 91750D7E.Slack_8she8kybcnzg4
                return owners.FirstOrDefault(x => Like(x.Key, o)).Value ?? Lines.FirstOrDefault(l => Simple(l.Tool) == Simple(name))?.Tool ?? EditorName(name);
            });
            isKnown = known.Contains(tool);
            return tool;
        }

        public static string EditorName(string folder) => folder == "Code" ? "VS Code" : folder == "Code - Insiders" ? "VS Code Insiders" : folder;
    }
}
