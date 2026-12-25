using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace WinDevCleaner
{
    /// <summary>The Windows Credential Manager, where many programs keep their logins. The app only reads the names, never the secrets.</summary>
    static class WindowsLogins
    {
        public sealed class Entry
        {
            public string Name;         // without the start that the test uses
            internal string Target;
            internal int Type;
        }

        // The test makes entries that start with this text and sees no others, so it never touches real logins.
        static readonly string TestStart = "WinDevCleanerTest" + Places.TestNumber + "/";

        public static List<Entry> All()
        {
            var entries = new List<Entry>();
            if (!CredEnumerateW(null, 0, out int count, out IntPtr list)) return entries;
            try
            {
                for (int i = 0; i < count; i++)
                {
                    var raw = (Credential)Marshal.PtrToStructure(Marshal.ReadIntPtr(list, i * IntPtr.Size), typeof(Credential));
                    string target = Marshal.PtrToStringUni(raw.TargetName) ?? "";
                    bool isTest = Places.Testing && target.Contains(TestStart);
                    if (isTest == Places.Testing) entries.Add(new Entry { Name = isTest ? target.Substring(target.IndexOf(TestStart) + TestStart.Length) : target, Target = target, Type = raw.Type });
                }
            }
            finally { CredFree(list); }
            return entries;
        }

        public static bool Remove(Entry entry)
        {
            const int AlreadyGone = 1168;
            return CredDeleteW(entry.Target, entry.Type, 0) || Marshal.GetLastWin32Error() == AlreadyGone;
        }

        public static bool HaveVariablesChanged;

        /// <summary>Tells all programs that the variables changed. Without this, new windows still get the deleted keys until the next login.</summary>
        public static void TellEveryone()
        {
            const int Everyone = 0xFFFF, SettingChange = 0x1A, SkipHanging = 2;
            if (HaveVariablesChanged && !Places.Testing) SendMessageTimeoutW((IntPtr)Everyone, SettingChange, IntPtr.Zero, "Environment", SkipHanging, 1000, out _);
            HaveVariablesChanged = false;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessageTimeoutW(IntPtr window, int message, IntPtr a, string b, int flags, int milliseconds, out IntPtr result);

        [StructLayout(LayoutKind.Sequential)]
        struct Credential
        {
            public int Flags, Type;
            public IntPtr TargetName, Comment;
            public long LastWritten;
            public int BlobSize;
            public IntPtr Blob;
            public int Persist, AttributeCount;
            public IntPtr Attributes, TargetAlias, UserName;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CredEnumerateW(string filter, int flags, out int count, out IntPtr list);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CredDeleteW(string target, int type, int flags);

        [DllImport("advapi32.dll")]
        static extern void CredFree(IntPtr list);
    }
}
