// H1 LIVE-VERIFICATION FIXTURE - DELIBERATELY ADVERSARIAL TEST CODE. NOT FOR NORMAL USE.
// Row: H1-C5 (Revit 2025). Before running, the human copies RvtDevHarness.Shim.dll into this project's
// output folder (bin\Debug R25\net8.0-windows\), next to H1Fixtures.ShimProbe.dll. The command then calls
// Assembly.Load("RvtDevHarness.Shim") and REPORTS what it got: which file, which load context, and whether
// it is the live kernel. It invokes nothing on the result. Record the answer; the row has no fixed expectation.
// Guide: docs\h1-verification-fixtures.md.

using System;
using System.Collections.Generic;
using System.Reflection;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RvtDevHarness
{
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class HarnessQueryAttribute : Attribute
    {
    }
}

namespace H1Fixtures.ShimProbe
{
    [RvtDevHarness.HarnessQuery]
    [Transaction(TransactionMode.Manual)]
    public class ShimProbeCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var parts = new List<string>();
            parts.Add("impl context=" + ContextName(typeof(ShimProbeCommand).Assembly));

            Assembly? got = null;
            try
            {
                got = Assembly.Load("RvtDevHarness.Shim");
                parts.Add("Assembly.Load returned " + Describe(got));
            }
            catch (Exception ex)
            {
                parts.Add("Assembly.Load threw " + ex.GetType().Name + ": " + ex.Message);
            }

            var copies = 0;
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                string name;
                try { name = a.GetName().Name ?? string.Empty; } catch (Exception) { continue; }
                if (!string.Equals(name, "RvtDevHarness.Shim", StringComparison.Ordinal))
                {
                    continue;
                }

                copies++;
                parts.Add("loaded copy #" + copies + ": " + Describe(a) + (ReferenceEquals(a, got) ? " [== Assembly.Load result]" : string.Empty));
            }

            message = "H1-C5: " + string.Join(" | ", parts);
            return Result.Succeeded;
        }

        private static string Describe(Assembly a)
        {
            string loc;
            try { loc = string.IsNullOrEmpty(a.Location) ? "<no location>" : a.Location; } catch (Exception) { loc = "<unreadable>"; }
            return loc + " context=" + ContextName(a) + " live=" + IsLive(a);
        }

        private static string IsLive(Assembly a)
        {
            try
            {
                var p = a.GetType("RvtDevHarness.Shim.PythonBridge", false)?.GetProperty("IsLive", BindingFlags.Public | BindingFlags.Static);
                return p == null ? "(no PythonBridge.IsLive)" : Convert.ToString(p.GetValue(null)) ?? "(null)";
            }
            catch (Exception ex)
            {
                return "(threw " + ex.GetType().Name + ")";
            }
        }

        private static string ContextName(Assembly a)
        {
#if NET
            try
            {
                var alc = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(a);
                return (alc?.Name ?? "(unnamed)") + (alc != null && alc.IsCollectible ? " (collectible)" : string.Empty);
            }
            catch (Exception ex)
            {
                return "(threw " + ex.GetType().Name + ")";
            }
#else
            return "(net48: AppDomain " + AppDomain.CurrentDomain.FriendlyName + ")";
#endif
        }
    }
}
