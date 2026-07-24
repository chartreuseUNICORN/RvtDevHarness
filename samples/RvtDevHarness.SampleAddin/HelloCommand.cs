using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RvtDevHarness.SampleAddin
{
    /// <summary>
    /// Simplest hot-load target: greets, naming the active document if one is open. The greeting
    /// text is what we EDIT later to prove hot reload — keep it a single obvious string constant.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class HelloCommand : IExternalCommand
    {
        private const string Greeting = "Hello from SampleAddin v3 — .NET 8 collectible ALC, no Revit restart";

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            var documentTitle = commandData.Application.ActiveUIDocument?.Document?.Title ?? "no document";
            message = $"{Greeting} (document: {documentTitle})";
            return Result.Succeeded;
        }
    }
}
