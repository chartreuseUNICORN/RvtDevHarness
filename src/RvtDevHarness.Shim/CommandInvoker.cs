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
    /// </summary>
    public static class CommandInvoker
    {
        private const int MaxTypeNamesInMessage = 30;

        /// <summary>
        /// Finds <paramref name="fullClassName"/> in <paramref name="assembly"/> and invokes it against
        /// <paramref name="uiApp"/>. When <paramref name="suppliedCommandData"/> is provided (the ribbon
        /// path has a real one) it is used directly; otherwise an <see cref="ExternalCommandData"/> is
        /// reflection-constructed. Never throws — all failures become an error <see cref="InvokeOutcome"/>.
        /// </summary>
        public static InvokeOutcome Invoke(
            Assembly assembly,
            string fullClassName,
            UIApplication uiApp,
            ExternalCommandData? suppliedCommandData)
        {
            var stamp = ReadStamp(assembly);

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

            var isExternalCommand = typeof(IExternalCommand).IsAssignableFrom(type);

            try
            {
                if (isExternalCommand)
                {
                    var externalCommandOutcome = TryRunExternalCommand(type, uiApp, suppliedCommandData, stamp, out var commandDataFailure);
                    if (externalCommandOutcome != null)
                    {
                        return externalCommandOutcome;
                    }

                    // ExternalCommandData could not be built (probe-false / newer Revit). Fall back to
                    // duck-typed Execute(UIApplication) if the type offers it; else report not-a-command.
                    var duck = TryRunDuckTyped(type, uiApp, stamp);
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

                var duckOnly = TryRunDuckTyped(type, uiApp, stamp);
                if (duckOnly != null)
                {
                    return duckOnly;
                }

                return InvokeOutcome.Error(
                    ErrorCodes.NotACommand,
                    "'" + fullClassName + "' is neither an IExternalCommand nor exposes a public Execute(UIApplication) method.",
                    stamp: stamp);
            }
            catch (Exception ex)
            {
                var unwrapped = Unwrap(ex);
                return InvokeOutcome.Error(ErrorCodes.Exception, unwrapped.Message, unwrapped.ToString(), stamp);
            }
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
        private static InvokeOutcome? TryRunDuckTyped(Type type, UIApplication uiApp, string? stamp)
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
                Message = returned?.ToString() ?? string.Empty,
                Stamp = stamp,
                DurationMs = sw.ElapsedMilliseconds,
            };
        }

        /// <summary>Reads the freshness canary ([AssemblyMetadata("RvtHarness.BuildStamp","...")]) from the loaded assembly; null-safe.</summary>
        private static string? ReadStamp(Assembly assembly)
        {
            try
            {
                foreach (var data in assembly.GetCustomAttributesData())
                {
                    if (data.AttributeType == typeof(System.Reflection.AssemblyMetadataAttribute)
                        && data.ConstructorArguments.Count == 2
                        && data.ConstructorArguments[0].Value as string == BuildStamp.MetadataKey)
                    {
                        return data.ConstructorArguments[1].Value as string;
                    }
                }
            }
            catch
            {
                // Metadata reading is best-effort; a missing/unreadable stamp is reported as null.
            }
            return null;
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
