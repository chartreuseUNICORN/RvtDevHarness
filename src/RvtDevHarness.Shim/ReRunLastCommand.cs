using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The shim's one-button "Re-run last" ribbon command (design §4). Manifest-loaded (it lives in the
    /// never-reloadable shim), it reads the CLI-written <c>%LOCALAPPDATA%\RvtDevHarness\last-run.json</c>
    /// and hot-loads + invokes that command on the current, valid API context. Because it already has a
    /// real <see cref="ExternalCommandData"/>, it passes it straight through — no reflection-construct.
    /// No dialogs ever; everything is logged. Revit shows a non-empty <c>message</c> in a modal dialog when
    /// Execute returns Cancelled or Failed (H1.5-1), so every non-Succeeded return leaves <c>message</c>
    /// EMPTY and its reason goes to the shim log only; a Succeeded run may still hand Revit its message.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class ReRunLastCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                var lastRunPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "RvtDevHarness",
                    "last-run.json");

                if (!File.Exists(lastRunPath))
                {
                    ShimLog.Info($"ReRunLastCommand: no last-run.json at {lastRunPath} (run a command via the rvtharness CLI first).");
                    message = string.Empty;
                    return Result.Cancelled;
                }

                string assemblyPath;
                string fullClassName;
                try
                {
                    var raw = JsonCodec.Parse(File.ReadAllText(lastRunPath)) as Dictionary<string, object?>;
                    assemblyPath = ReadString(raw, "assemblyPath");
                    fullClassName = ReadString(raw, "fullClassName");
                }
                catch (Exception ex)
                {
                    ShimLog.Error($"ReRunLastCommand: failed to parse {lastRunPath}.", ex);
                    message = string.Empty;
                    return Result.Failed;
                }

                if (string.IsNullOrEmpty(assemblyPath) || string.IsNullOrEmpty(fullClassName))
                {
                    ShimLog.Info($"ReRunLastCommand: {lastRunPath} is missing assemblyPath or fullClassName.");
                    message = string.Empty;
                    return Result.Cancelled;
                }

                ShimLog.Info($"ReRunLastCommand: re-running {fullClassName} from {assemblyPath}.");

                // The unload can run impl code (AssemblyLoadContext.Unloading, finalizers) after Invoke's own
                // bracket restored the rails, so it is disposed inside a bracket of its own (WP-1.4e) rather
                // than by a `using` that would dispose after the return expressions, outside any bracket.
                var approval = StartupApprovalRail.Capture();
                var loaded = ImplLoader.Load(assemblyPath, (m, ex) => ShimLog.Error(m, ex));
                InvokeOutcome outcome;
                bool unloadTampered;
                try
                {
                    try
                    {
                        outcome = CommandInvoker.Invoke(loaded.LoadedAssembly, fullClassName, commandData.Application, commandData);
                    }
                    finally
                    {
                        unloadTampered = RailSnapshot.DisposeBracketed(loaded, fullClassName + " (unload)");

                        // On R25 the impl's Unloading handler runs inside that dispose, after Invoke's own stamp.
                        HumanCommandContext.MarkHarnessActivity();
                    }
                }
                finally
                {
                    StartupApprovalRail.RemoveIfChanged(approval, fullClassName);
                }

                if (unloadTampered)
                {
                    var parts = RailTamper.ToErrorParts(fullClassName, outcome.Success, outcome.Message, outcome.Stack);
                    ShimLog.Error($"ReRunLastCommand: {fullClassName} failed: [{RailTamper.ErrorCode}] {parts.Message}");
                    message = string.Empty;
                    return Result.Failed;
                }

                if (outcome.Success)
                {
                    ShimLog.Info($"ReRunLastCommand: {fullClassName} -> {outcome.RevitResultName} ({outcome.DurationMs}ms).");
                    var raw = outcome.RawResult ?? Result.Succeeded;
                    if (raw != Result.Succeeded)
                    {
                        // The impl's own Cancelled/Failed message would reach a Revit modal: log it instead.
                        ShimLog.Info($"ReRunLastCommand: {fullClassName} message (withheld from Revit): {outcome.Message}");
                        message = string.Empty;
                        return raw;
                    }

                    message = outcome.Message;
                    return Result.Succeeded;
                }

                ShimLog.Error($"ReRunLastCommand: {fullClassName} failed: [{outcome.ErrorCode}] {outcome.Message}");
                message = string.Empty;
                return Result.Failed;
            }
            catch (Exception ex)
            {
                try { ShimLog.Error("ReRunLastCommand: unexpected failure.", ex); } catch { /* ignore */ }
                message = string.Empty;
                return Result.Failed;
            }
        }

        private static string ReadString(Dictionary<string, object?>? raw, string key)
        {
            if (raw != null && raw.TryGetValue(key, out var value) && value is string s)
            {
                return s;
            }
            return string.Empty;
        }
    }
}
