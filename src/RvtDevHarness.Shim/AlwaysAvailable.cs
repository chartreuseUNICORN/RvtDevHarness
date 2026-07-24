using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Availability class for the Re-run last button: enabled even in the zero-document state.
    /// Revit disables IExternalCommand buttons with no document open unless the button declares
    /// an availability class; hot-loaded commands are responsible for their own null-document safety.
    /// </summary>
    public class AlwaysAvailable : IExternalCommandAvailability
    {
        public bool IsCommandAvailable(UIApplication applicationData, CategorySet selectedCategories)
        {
            return true;
        }
    }
}
