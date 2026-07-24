using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RvtDevHarness.SampleAddin
{
    /// <summary>Always throws — exercises the harness's exception -&gt; result-payload path.</summary>
    [Transaction(TransactionMode.Manual)]
    public class ThrowCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            throw new InvalidOperationException("Intentional test exception from ThrowCommand");
        }
    }
}
