using Autodesk.Revit.UI;

namespace RvtDevHarness.Core.Viz
{
    /// <summary>
    /// Constructs the Revit-typed session, the same seam as <c>DocSessionFactory</c>: this file and
    /// <c>RevitVizSession.cs</c> are not compiled into the Revit-free unit tests, which bring their own.
    /// </summary>
    internal static class VizSessionFactory
    {
        internal static IVizSession Create(object uiApp) => new RevitVizSession((UIApplication)uiApp);
    }
}
