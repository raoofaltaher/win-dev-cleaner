using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace WinDevCleaner
{
    /// <summary>The Linux systems inside Windows (WSL). Everything runs as root there, so it reaches the home folder of every account.</summary>
    static class Linux
    {
        public static readonly List<string> Distros = Find();

        static List<string> Find()
        {
            var names = new List<string>();
            if (Places.Testing) return names;
            using (var all = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss"))
                foreach (string id in all?.GetSubKeyNames() ?? new string[0])
                    using (var one = all.OpenSubKey(id))
                        if (one?.GetValue("DistributionName") is string name && !Regex.IsMatch(name, "^(docker-desktop|rancher-desktop|podman-machine)")) names.Add(name);
            return names;
        }

        /// <summary>Runs a script in all given distros at the same time and returns what each one printed.</summary>
        public static Dictionary<string, string> Run(IEnumerable<string> names, string script, string mode)
        {
            // No quotes around the name: wsl.exe would treat them as part of it.
            // The empty first line catches an invisible mark that Windows can put in front when it uses UTF-8.
            string text = "\n" + script.Replace("\r\n", "\n") + "\n";
            var runs = names.ToDictionary(n => n, n => Task.Run(() => Cmd.Run(Wsl, "-d " + n + " -u root -e sh -s " + mode, 90, text).Text));
            return runs.ToDictionary(r => r.Key, r => { try { return r.Value.Result; } catch (AggregateException) { return ""; } });
        }

        public static string Wsl => Path.Combine(Environment.SystemDirectory, "wsl.exe");

        // ---------------------------------------------------------------- saved logins

        /// <summary>
        /// Goes through the same table as on Windows. A settings file is rewritten by sed with the same rules; when the result is the same as before,
        /// there was no key in it. test.ps1 can pass its own PASSWD file.
        /// </summary>
        const string LoginScript = """
            mode=$1; work=$(mktemp -d) || exit 1; trap 'rm -rf "$work"' EXIT
            cat > "$work/rules" <<'END_OF_PART'
            {RULES}
            END_OF_PART
            cat > "$work/scripts" <<'END_OF_PART'
            {SCRIPTS}
            END_OF_PART
            cat > "$work/places" <<'END_OF_PART'
            {PLACES}
            END_OF_PART
            while IFS=: read -r _ _ id _ _ home _; do
              [ "$id" = 0 ] || { [ "$id" -ge 1000 ] && [ "$id" -lt 60000 ]; } || continue
              [ -n "$home" ] && [ "$home" != / ] && [ -d "$home" ] || continue
              while IFS='|' read -r kind tool place; do
                for f in "$home"/$place; do
                  [ -e "$f" ] || continue
                  if [ "$kind" = D ]; then
                    [ -n "$(find -H "$f" -type f -size +0c 2>/dev/null | head -n 1)" ] || continue
                    [ "$mode" != clean ] || { rm -f -- "$(readlink -f "$f")" 2>/dev/null; rm -rf -- "$f"; }
                  else
                    rules=rules; [ "$kind" = S ] && rules=scripts
                    [ -f "$f" ] && sed -E -f "$work/$rules" "$f" > "$work/new" 2>/dev/null || continue
                    cmp -s "$f" "$work/new" && continue
                    [ "$mode" != clean ] || cat "$work/new" > "$f"
                  fi
                  echo "LOGIN|$tool|$f"
                done
              done < "$work/places"
            done < "${PASSWD:-/etc/passwd}"
            echo DONE
            """;

        public static string Logins => LoginsExcept(tool => false);

        static string LoginsExcept(Func<string, bool> except) => LoginScript
            .Replace("{RULES}", ForSed(Keys.Rules)).Replace("{SCRIPTS}", ForSed(Keys.ScriptRules))
            .Replace("{PLACES}", string.Join("\n", WinDevCleaner.Logins.ForLinux.Split('\n').Where(l => !except(l.Split('|')[1]))));

        static string ForSed(string[][] rules) => string.Join("\n", rules.Select(r => "s#" + r[0] + "#" + r[1] + "#g" + r[2]));

        /// <summary>Saved logins per distro, as "program (file)". Null when the distro did not answer.</summary>
        public static Dictionary<string, List<string>> FindLogins(bool remove, Func<string, bool> except = null)
        {
            return Run(Distros, LoginsExcept(except ?? (tool => false)), remove ? "clean" : "list").ToDictionary(r => r.Key, r => !r.Value.Contains("DONE") ? null :
                r.Value.Split('\n').Where(l => l.StartsWith("LOGIN|")).Select(l => l.Trim().Split('|')).Select(p => p[1] + " (" + p[2] + ")").ToList());
        }
    }
}
