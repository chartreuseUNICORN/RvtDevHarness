using Autodesk.Revit.UI;

namespace RvtDevHarness.Core.Docs
{
    /// <summary>
    /// The one place the Revit-typed <see cref="RevitDocSession"/> is constructed (same seam as
    /// <c>PreviewCapturerFactory</c>). <see cref="DocOps"/> is link-compiled into the Revit-free unit test project, so
    /// it must never name a Revit type; this file and <c>RevitDocSession.cs</c> are therefore NOT linked there, and
    /// the test project compiles its own stand-in of this type that returns a fake session.
    /// </summary>
    internal static class DocSessionFactory
    {
        /// <summary>
        /// A session for ONE work item. <paramref name="uiApp"/> is the object <c>IHarnessKernel.Dispatch</c> handed
        /// to that work item (a <see cref="UIApplication"/>); the returned session must not outlive the work item.
        /// </summary>
        internal static IDocSession Create(object uiApp) => new RevitDocSession((UIApplication)uiApp);
    }
}
