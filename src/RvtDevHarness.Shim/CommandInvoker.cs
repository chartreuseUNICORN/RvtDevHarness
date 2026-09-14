using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The outcome of a single <see cref="CommandInvoker.Invoke"/>. On success carries the Revit
    /// <see cref="Autodesk.Revit.UI.Result"/> and message; on failure carries a protocol error code +
    /// message + stack. The caller (handler / ribbon) maps this to the wire response or a command Result.
    /// </summary>
    public sealed class InvokeOutcome
    {
        public bool Success { get; set; }

        /// <summary>Protocol error code (RvtDevHarness.Protocol.ErrorCodes) when <see cref="Success"/> is false; null otherwise.</summary>
        public string? ErrorCode { get; set; }

        public string RevitResultName { get; set; } = string.Empty;

        /// <summary>The raw Revit Result, for callers (e.g. the ribbon) that must return it directly; null on error/duck-typed.</summary>
        public Result? RawResult { get; set; }

        public string Message { get; set; } = string.Empty;
        public string? Stamp { get; set; }
        public string? Stack { get; set; }
        public long DurationMs { get; set; }

        public static InvokeOutcome Error(string code, string message, string? stack = null, string? stamp = null)
            => new InvokeOutcome { Success = false, ErrorCode = code, Message = message, Stack = stack, Stamp = stamp };
    }

    /// <summary>
    /// Reflects over a hot-loaded assembly to find and run a command type. Supports the standard
    /// <see cref="IExternalCommand"/> path (reflection-constructing an <see cref="ExternalCommandData"/>
    /// when one is not supplied — design §9) and the duck-typed <c>Execute(UIApplication)</c> fallback.
    ///
    /// It is also the single enforcement point every transport shares, and it applies three controls in
    /// this order, all decided on the resolved TYPE and never on the request's op string:
    ///   1. the transaction gate — an unmarked type with the gate closed is never constructed at all;
    ///   2. the query sandbox (<see cref="QuerySandbox"/>) — a <c>[RvtDevHarness.HarnessQuery]</c> type
    ///      running on the gate-exempt path with the gate closed runs inside a Revit transaction that is
    ///      always rolled back, so the caller's self-declared "read-only" claim is enforced by Revit
    ///      rather than trusted;
    ///   3. the tamper rail (<see cref="RailSnapshot"/>) — the gate and the save/sync guard are snapshotted
    ///      before the hot-loaded type runs and restored afterwards if it changed either.
    /// </summary>
    public static class CommandInvoker
    {
        private const int MaxTypeNamesInMessage = 30;

        /// <summary>
        /// Finds <paramref name="fullClassName"/> in <paramref name="assembly"/> and invokes it against
        /// <paramref name="uiApp"/>. When <paramref name="suppliedCommandData"/> is provided (the ribbon
        /// path has a real one) it is used directly; otherwise an <see cref="ExternalCommandData"/> is
        /// reflection-constructed. Never throws — all failures become an error <see cref="InvokeOutcome"/>.
        ///
        /// <paramref name="formatReturned"/> formats the value a duck-typed <c>Execute(UIApplication)</c>
        /// returned; null (the default, and what every in-shim caller passes) means
        /// <see cref="ResultSerializer.ToMessage"/>. A supplied formatter is called at exactly the same
        /// point — inside the rail-snapshot bracket, before the caller disposes the impl — and is wrapped
        /// so a throwing formatter degrades to a message instead of failing the invocation. It MUST be
        /// pure and retain nothing: the object graph it walks belongs to the impl's load context, and
        /// keeping a reference to any part of it pins that context.
        /// </summary>
        public static InvokeOutcome Invoke(
            Assembly assembly,
            string fullClassName,
            UIApplication uiApp,
            ExternalCommandData? suppliedCommandData,
            Func<object?, string>? formatReturned = null)
        {
            var stamp = BuildStamp.TryReadAssemblyMetadata(assembly);

            Type? type;
            try
            {
                type = assembly.GetType(fullClassName);
            }
            catch (Exception ex)
            {
                return InvokeOutcome.Error(ErrorCodes.Exception, "Failed to resolve type '" + fullClassName + "': " + ex.Message, ex.ToString(), stamp);
            }

            if (type == null)
            {
                return InvokeOutcome.Error(
                    ErrorCodes.TypeNotFound,
                    "Type '" + fullClassName + "' not found in assembly. Available public types: " + DescribePublicTypes(assembly),
                    stamp: stamp);
            }

            // Both safety rails are read ONCE here, before anything from the hot-loaded assembly is
            // touched, and the same reading drives every decision below. It is also the "before"
            // half of the tamper check restored in the finally (design sections 2-3).
            var rails = RailSnapshot.Capture();
            var isQuery = HarnessQueryDetection.IsQueryType(type);

            // THE transaction gate (design section 2). One decision point for every transport, made on the
            // resolved TYPE - never on the request's op string - so a mislabeled "query" request cannot
            // buy an exemption. Fails closed: unmarked type + closed gate => nothing from the hot-loaded
            // assembly is constructed or executed.
            if (!isQuery && !rails.GateOpen)
            {
                return InvokeOutcome.Error(
                    ErrorCodes.GateClosed,
                    "Transaction gate is closed: '" + fullClassName + "' is not marked [RvtDevHarness.HarnessQuery] and may modify the model. " +
                    "Ask the human to click 'Open Gate' on the RvtDevHarness ribbon, then retry.",
                    stamp: stamp);
            }

            try
            {
                // A query's read-only marker is self-declared by the caller, so with the gate CLOSED the
                // exemption is backed by a Revit-enforced, always-rolled-back transaction rather than by
                // trust (QuerySandbox). With the gate OPEN a human has permitted mutation, so the
                // invocation runs unsandboxed exactly as before.
                if (isQuery && !rails.GateOpen)
                {
                    return QuerySandbox.Run(
                        uiApp, fullClassName, stamp,
                        () => InvokeResolvedType(type, fullClassName, uiApp, suppliedCommandData, stamp, formatReturned));
                }

                return InvokeResolvedType(type, fullClassName, uiApp, suppliedCommandData, stamp, formatReturned);
            }
            catch (Exception ex)
            {
                var unwrapped = Unwrap(ex);
                return InvokeOutcome.Error(ErrorCodes.Exception, unwrapped.Message, unwrapped.ToString(), stamp);
            }
            finally
            {
                // Tamper check: hot-loaded code can reflect into this assembly and lift either rail for
                // the rest of the session. Anything it changed is put back and logged at Error.
                RailSnapshot.RestoreIfChanged(rails, fullClassName);
            }
        }

        /// <summary>
        /// Constructs and runs the already gate-checked <paramref name="type"/>: the IExternalCommand path
        /// first (with the duck-typed fallback when ExternalCommandData cannot be built), else duck-typed
        /// only. Throws on failure inside the command; the caller owns the try/catch.
        /// </summary>
        private static InvokeOutcome InvokeResolvedType(
            Type type,
            string fullClassName,
            UIApplication uiApp,
            ExternalCommandData? suppliedCommandData,
            string? stamp,
            Func<object?, string>? formatReturned)
        {
            if (typeof(IExternalCommand).IsAssignableFrom(type))
            {
                var externalCommandOutcome = TryRunExternalCommand(type, uiApp, suppliedCommandData, stamp, out var commandDataFailure);
                if (externalCommandOutcome != null)
                {
                    return externalCommandOutcome;
                }

                // ExternalCommandData could not be built (probe-false / newer Revit). Fall back to
                // duck-typed Execute(UIApplication) if the type offers it; else report not-a-command.
                var duck = TryRunDuckTyped(type, uiApp, stamp, formatReturned);
                if (duck != null)
                {
                    return duck;
                }

                return InvokeOutcome.Error(
                    ErrorCodes.NotACommand,
                    "'" + fullClassName + "' is an IExternalCommand but ExternalCommandData could not be constructed (" +
                    (commandDataFailure ?? "unknown") + ") and it exposes no Execute(UIApplication) fallback.",
                    stamp: stamp);
            }

            var duckOnly = TryRunDuckTyped(type, uiApp, stamp, formatReturned);
            if (duckOnly != null)
            {
                return duckOnly;
            }

            return InvokeOutcome.Error(
                ErrorCodes.NotACommand,
                "'" + fullClassName + "' is neither an IExternalCommand nor exposes a public Execute(UIApplication) method.",
                stamp: stamp);
        }

        /// <summary>
        /// Runs the IExternalCommand path. Returns the outcome, or null if an ExternalCommandData was needed
        /// but could not be built (so the caller can fall through). <paramref name="commandDataFailure"/>
        /// carries the reason when null is returned.
        /// </summary>
        private static InvokeOutcome? TryRunExternalCommand(
            Type type, UIApplication uiApp, ExternalCommandData? suppliedCommandData, string? stamp, out string? commandDataFailure)
        {
            commandDataFailure = null;

            var data = suppliedCommandData;
            if (data == null)
            {
                try
                {
                    data = (ExternalCommandData)Activator.CreateInstance(typeof(ExternalCommandData), nonPublic: true)!;
                    var applicationProp = typeof(ExternalCommandData).GetProperty("Application");
                    if (applicationProp == null || applicationProp.GetSetMethod(nonPublic: false) == null)
                    {
                        commandDataFailure = "no public Application setter";
                        return null;
                    }
                    applicationProp.SetValue(data, uiApp);
                }
                catch (Exception ex)
                {
                    commandDataFailure = Unwrap(ex).Message;
                    return null;
                }
            }

            var instance = (IExternalCommand)Activator.CreateInstance(type)!;
            var message = string.Empty;
            var sw = Stopwatch.StartNew();
            var result = instance.Execute(data, ref message, new ElementSet());
            sw.Stop();

            return new InvokeOutcome
            {
                Success = true,
                RevitResultName = result.ToString(),
                RawResult = result,
                Message = message ?? string.Empty,
                Stamp = stamp,
                DurationMs = sw.ElapsedMilliseconds,
            };
        }

        /// <summary>Runs the duck-typed <c>Execute(UIApplication)</c> path; null if the type has no such public instance method.</summary>
        private static InvokeOutcome? TryRunDuckTyped(Type type, UIApplication uiApp, string? stamp, Func<object?, string>? formatReturned)
        {
            var method = type.GetMethod(
                "Execute",
                BindingFlags.Public | BindingFlags.Instance,
                binder: null,
                types: new[] { typeof(UIApplication) },
                modifiers: null);

            if (method == null)
            {
                return null;
            }

            var instance = Activator.CreateInstance(type);
            var sw = Stopwatch.StartNew();
            var returned = method.Invoke(instance, new object[] { uiApp });
            sw.Stop();

            return new InvokeOutcome
            {
                Success = true,
                RevitResultName = Result.Succeeded.ToString(),
                RawResult = Result.Succeeded,
                Message = formatReturned == null ? ResultSerializer.ToMessage(returned) : Guarded(formatReturned, returned),
                Stamp = stamp,
                DurationMs = sw.ElapsedMilliseconds,
            };
        }

        /// <summary>
        /// Applies a caller-supplied result formatter. The formatter is not shim code (it comes from the
        /// harness core), so a throw must not turn a successful invocation into a failure, and must not
        /// escape into the rail-restore path: it degrades to a message instead. Never throws.
        /// </summary>
        private static string Guarded(Func<object?, string> formatReturned, object? returned)
        {
            try
            {
                return formatReturned(returned) ?? string.Empty;
            }
            catch (Exception ex)
            {
                return "(result formatter failed: " + ex.Message + ")";
            }
        }

        private static string DescribePublicTypes(Assembly assembly)
        {
            try
            {
                var names = assembly.GetTypes()
                    .Where(t => t.IsPublic)
                    .Select(t => t.FullName)
                    .Where(n => !string.IsNullOrEmpty(n))
                    .Take(MaxTypeNamesInMessage + 1)
                    .ToList();

                if (names.Count == 0)
                {
                    return "(none)";
                }

                if (names.Count > MaxTypeNamesInMessage)
                {
                    return string.Join(", ", names.Take(MaxTypeNamesInMessage)) + ", ...";
                }
                return string.Join(", ", names);
            }
            catch (Exception ex)
            {
                return "(could not enumerate types: " + ex.Message + ")";
            }
        }

        private static Exception Unwrap(Exception ex)
            => ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
    }
}
