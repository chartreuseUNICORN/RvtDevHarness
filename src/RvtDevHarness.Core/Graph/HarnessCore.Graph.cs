using RvtDevHarness.Core.Graph;

namespace RvtDevHarness.Core
{
    // The Revit-facing half of HarnessCore's graph wiring (WP-KG.6b). Compiled ONLY into Core: it names GraphExtractor
    // and GraphAppEventSink, which name Autodesk types, so the unit tests link HarnessCore.cs without this part and the
    // partial call erases there. Constructing either object touches no Revit API and does no I/O, so this is safe inside
    // Start (which runs before any UIApplication exists on the autoload path).
    public sealed partial class HarnessCore
    {
        partial void AttachRevitGraph(GraphOps graph, SwitchableAppEventSink slot)
        {
            graph.Source = new GraphExtractor();
            slot.Target = new GraphAppEventSink(new GraphChangeRelay(graph));
        }
    }
}
