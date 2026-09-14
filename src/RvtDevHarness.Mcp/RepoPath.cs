using System;
using System.IO;

namespace RvtDevHarness.Mcp
{
    /// <summary>
    /// Turns a <c>--repo</c> value into an absolute path.
    /// <para>
    /// The checked-in project <c>.mcp.json</c> spells the repo portably as
    /// <c>${CLAUDE_PROJECT_DIR:-.}</c>, so on a client that does not define that variable the bridge is
    /// launched with <c>--repo .</c> — resolved against the process's working directory, which Claude Code
    /// sets to the project directory. That string is forwarded verbatim as a
    /// <c>CliEnvironment.WorkingDirectory</c> and pasted into messages, so it is made absolute exactly
    /// once, here, at parse time.
    /// </para>
    /// </summary>
    public static class RepoPath
    {
        /// <summary>
        /// <paramref name="repo"/> made absolute against the process's current directory. Null and blank
        /// pass through unchanged (they mean "no repo was named"), and a path the OS cannot resolve is
        /// returned as given rather than failing the parse — the verb that uses it reports the real problem
        /// with far better context than an argument parser could.
        /// </summary>
        public static string? Normalize(string? repo)
        {
            if (string.IsNullOrWhiteSpace(repo))
            {
                return repo;
            }

            try
            {
                return Path.GetFullPath(repo!);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException ||
                                       ex is NotSupportedException || ex is System.Security.SecurityException)
            {
                return repo;
            }
        }
    }
}
