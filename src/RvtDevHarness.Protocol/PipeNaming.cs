using System.Globalization;
using System.IO;

namespace RvtDevHarness.Protocol
{
    /// <summary>Naming and discovery helpers for the per-Revit-process named pipe.</summary>
    public static class PipeNaming
    {
        public static string ForPid(int pid) => "rvtharness." + pid.ToString(CultureInfo.InvariantCulture);

        public static string FullPath(string name) => @"\\.\pipe\" + name;

        public static bool PipeExists(int pid) => File.Exists(FullPath(ForPid(pid)));
    }
}
