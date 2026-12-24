using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The Revit-free decision behind the human-only ribbon commands that raise privilege (Open Gate, Allow
    /// Save/Sync, Accept, Startup Settings; design §8.1 E1, WP-1.10). A run can <c>PostCommand</c> one of them, and nothing in
    /// <c>ExternalCommandData</c> or the journal tells a post from a click, so this class decides from
    /// harness-side facts instead: when harness-run code last FINISHED, whether a harness request is queued,
    /// and whether real user input happened after that.
    /// <para>
    /// WP-1.10a (this file's first half) only records the "harness activity ended" stamps and provides the
    /// decision; nothing consults <see cref="TryAllow"/> yet, so behaviour is unchanged. Only END stamps are
    /// recorded, and only where untrusted (hot-loaded or Python) code finishes - never in
    /// <c>RailSnapshot</c>, which also brackets every idle <c>Idling</c> delivery and would hold the window
    /// open forever.
    /// </para>
    /// <para>
    /// Not a boundary: in-process code can synthesise input or post while the user is moving the mouse. It is
    /// a defence in depth next to the real rails. The input rule fails open (skipped, logged INFO once) when
    /// the Win32 calls are unavailable, so it can never lock the human out; every other internal failure
    /// refuses (fail closed for privilege-raising commands). The seams and <see cref="ResetForTests"/> are
    /// <c>internal</c>: unresolvable from hot-loaded code. No dialog is shown from here.
    /// </para>
    /// </summary>
    internal static class HumanCommandContext
    {
        /// <summary>A command within this many ms of the last harness activity is refused (design: 33x the worst measured post-to-run delay).</summary>
        internal const uint MinQuietMs = 3000;

        internal const string ReasonNoCommandData = "no command data";
        internal const string ReasonBusy = "a harness request is in flight";
        internal const string ReasonWithinWindow = "within 3000 ms of harness activity";
        internal const string ReasonNoInput = "no user input since harness activity";
        internal const string ReasonInternalError = "internal error";
        internal const string InputUnavailableMessage = "GetLastInputInfo unavailable; input rule skipped";

        // Test seams (mutable statics, same pattern as PythonBridge's). Internal: never reachable from hot-loaded code.

        /// <summary>The 3000 ms window clock. Wrap-safe use only (see <see cref="Decide"/>).</summary>
        internal static Func<uint> TickSource = () => unchecked((uint)Environment.TickCount);

        /// <summary>
        /// The clock the INPUT rule's stamp is taken from: <c>kernel32!GetTickCount</c>, the function
        /// <c>LASTINPUTINFO.dwTime</c> is documented against, so stamp and <c>dwTime</c> share one base by
        /// construction on net48 and net8 (RS-15, "GetTickCount (added by WP-1.10a)"). Null on any failure.
        /// </summary>
        internal static Func<uint?> InputClockSource = NativeInput.TickCount;

        /// <summary>The last system input tick (<c>GetLastInputInfo</c>); null when unavailable.</summary>
        internal static Func<uint?> LastInputSource = NativeInput.LastInputTick;

        /// <summary>Where refusals go (SECURITY, Error level). Defaults to <see cref="ShimLog"/>.</summary>
        internal static Action<string> ErrorLog = message => ShimLog.Error(message);

        /// <summary>Where the one-time "input rule skipped" line goes. Defaults to <see cref="ShimLog"/>.</summary>
        internal static Action<string> InfoLog = message => ShimLog.Info(message);

        // -1 = never. Otherwise the TickSource value (as uint) when harness activity last ended.
        private static long _lastActivity = -1;

        // -1 = never or unavailable. Otherwise the GetTickCount value (as uint) taken with the same stamp.
        private static long _lastActivityInputBase = -1;

        private static int _inputUnavailableLogged;

        /// <summary>
        /// Records that harness-run code has just finished (called from the <c>finally</c> of the work-item
        /// handler and the three CommandInvoker brackets). Never throws; on failure the previous stamp stays.
        /// </summary>
        internal static void MarkHarnessActivity()
        {
            try
            {
                var now = TickSource();

                long inputBase = -1;
                try
                {
                    var tick = InputClockSource();
                    if (tick.HasValue)
                    {
                        inputBase = tick.Value;
                    }
                }
                catch
                {
                    // fail open for the input rule: no input stamp -> the rule is skipped
                }

                Interlocked.Exchange(ref _lastActivityInputBase, inputBase);
                Interlocked.Exchange(ref _lastActivity, (long)now);
            }
            catch
            {
                // a stamp must never throw into a UI-thread finally
            }
        }

        /// <summary>
        /// Whether a human-only, privilege-raising command may proceed. On refusal sets
        /// <paramref name="reason"/> to a constant, writes one SECURITY line and returns false; on allow sets
        /// it to <see cref="string.Empty"/>. Never throws: an internal failure refuses ("internal error").
        /// <paramref name="commandName"/> is a literal from the caller, never request data.
        /// </summary>
        internal static bool TryAllow(string commandName, bool commandDataPresent, bool harnessBusy, out string reason)
        {
            try
            {
                reason = Decide(commandDataPresent, harnessBusy);
                if (reason.Length == 0)
                {
                    return true;
                }
            }
            catch
            {
                reason = ReasonInternalError;
            }

            Refuse(commandName, reason);
            return false;
        }

        // First matching rule refuses; string.Empty means allow. May throw (TryAllow turns that into a refusal).
        private static string Decide(bool commandDataPresent, bool harnessBusy)
        {
            if (!commandDataPresent)
            {
                return ReasonNoCommandData;
            }

            if (harnessBusy)
            {
                return ReasonBusy;
            }

            var last = Interlocked.Read(ref _lastActivity);
            if (last < 0)
            {
                // A fresh session: no harness activity yet, so a human click is allowed.
                return string.Empty;
            }

            // Wrap-safe: unsigned modular subtraction read as signed. A negative age (clock stepped back)
            // refuses, never allows.
            var age = unchecked((int)(TickSource() - (uint)last));
            if (age < 0 || age < MinQuietMs)
            {
                return ReasonWithinWindow;
            }

            var inputBase = Interlocked.Read(ref _lastActivityInputBase);
            uint? input = null;
            if (inputBase >= 0)
            {
                try
                {
                    input = LastInputSource();
                }
                catch
                {
                    input = null;
                }
            }

            if (inputBase < 0 || !input.HasValue)
            {
                LogInputUnavailableOnce();
            }
            else if (unchecked((int)(input.Value - (uint)inputBase)) <= 0)
            {
                // The last system input is not strictly after the last harness activity.
                return ReasonNoInput;
            }

            return string.Empty;
        }

        private static void LogInputUnavailableOnce()
        {
            if (Interlocked.Exchange(ref _inputUnavailableLogged, 1) != 0)
            {
                return;
            }

            try
            {
                InfoLog(InputUnavailableMessage);
            }
            catch
            {
                // logging must never throw
            }
        }

        private static void Refuse(string commandName, string reason)
        {
            try
            {
                ErrorLog("SECURITY: refused human-only command '" + commandName + "': " + reason + "; gate and guard unchanged.");
            }
            catch
            {
                // logging must never throw
            }
        }

        /// <summary>Tests only: no activity stamp, real seams, the INFO-once flag cleared.</summary>
        internal static void ResetForTests()
        {
            Interlocked.Exchange(ref _lastActivity, -1);
            Interlocked.Exchange(ref _lastActivityInputBase, -1);
            Interlocked.Exchange(ref _inputUnavailableLogged, 0);
            TickSource = () => unchecked((uint)Environment.TickCount);
            InputClockSource = NativeInput.TickCount;
            LastInputSource = NativeInput.LastInputTick;
            ErrorLog = message => ShimLog.Error(message);
            InfoLog = message => ShimLog.Info(message);
        }

        // user32/kernel32 are OS libraries: no PackageReference, nothing copied into bin (the shim stays
        // zero-dependency). Both calls fail open: any failure yields null and the input rule is skipped.
        private static class NativeInput
        {
            [StructLayout(LayoutKind.Sequential)]
            private struct LASTINPUTINFO
            {
                public uint cbSize;
                public uint dwTime;
            }

            [DllImport("user32.dll", SetLastError = true)]
            private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

            // DWORD GetTickCount(); (learn.microsoft.com sysinfoapi/nf-sysinfoapi-gettickcount; RS-15)
            [DllImport("kernel32.dll")]
            private static extern uint GetTickCount();

            internal static uint? LastInputTick()
            {
                try
                {
                    var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) };
                    return GetLastInputInfo(ref info) ? (uint?)info.dwTime : null;
                }
                catch
                {
                    return null;
                }
            }

            internal static uint? TickCount()
            {
                try
                {
                    return GetTickCount();
                }
                catch
                {
                    return null;
                }
            }
        }
    }
}
