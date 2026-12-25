using System;
using System.Runtime.InteropServices;

namespace WinDevCleaner
{
    /// <summary>The Recycle Bin of all drives.</summary>
    sealed class RecycleBin : Step
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct Info { public int StructSize; public long Bytes; public long Items; }

        /// <summary>What is in the Recycle Bin of one drive, or of all drives when the drive is null.</summary>
        public static Info Content(string drive)
        {
            var info = new Info { StructSize = Marshal.SizeOf(typeof(Info)) };
            return SHQueryRecycleBinW(drive, ref info) == 0 ? info : new Info();
        }

        public override string Name => "Recycle Bin";

        public override void Look()
        {
            if (Places.Testing) Missing = "belongs to the real user";       // a fake profile has no bin of its own
            else if (Content(null).Items == 0) Missing = "empty";
        }

        static string Describe()
        {
            var info = Content(null);
            return Ui.Count((int)Math.Min(info.Items, int.MaxValue), "item") + ", " + Ui.Size(info.Bytes);
        }

        protected override Choice[] Choices() => new[] { new Choice { Name = "empty it", Text = "Removes everything in the Recycle Bin of all drives.", Lost = "These files cannot be restored.", Clean = Clean } };

        protected override void Measure(Item item, Func<bool> stop) { item.Found = Ui.Size(Content(null).Bytes); item.Detail = Describe(); item.Choices[0].Bytes = Content(null).Bytes; }

        static Outcome Clean()
        {
            const uint NoQuestion = 1, NoWindow = 2, NoSound = 4;
            string before = Describe();
            SHEmptyRecycleBinW(IntPtr.Zero, null, NoQuestion | NoWindow | NoSound);
            long left = Content(null).Items;        // looking again is more honest than trusting the answer of Windows
            return left == 0 ? (Outcome)("emptied (" + before + ")") : Outcome.Warning("was " + before + ", " + left + " could not be removed");
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHQueryRecycleBinW(string drive, ref Info info);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHEmptyRecycleBinW(IntPtr window, string drive, uint flags);
    }
}
