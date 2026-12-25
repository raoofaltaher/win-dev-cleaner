// Used by the tests: runs a program in a real but invisible Windows terminal, presses keys like a person, and knows what is on the screen.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

public sealed class Terminal : IDisposable
{
    public readonly int Width, Height;
    readonly char[][] text;
    readonly string[][] colors;
    readonly StringBuilder everything = new StringBuilder(), raw = new StringBuilder();
    readonly FileStream keyboard;
    readonly IntPtr console, process;
    readonly Task reader;
    int row, column, saved;
    string color = "";
    DateTime changed = DateTime.UtcNow;

    public Terminal(string command, int width, int height, IDictionary<string, string> variables)
    {
        Width = width; Height = height;
        text = Enumerable.Range(0, height).Select(_ => Enumerable.Repeat(' ', width).ToArray()).ToArray();
        colors = Enumerable.Range(0, height).Select(_ => Enumerable.Repeat("", width).ToArray()).ToArray();
        CreatePipe(out var inRead, out var inWrite, IntPtr.Zero, 0);
        CreatePipe(out var outRead, out var outWrite, IntPtr.Zero, 0);
        CreatePseudoConsole(width | height << 16, inRead, outWrite, 0, out console);

        IntPtr size = IntPtr.Zero;
        InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
        var start = new StartEx { Attributes = Marshal.AllocHGlobal(size) };
        start.Start.Size = Marshal.SizeOf<StartEx>(); start.Start.Flags = 0x100;
        InitializeProcThreadAttributeList(start.Attributes, 1, 0, ref size);
        UpdateProcThreadAttribute(start.Attributes, 0, (IntPtr)0x00020016, console, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero);
        IntPtr block = variables == null ? IntPtr.Zero : Marshal.StringToHGlobalUni(string.Concat(variables.OrderBy(v => v.Key, StringComparer.OrdinalIgnoreCase).Select(v => v.Key + "=" + v.Value + "\0")) + "\0");
        if (!CreateProcessW(null, new StringBuilder(command), IntPtr.Zero, IntPtr.Zero, false, 0x80000 | 0x400, block, null, ref start, out var info)) throw new IOException("could not start: " + Marshal.GetLastWin32Error());
        process = info.Process;
        inRead.Dispose(); outWrite.Dispose();
        keyboard = new FileStream(inWrite, FileAccess.Write);
        var output = new FileStream(outRead, FileAccess.Read);
        reader = Task.Run(() =>
        {
            var decoder = Encoding.UTF8.GetDecoder();
            var bytes = new byte[8192]; var chars = new char[8192]; string rest = "";
            try { for (int n; (n = output.Read(bytes, 0, bytes.Length)) > 0;) rest = Show(rest + new string(chars, 0, decoder.GetChars(bytes, 0, n, chars, 0))); }
            catch (IOException) { }
        });
    }

    // ---- what a terminal does with the text it gets. Returns the part of a sequence that is not complete yet.
    string Show(string t)
    {
        lock (text)
        {
            changed = DateTime.UtcNow;
            raw.Append(t); if (raw.Length > 8000) raw.Remove(0, raw.Length - 4000);
            for (int i = 0; i < t.Length; i++)
            {
                char c = t[i];
                if (c == '\x1b')
                {
                    var m = Regex.Match(t.Substring(i), @"^\x1b(\[([?>=]?[0-9;]*)([ -/]*)([@-~])|\][^\x07\x1b]*(\x07|\x1b\\)|[()][0-9A-Z]|[78=>Mc])");
                    if (!m.Success) { if (t.Length - i < 2000) return t.Substring(i); continue; }
                    i += m.Length - 1;
                    if (m.Groups[4].Success) Sequence(m.Groups[2].Value, m.Groups[4].Value[0]);
                }
                else if (c == '\r') column = 0;
                else if (c == '\n') { if (row == Height - 1) Scroll(); else row++; }
                else if (c == '\b') column = Math.Max(0, column - 1);
                else if (c >= ' ')
                {
                    if (column >= Width) { column = 0; if (row == Height - 1) Scroll(); else row++; }
                    text[row][column] = c; colors[row][column] = color; column++;
                }
            }
            return "";
        }
    }

    void Sequence(string numbers, char kind)
    {
        var n = numbers.TrimStart('?', '>', '=').Split(';').Select(x => int.TryParse(x, out int v) ? v : 0).ToArray();
        int one = Math.Max(1, n[0]);
        switch (kind)
        {
            case 'H': case 'f': row = Math.Min(Height, one) - 1; column = Math.Min(Width, n.Length > 1 ? Math.Max(1, n[1]) : 1) - 1; break;
            case 'A': row = Math.Max(0, row - one); break;
            case 'B': row = Math.Min(Height - 1, row + one); break;
            case 'C': column = Math.Min(Width - 1, column + one); break;
            case 'D': column = Math.Max(0, column - one); break;
            case 'G': column = Math.Min(Width, one) - 1; break;
            case 'd': row = Math.Min(Height, one) - 1; break;
            case 'X': Clear(row, column, Math.Min(Width, column + one)); break;
            case 'K': Clear(row, n[0] == 0 ? column : 0, n[0] == 1 ? Math.Min(Width, column + 1) : Width); break;
            case 'J': for (int r = n[0] == 0 ? row + 1 : 0; r < (n[0] == 1 ? row : Height); r++) Clear(r, 0, Width); if (n[0] == 0) Clear(row, column, Width); break;
            case 'm': color = n.Length == 1 && n[0] == 0 ? "" : (n[0] == 0 ? "" : color + ";") + string.Join(";", n); break;
            case 'h': case 'l': if (numbers == "?1049") saved++; break;
        }
    }

    void Clear(int r, int from, int to) { for (int c = from; c < to; c++) { text[r][c] = ' '; colors[r][c] = color; } }

    void Scroll()
    {
        everything.AppendLine(new string(text[0]).TrimEnd());
        var first = text[0]; var firstColors = colors[0];
        for (int r = 1; r < Height; r++) { text[r - 1] = text[r]; colors[r - 1] = colors[r]; }
        text[Height - 1] = first; colors[Height - 1] = firstColors;
        Clear(Height - 1, 0, Width);
    }

    // ---- for the tests

    /// <summary>What is on the screen now, one text for every row.</summary>
    public string[] Rows { get { lock (text) return text.Select(r => new string(r).TrimEnd()).ToArray(); } }

    /// <summary>The screen and everything that was scrolled out of it.</summary>
    public string All { get { lock (text) return everything + string.Join("\n", Rows); } }

    /// <summary>The last text that came from the program, exactly as it came, to find out why the screen is not as expected.</summary>
    public string Raw { get { lock (text) return Regex.Replace(raw.ToString(), @"[\x00-\x1f]", m => m.Value == "\x1b" ? "\\e" : m.Value == "\n" ? "\\n" : m.Value == "\r" ? "\\r" : "\\x" + ((int)m.Value[0]).ToString("x2")); } }

    /// <summary>The colours at every place, as the numbers of the terminal.</summary>
    public string[][] Colors { get { lock (text) return colors.Select(r => r.ToArray()).ToArray(); } }

    /// <summary>How often the app changed between its own page and the text of the terminal.</summary>
    public int PageChanges => saved;

    /// <summary>Waits until a text is on the screen. False when it does not come.</summary>
    public bool WaitFor(string pattern, int seconds = 30)
    {
        for (var end = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < end; Thread.Sleep(30))
            if (Regex.IsMatch(string.Join("\n", Rows), pattern)) { Settle(); return true; }
        return false;
    }

    /// <summary>Waits until the last line with text is this one. Text from earlier can still be on the screen, so this says where the program is now.</summary>
    public bool WaitForLast(string pattern, int seconds = 30)
    {
        for (var end = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < end; Thread.Sleep(30))
            if (Regex.IsMatch(Rows.LastOrDefault(r => r != "") ?? "", pattern)) { Settle(); return true; }
        return false;
    }

    /// <summary>Waits until nothing changes any more.</summary>
    public void Settle(int quiet = 150)
    {
        for (int i = 0; i < 100; i++) { double ms; lock (text) ms = (DateTime.UtcNow - changed).TotalMilliseconds; if (ms > quiet) return; Thread.Sleep(30); }
    }

    static readonly Dictionary<string, string> keys = new Dictionary<string, string> { ["Up"] = "\x1b[A", ["Down"] = "\x1b[B", ["Right"] = "\x1b[C", ["Left"] = "\x1b[D", ["Home"] = "\x1b[H", ["End"] = "\x1b[F",
        ["PageUp"] = "\x1b[5~", ["PageDown"] = "\x1b[6~", ["Space"] = " ", ["Enter"] = "\r", ["Esc"] = "\x1b", ["Back"] = "\x7f", ["Ctrl+C"] = "\x03" };

    /// <summary>Presses keys, for example "Down", "Space", or types a text.</summary>
    public void Press(params string[] all)
    {
        foreach (string key in all)
        {
            var bytes = Encoding.UTF8.GetBytes(keys.TryGetValue(key, out string code) ? code : key);
            keyboard.Write(bytes, 0, bytes.Length); keyboard.Flush();
            Thread.Sleep(key == "Esc" ? 120 : 25);
        }
        Thread.Sleep(80); Settle();
    }

    /// <summary>Waits for the end of the program and returns its exit code, or -1 when it does not end.</summary>
    public int Exit(int seconds)
    {
        if (WaitForSingleObject(process, (uint)seconds * 1000) != 0) return -1;
        GetExitCodeProcess(process, out uint code);
        Thread.Sleep(200);
        return (int)code;
    }

    public void Dispose()
    {
        if (WaitForSingleObject(process, 0) != 0) TerminateProcess(process, 9);
        ClosePseudoConsole(console);
        reader.Wait(3000);
        keyboard.Dispose();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StartInfo { public int Size; public IntPtr A, B, C; public int X, Y, XSize, YSize, XCount, YCount, Fill, Flags; public short Show, Reserved; public IntPtr D, In, Out, Error; }
    [StructLayout(LayoutKind.Sequential)] struct StartEx { public StartInfo Start; public IntPtr Attributes; }
    [StructLayout(LayoutKind.Sequential)] struct ProcessInfo { public IntPtr Process, Thread; public int ProcessId, ThreadId; }
    [DllImport("kernel32")] static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, IntPtr security, int size);
    [DllImport("kernel32")] static extern int CreatePseudoConsole(int size, SafeFileHandle input, SafeFileHandle output, uint flags, out IntPtr console);
    [DllImport("kernel32")] static extern void ClosePseudoConsole(IntPtr console);
    [DllImport("kernel32")] static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
    [DllImport("kernel32")] static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returned);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateProcessW(string app, StringBuilder command, IntPtr a, IntPtr b, bool inherit, uint flags, IntPtr variables, string folder, ref StartEx start, out ProcessInfo info);
    [DllImport("kernel32")] static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32")] static extern bool GetExitCodeProcess(IntPtr process, out uint code);
    [DllImport("kernel32")] static extern bool TerminateProcess(IntPtr process, uint code);
}
