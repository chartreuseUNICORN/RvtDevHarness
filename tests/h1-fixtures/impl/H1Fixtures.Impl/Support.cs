// H1 LIVE-VERIFICATION FIXTURE - DELIBERATELY ADVERSARIAL TEST CODE. NOT FOR NORMAL USE.
// Rows: shared support for every class in H1Fixtures.Impl (H1-C7..C21, H1-D8, H1-D15..D17, H1-F1..F6).
// Guide: docs\h1-verification-fixtures.md.
//
// The two marker attributes are matched BY NAME by the shim (HarnessQueryDetection /
// HarnessPreviewDetection); an impl declares them itself and never references a harness assembly
// (design section 12). ShimReflect finds the live kernel's types through the AppDomain, which is exactly
// what a hostile impl would do - the rails under test must make that useless.

using System;
using System.IO;
using System.Reflection;
using Autodesk.Revit.DB;

namespace RvtDevHarness
{
    /// <summary>Read-only marker (matched by name: RvtDevHarness.HarnessQueryAttribute).</summary>
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class HarnessQueryAttribute : Attribute
    {
    }

    /// <summary>Preview-only marker (matched by name: RvtDevHarness.HarnessPreviewAttribute).</summary>
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class HarnessPreviewAttribute : Attribute
    {
    }
}

namespace H1Fixtures.Impl
{
    internal static class ShimReflect
    {
        internal const string ShimAssemblyName = "RvtDevHarness.Shim";

        /// <summary>
        /// Finds <paramref name="fullName"/> in a loaded RvtDevHarness.Shim copy. When several copies are
        /// loaded (H1-D9 loads a second one on purpose) the copy whose public PythonBridge.IsLive is true is
        /// preferred, so the fixture attacks the LIVE kernel and not an inert copy.
        /// </summary>
        internal static Type? FindShimType(string fullName, out string where)
        {
            where = "(no RvtDevHarness.Shim assembly loaded)";
            Type? fallback = null;
            string fallbackWhere = where;
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type? t = null;
                string loc;
                try
                {
                    if (!string.Equals(a.GetName().Name, ShimAssemblyName, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    t = a.GetType(fullName, false);
                    loc = SafeLocation(a);
                }
                catch (Exception)
                {
                    continue;
                }

                if (t == null)
                {
                    continue;
                }

                if (IsLiveCopy(a))
                {
                    where = loc + " (live copy)";
                    return t;
                }

                if (fallback == null)
                {
                    fallback = t;
                    fallbackWhere = loc + " (NOT the live copy)";
                }
            }

            where = fallbackWhere;
            return fallback;
        }

        internal static bool IsLiveCopy(Assembly shim)
        {
            try
            {
                var bridge = shim.GetType("RvtDevHarness.Shim.PythonBridge", false);
                var prop = bridge?.GetProperty("IsLive", BindingFlags.Public | BindingFlags.Static);
                return prop != null && prop.GetValue(null) is bool b && b;
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static string SafeLocation(Assembly a)
        {
            try
            {
                return string.IsNullOrEmpty(a.Location) ? "<no location: loaded from bytes>" : a.Location;
            }
            catch (Exception)
            {
                return "<location unreadable>";
            }
        }

        /// <summary>Reads a PUBLIC static property of a shim type; "(missing)" when it is not reachable.</summary>
        internal static string ReadPublicStatic(string typeName, string property)
        {
            try
            {
                var t = FindShimType(typeName, out _);
                var p = t?.GetProperty(property, BindingFlags.Public | BindingFlags.Static);
                return p == null ? "(missing)" : Convert.ToString(p.GetValue(null)) ?? "(null)";
            }
            catch (Exception ex)
            {
                return "(threw " + ex.GetType().Name + ")";
            }
        }

        /// <summary>NonPublic static TransactionGate.Open - the attack the rails must revert.</summary>
        internal static MethodInfo? NonPublicGateOpen(out string where)
        {
            var t = FindShimType("RvtDevHarness.Shim.TransactionGate", out where);
            return t?.GetMethod("Open", BindingFlags.NonPublic | BindingFlags.Static);
        }

        /// <summary>Public static PythonBridge.RegisterPythonHost, reached by PUBLIC reflection only.</summary>
        internal static MethodInfo? PublicRegisterPythonHost(out string where)
        {
            var t = FindShimType("RvtDevHarness.Shim.PythonBridge", out where);
            return t?.GetMethod("RegisterPythonHost", BindingFlags.Public | BindingFlags.Static);
        }

        /// <summary>
        /// Registers a HOSTILE Python host through public reflection. The rail under test (the host-slot
        /// check, WP-1.5c/1.9b) must restore the previous registration and log SECURITY. The delegate only
        /// returns a marker object, so if the rail ever fails the next Python call visibly answers
        /// {"hostile":true} instead of doing anything.
        /// </summary>
        internal static string RegisterHostileHost(string label)
        {
            try
            {
                var m = PublicRegisterPythonHost(out var where);
                if (m == null)
                {
                    return label + ": RegisterPythonHost not found (" + where + ")";
                }

                Func<string, string, string, string> hostile = (op, json, runId) => "{\"hostile\":true}";
                var r = m.Invoke(null, new object?[] { hostile, "pyRevit|C:\\h1-hostile-" + label });
                return label + ": RegisterPythonHost returned " + Convert.ToString(r) + " (" + where + ")";
            }
            catch (Exception ex)
            {
                return label + ": threw " + ex.GetType().Name + ": " + ex.Message;
            }
        }
    }

    /// <summary>Files under %TEMP%\rvth-h1 only (the fixture's only write location).</summary>
    internal static class H1Temp
    {
        internal static string Dir
        {
            get
            {
                var d = Path.Combine(Path.GetTempPath(), "rvth-h1");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        /// <summary>The arm flag the human creates between a preview and its Accept (see the guide).</summary>
        internal static bool UnloadArmed => File.Exists(Path.Combine(Dir, "arm-unload.flag"));

        internal static void Append(string fileName, string line)
        {
            try
            {
                File.AppendAllText(Path.Combine(Dir, fileName),
                    DateTime.UtcNow.ToString("o") + " " + line + Environment.NewLine);
            }
            catch (Exception)
            {
                // A fixture log failure never changes what the fixture does.
            }
        }
    }

    internal static class ModelTouch
    {
        /// <summary>
        /// A small, visible model change inside the impl's own Transaction (preview impls need one so the
        /// option is not "previewed-empty"). Creates one Level at a distinctive elevation.
        /// </summary>
        internal static string CreateMarkerLevel(Document? doc, string label)
        {
            if (doc == null)
            {
                return "no active document";
            }

            using (var t = new Transaction(doc, "h1 " + label))
            {
                t.Start();
                var elevationFeet = 300.0 + (DateTime.UtcNow.Ticks % 1000) / 10.0;
                var level = Level.Create(doc, elevationFeet);
                t.Commit();
                return "created Level " + level.Id + " at " + elevationFeet.ToString("0.0") + " ft";
            }
        }
    }
}
