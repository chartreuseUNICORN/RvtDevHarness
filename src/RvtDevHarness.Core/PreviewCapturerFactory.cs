using RvtDevHarness.Protocol;

namespace RvtDevHarness.Core
{
    /// <summary>
    /// The one place the Revit-typed <see cref="ChangeSetCapture"/> is constructed.
    ///
    /// This exists as a seam, not as indirection for its own sake: <see cref="PreviewHandler"/> is
    /// link-compiled into the Revit-free unit test project (the pattern every Revit-free core/shim source
    /// already follows), and a <c>new ChangeSetCapture()</c> inside it would drag <c>Autodesk.Revit.DB</c>
    /// into a project that has no Revit reference. <c>ChangeSetCapture.cs</c> and this file are therefore
    /// the only core sources NOT linked there; the test project compiles its own Revit-free stand-in of
    /// this type instead, so the handler's routing and shaping stay dogfooded without Revit.
    /// </summary>
    internal static class PreviewCapturerFactory
    {
        /// <summary>A fresh capturer for one preview. Never shared: it accumulates one dry run's state.</summary>
        internal static IPreviewCapturer Create() => new ChangeSetCapture();
    }
}
