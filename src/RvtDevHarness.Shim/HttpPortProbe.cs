using System;
using System.Net;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Finds a free loopback port for the shim's HTTP listener (design §4). <see cref="HttpListener"/>
    /// has no "port 0 = pick one for me" mode, so the only way to get an ephemeral port is to probe
    /// upward from a fixed base until <see cref="HttpListener.Start"/> succeeds.
    ///
    /// Why this takes a FACTORY rather than a listener to bind: a failed
    /// <see cref="HttpListener.Start"/> disposes the listener (verified on both net48 and net8 —
    /// after the failure <c>Prefixes</c> is gone and a second <c>Start</c> throws
    /// <see cref="ObjectDisposedException"/>). A probe that reused one instance could therefore only
    /// ever make ONE attempt. Each attempt gets a fresh instance; failed ones are closed.
    ///
    /// Never throws: a shim whose HTTP transport cannot bind must still start its pipe.
    /// Revit-free (link-compiled into the unit tests).
    /// </summary>
    public static class HttpPortProbe
    {
        /// <summary>
        /// Tries <paramref name="attempts"/> consecutive ports from <paramref name="basePort"/> and
        /// returns the first one a fresh listener could bind on the loopback prefix, with the started
        /// listener in <paramref name="listener"/>. Returns 0 with a null listener when every attempt
        /// failed (or <paramref name="attempts"/> is not positive); the caller then runs pipe-only.
        /// </summary>
        public static int TryBind(
            Func<HttpListener> listenerFactory,
            int basePort,
            int attempts,
            Action<string, Exception?> log,
            out HttpListener? listener)
        {
            listener = null;
            if (listenerFactory == null)
            {
                return 0;
            }

            for (var port = basePort; port < basePort + attempts; port++)
            {
                var prefix = HttpRouting.PrefixFor(port);
                HttpListener? candidate = null;
                try
                {
                    candidate = listenerFactory();
                    candidate.Prefixes.Clear();
                    candidate.Prefixes.Add(prefix);
                    candidate.Start();
                    listener = candidate;
                    return port;
                }
                catch (Exception ex)
                {
                    // HttpListenerException covers "address in use" (183) and "access denied" (5); any
                    // other failure (disposed, argument, platform) is treated the same way — try the
                    // next port, and if none work the caller disables HTTP.
                    SafeLog(log, "HttpPortProbe: could not bind " + prefix + "; trying the next port.", ex);
                    try
                    {
                        candidate?.Close();
                    }
                    catch (Exception closeEx)
                    {
                        SafeLog(log, "HttpPortProbe: closing the failed listener for " + prefix + " threw.", closeEx);
                    }
                }
            }

            return 0;
        }

        private static void SafeLog(Action<string, Exception?> log, string message, Exception? ex)
        {
            try
            {
                log?.Invoke(message, ex);
            }
            catch
            {
                // Probing must never fail because logging failed.
            }
        }
    }
}
