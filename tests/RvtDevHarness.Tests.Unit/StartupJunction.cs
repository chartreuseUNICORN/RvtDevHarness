using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using NUnit.Framework;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Creates a directory junction (no privilege needed, unlike a symbolic link) with <c>mklink /J</c>, the same
    /// way <c>RepoPolicyTests</c> does. Ignores the calling test if the junction could not be made.
    /// </summary>
    internal static class StartupJunction
    {
        private static readonly List<string> Links = new List<string>();

        /// <summary>Removes every junction made by <see cref="Create"/> (the link only, never its target). For TearDown.</summary>
        internal static void RemoveAll()
        {
            foreach (var link in Links)
            {
                try
                {
                    if (Directory.Exists(link))
                    {
                        Directory.Delete(link, recursive: false);
                    }
                }
                catch
                {
                    // Best effort: the temp root's recursive delete follows.
                }
            }

            Links.Clear();
        }

        internal static void Create(string link, string target)
        {
            Links.Add(link);
            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                Arguments = "/c mklink /J \"" + link + "\" \"" + target + "\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using (var process = Process.Start(psi))
            {
                process!.StandardOutput.ReadToEnd();
                process.StandardError.ReadToEnd();
                process.WaitForExit(15000);
            }

            if (!Directory.Exists(link) || (File.GetAttributes(link) & FileAttributes.ReparsePoint) == 0)
            {
                Assert.Ignore("Could not create a directory junction at '" + link + "'.");
            }
        }
    }
}
