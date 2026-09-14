using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The human's "Next ▶ Option" ribbon button: cycles the overlay forwards through the pending
    /// alternatives an agent proposed (change-preview design §8). See <see cref="PreviewOptionCycle"/>
    /// for the shared body; <see cref="AcceptChangeCommand"/> commits whichever option is showing.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class NextOptionCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            return PreviewOptionCycle.Execute(commandData, forward: true, message: ref message);
        }
    }
}
