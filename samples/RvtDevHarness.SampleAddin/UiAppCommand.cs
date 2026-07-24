using Autodesk.Revit.UI;

namespace RvtDevHarness.SampleAddin
{
    /// <summary>
    /// Duck-typed fallback contract (revit-hot-reload-design.md §9): when the shim's probe finds it
    /// cannot reflection-construct an <see cref="ExternalCommandData"/> (e.g. an unverified Revit
    /// version), the handler falls back to invoking a type exposing this exact signature directly.
    /// Deliberately NOT an <see cref="IExternalCommand"/>.
    /// </summary>
    public class UiAppCommand
    {
        public string Execute(UIApplication uiApplication)
        {
            var documentTitle = uiApplication.ActiveUIDocument?.Document?.Title ?? "no document";
            return $"UiAppCommand executed (document: {documentTitle})";
        }
    }
}
