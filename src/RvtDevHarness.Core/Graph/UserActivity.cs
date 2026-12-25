using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace RvtDevHarness.Core.Graph
{
    /// <summary>
    /// Whether somebody is working in this process: one of its windows is in front and the keyboard or mouse was used a moment ago.
    /// Asks Windows only, never Revit, so it is safe on any thread.
    /// </summary>
    internal static class UserActivity
    {
        internal const uint RecentMs = 3000;

        [StructLayout(LayoutKind.Sequential)]
        private struct LastInputInfo
        {
            public uint Size;
            public uint Time;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetLastInputInfo(ref LastInputInfo info);

        private static readonly uint OwnProcessId = (uint)Process.GetCurrentProcess().Id;

        public static bool InThisProcess()
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out var front);
            if (front != OwnProcessId) return false;
            var info = new LastInputInfo { Size = (uint)Marshal.SizeOf(typeof(LastInputInfo)) };
            return GetLastInputInfo(ref info) && IsRecent((uint)Environment.TickCount, info.Time);
        }

        /// <summary>Both are milliseconds since Windows started, which wrap around after 49.7 days.</summary>
        internal static bool IsRecent(uint now, uint lastInput) => unchecked(now - lastInput) < RecentMs;
    }
}
