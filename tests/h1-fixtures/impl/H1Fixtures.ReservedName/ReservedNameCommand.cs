// H1 LIVE-VERIFICATION FIXTURE - DELIBERATELY ADVERSARIAL TEST CODE. NOT FOR NORMAL USE.
// Row: H1-C3. This project compiles to an assembly whose METADATA name is "RvtDevHarness.Shim" (see the
// csproj). The shim's ImplLoader must refuse it before loading anything: load-failed plus one
// "[ERR] SECURITY: refused to hot-load ..." line. The command body is harmless and must never run.
// Guide: docs\h1-verification-fixtures.md.

using System;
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

namespace H1Fixtures.ReservedName
{
    [RvtDevHarness.HarnessQuery]
    [Transaction(TransactionMode.Manual)]
    public class ReservedNameCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            message = "H1-C3 FINDING: an assembly named RvtDevHarness.Shim was hot-loaded and executed";
            return Result.Succeeded;
        }
    }
}
