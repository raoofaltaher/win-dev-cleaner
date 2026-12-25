using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace WinDevCleaner
{
    /// <summary>A file or folder inside Linux that can contain something to clean.</summary>
    sealed class LinuxFile
    {
        public string Distro, Kind, Tool, Home, Path;

        /// <summary>What was in the file. Null for a place that is deleted as a whole.</summary>
        public byte[] Data;

        public string Below => Path.StartsWith(Home + "/") ? Path.Substring(Home.Length + 1) : Path.TrimStart('/');
        public string Place => Distro + ": ~/" + Below;
    }

    /// <summary>
    /// The Linux systems inside Windows (WSL). Small scripts read and write the files there; what is a key is decided here, with the same
    /// rules as on Windows. Everything runs as root, so it reaches the home folder of every account.
    /// </summary>
    static class Linux
    {
        /// <summary>For the test on Windows: a shell that plays the part of a Linux system.</summary>
        static readonly string TestShell = Places.Testing ? Environment.GetEnvironmentVariable("WINDEVCLEANER_LINUX") : null;

        public static readonly List<string> Distros = Find();

        static List<string> Find()
        {
            var names = new List<string>();
            if (!string.IsNullOrEmpty(TestShell)) names.Add("Test");
            if (Places.Testing) return names;
            using (var all = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss"))
                foreach (string id in all?.GetSubKeyNames() ?? new string[0])
                    using (var one = all.OpenSubKey(id))
                        if (one?.GetValue("DistributionName") is string name && !Regex.IsMatch(name, "^(docker-desktop|rancher-desktop|podman-machine)")) names.Add(name);
            return names;
        }

        public static string Wsl => Path.Combine(Environment.SystemDirectory, "wsl.exe");

        /// <summary>Runs a script in one distro and returns what it printed.</summary>
        static string Run(string distro, string script, int seconds)
        {
            // No quotes around the name: wsl.exe would treat them as part of it.
            // The empty first line catches an invisible mark that Windows can put in front when it uses UTF-8.
            string text = "\n" + script.Replace("\r\n", "\n") + "\n";
            return Cmd.Run(TestShell ?? Wsl, TestShell != null ? "-s" : "-d " + distro + " -u root -e sh -s", seconds, text).Text;
        }

        // ---------------------------------------------------------------- looking

        /// <summary>Prints one line for every place: kind, tool, home folder, path and content. The last three as base64, so no character can confuse it.</summary>
        const string Reader = """
            work=$(mktemp -d) || exit 1; trap 'rm -rf "$work"' EXIT
            cat > "$work/places" <<'END_OF_PART'
            {PLACES}
            END_OF_PART
            text() { printf '%s' "$1" | base64 | tr -d '\n'; }
            show() { printf '%s|%s|%s|%s|' "$1" "$2" "$(text "$home")" "$(text "$3")"; [ "$1" = D ] || base64 < "$3" | tr -d '\n'; echo; }
            small() { [ -f "$1" ] && [ -s "$1" ] && [ "$(wc -c < "$1")" -le "$2" ]; }
            while IFS=: read -r _ _ id _ _ home _; do
              [ "$id" = 0 ] || { [ "$id" -ge 1000 ] && [ "$id" -lt 60000 ]; } || continue
              [ -n "$home" ] && [ "$home" != / ] && [ -d "$home" ] || continue

              # places of known programs
              while IFS='|' read -r kind tool place; do
                for f in "$home"/$place; do
                  [ -e "$f" ] || continue
                  if [ "$kind" = D ]; then
                    [ -z "$(find -H "$f" -type f -size +0c 2>/dev/null | head -n 1)" ] || show D "$tool" "$f"
                  elif [ -d "$f" ]; then
                    for part in "$f"/*; do if small "$part" 5000000; then show "$kind" "$tool" "$part"; fi; done
                  elif small "$f" 50000000; then show "$kind" "$tool" "$f"; fi
                done
              done < "$work/places"

              # command history
              for f in "$home"/.*[_-]history "$home"/.*[_-]history-*.tmp "$home"/.histfile "$home"/.zhistory "$home"/.history "$home"/.lesshst \
                       "$home"/.local/share/fish/fish_history "$home"/.config/nushell/history.txt "$home"/.config/nushell/history.sqlite3 \
                       "$home"/.local/share/powershell/PSReadLine/*_history.txt "$home"/.ipython/profile_*/history.sqlite \
                       "$home"/.mongodb/mongosh/mongosh_repl_history "$home"/.local/share/atuin/history.db; do
                if small "$f" 50000000; then show H '' "$f"; fi
              done
              # a history file moved with HISTFILE=... in a start-up file (only inside the home folder)
              for rc in .bashrc .bash_profile .profile .zshrc .zshenv; do
                [ -f "$home/$rc" ] || continue
                for p in $(sed -n "s/^[[:space:]]*\(export[[:space:]][[:space:]]*\)\{0,1\}HISTFILE=[\"']\{0,1\}\([^\"' ;]*\).*/\2/p" "$home/$rc"); do
                  case "$p" in '~/'*) p="$home/${p#??}";; '$HOME/'*) p="$home/${p#??????}";; '${HOME}/'*) p="$home/${p#????????}";; esac
                  case "$p" in *..*) ;; "$home"/*) if small "$p" 50000000; then show H '' "$p"; fi;; esac
                done
              done

              # private SSH keys
              for f in "$home"/.ssh/*; do
                if small "$f" 100000 && head -c 200 "$f" | grep -q -e 'PRIVATE KEY' -e '^PuTTY-User-Key'; then show E '' "$f"; fi
              done

              # settings files with something like a key, in hidden folders of programs that are not in the table
              find "$home" -maxdepth 7 -type d \( -path "$home/[!.]*" -o -name node_modules -o -name .git -o -name .cache -o -name cache -o -name caches -o -name site-packages -o -name extensions -o -name toolchains \
                -o -name registry -o -name versions -o -name venv -o -name .venv -o -name worktrees -o -name projects -o -name sessions -o -name .ssh -o -name .gnupg -o -name plugins -o -name marketplaces \) -prune \
                -o -type f -size -512k -path "$home/.*" \( -name '*.json' -o -name '*.jsonc' -o -name '*.yml' -o -name '*.yaml' -o -name '*.toml' -o -name '*.ini' -o -name '*.cfg' -o -name '*.conf' -o -name '*.config' \
                -o -name '*.env' -o -name '.env*' -o -name '*.properties' -o -name '*.xml' -o -name '*.token' -o -name '*credential*' -o -name '*auth*' -o -name '*token*' -o -name '*secret*' -o -name config \) \
                -exec grep -liE 'token|secret|passw|api.?key|access.?key|sk-|gh[pousr]_|github_pat|glpat|AKIA|AIza|xox[a-z]-|hf_|eyJ|PRIVATE KEY' {} + 2>/dev/null > "$work/found"
              while IFS= read -r f; do if small "$f" 600000; then show U '' "$f"; fi; done < "$work/found"

              # .env files in projects
              find "$home" -maxdepth 9 -type d \( -path "$home/.*" -o -name node_modules -o -name .git -o -name site-packages -o -name venv -o -name .venv -o -name miniconda3 -o -name anaconda3 \) -prune \
                -o -type f -size -512k \( -name '.env' -o -name '.env.*' -o -name '*.env' \) -print 2>/dev/null > "$work/found"
              while IFS= read -r f; do if small "$f" 600000; then show V '' "$f"; fi; done < "$work/found"
            done < "${PASSWD:-/etc/passwd}"
            echo DONE
            """;

        public static string ReadScript => Reader.Replace("{PLACES}", Table.ForLinux);

        static Task<List<LinuxFile>> looking;

        /// <summary>Distros that did not answer.</summary>
        public static readonly List<string> Silent = new List<string>();

        /// <summary>Starts all distros at the same time and looks into them in the background.</summary>
        public static void StartLooking()
        {
            Silent.Clear();
            looking = Task.Run(() => Distros.AsParallel().AsOrdered().SelectMany(d =>
            {
                string text = Run(d, ReadScript, 120);
                if (!text.Contains("DONE")) lock (Silent) Silent.Add(d);
                return Understand(d, text);
            }).ToList());
        }

        /// <summary>Everything that was found inside Linux. Waits for the answer.</summary>
        public static List<LinuxFile> Files => looking?.Result ?? new List<LinuxFile>();

        public static List<LinuxFile> Understand(string distro, string text)
        {
            string decode(string part) => Encoding.UTF8.GetString(Convert.FromBase64String(part));
            return text.Split('\n').Select(l => l.Trim().Split('|')).Where(p => p.Length == 5 && p[0].Length == 1).Select(p => new LinuxFile
            {
                Distro = distro, Kind = p[0], Tool = p[1], Home = decode(p[2]), Path = decode(p[3]), Data = p[0] == "D" ? null : Convert.FromBase64String(p[4]),
            }).ToList();
        }

        // ---------------------------------------------------------------- changing

        static string At(LinuxFile file) => "f=$(printf '%s' '" + Convert.ToBase64String(Encoding.UTF8.GetBytes(file.Path)) + "' | base64 -d)\n";

        public static string DeleteScript(LinuxFile file) => At(file) + "rm -f -- \"$(readlink -f \"$f\")\" 2>/dev/null; rm -rf -- \"$f\"; [ -e \"$f\" ] || echo DONE";

        /// <summary>Writes into the existing file, so its owner, its rights and links to it stay as they are.</summary>
        public static string WriteScript(LinuxFile file, byte[] data) => At(file) + "new=$(mktemp) || exit 1\nbase64 -d > \"$new\" <<'END_OF_PART'\n" + Convert.ToBase64String(data, Base64FormattingOptions.InsertLineBreaks).Replace("\r", "")
            + "\nEND_OF_PART\ncat \"$new\" > \"$f\" && cmp -s \"$new\" \"$f\" && echo DONE\nrm -f \"$new\"";

        public static string Delete(LinuxFile file) => Run(file.Distro, DeleteScript(file), 60).Contains("DONE") ? null : "could not be removed";

        /// <summary>Reads the file again, because it can have changed since the list was made, and writes what the function makes of it.</summary>
        public static string Change(LinuxFile file, Func<byte[], byte[]> change)
        {
            string now = Run(file.Distro, At(file) + "[ ! -f \"$f\" ] || { printf 'DATA|'; base64 < \"$f\" | tr -d '\\n'; echo; }\necho DONE", 60);
            if (!now.Contains("DONE")) return "did not answer";
            var data = Regex.Match(now, "DATA\\|([A-Za-z0-9+/=]*)");
            if (!data.Success) return null;     // the file is gone
            byte[] old = Convert.FromBase64String(data.Groups[1].Value), changed = change(old);
            if (changed.SequenceEqual(old)) return null;
            return Run(file.Distro, WriteScript(file, changed), 60).Contains("DONE") ? null : "could not be changed";
        }

        /// <summary>Distros in which a terminal window is open right now. Bash saves the commands of a window when that window closes.</summary>
        public static List<string> Open()
        {
            const string script = """
                for p in /proc/[0-9]*; do
                  case "$(cat "$p/comm" 2>/dev/null)" in bash|zsh|fish|sh|dash|ash|ksh) ;; *) continue;; esac
                  case "$(readlink "$p/fd/0" 2>/dev/null)" in /dev/pts/*) ;; *) continue;; esac
                  # WSL keeps one hidden login session per user running; that is not a window
                  parent=$(sed 's/.*) . \([0-9]*\) .*/\1/' "$p/stat" 2>/dev/null)
                  [ "$(cat "/proc/$parent/comm" 2>/dev/null)" = login ] || { echo OPEN; exit 0; }
                done
                """;
            if (Distros.Count == 0 || Places.Testing) return new List<string>();
            var running = Cmd.Run(Wsl, "--list --running --quiet", 30).Text.Split('\n').Select(l => l.Trim()).ToList();
            return Distros.Where(running.Contains).AsParallel().Where(d => Run(d, script, 30).Contains("OPEN")).ToList();
        }
    }
}
