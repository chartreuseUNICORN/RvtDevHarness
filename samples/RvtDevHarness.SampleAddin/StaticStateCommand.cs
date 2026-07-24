using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RvtDevHarness.SampleAddin
{
    /// <summary>
    /// Static state, incremented per Execute. On .NET 8 a fresh collectible ALC per invocation
    /// resets this to 0 on every hot-load; on net48 the temp-copy load path never unloads, so the
    /// counter accumulates across runs for the whole Revit session (documented in
    /// revit-hot-reload-design.md §7 — hot-loaded code must not rely on this persisting).
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class StaticStateCommand : IExternalCommand
    {
        private static int _counter;

        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            _counter++;
            message = $"counter={_counter}";
            return Result.Succeeded;
        }
    }
}
