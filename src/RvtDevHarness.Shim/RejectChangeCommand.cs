using System;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The human's "Reject Change" ribbon button (change-preview design §7). Withdraws the pending set
    /// without replaying anything: nothing was ever applied to the document, so this only forgets the
    /// retained bytes and takes the overlay down. No dialogs; the outcome is the log plus the ribbon text.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class RejectChangeCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            try
            {
                var store = PendingChangeState.Store;

                if (!store.TryBeginAccept(out var option) || option == null)
                {
                    message = "Reject: nothing is pending (state=" + store.State + ").";
                    PreviewRibbon.SafeInfo("RejectChangeCommand: nothing pending (state=" + store.State + ").");
                    return Result.Cancelled;
                }

                store.Resolve(PendingChangeStates.Rejected, null);
                PreviewRibbon.ClearOverlayAndRefresh(commandData.Application);

                message = "Change rejected: '" + option.Label + "' was discarded. Nothing was applied.";
                PreviewRibbon.SafeInfo("RejectChangeCommand: rejected option '" + option.Label + "' (" + option.Id + ").");
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = "Reject failed: " + ex.Message;
                PreviewRibbon.SafeError("RejectChangeCommand: unexpected failure.", ex);
                return Result.Cancelled;
            }
        }
    }

    /// <summary>
    /// The bits the Reject / Prev / Next ribbon commands share: guarded logging and the "overlay, view,
    /// ribbon" refresh sequence <see cref="KernelServices"/> runs after a preview transition. Every member
    /// swallows its own failures — a cosmetic refresh must never fail a human's click, and there is no
    /// dialog to report it in.
    /// </summary>
    internal static class PreviewRibbon
    {
        /// <summary>Takes the overlay down, redraws the active view and relabels the buttons.</summary>
        internal static void ClearOverlayAndRefresh(UIApplication? uiApp)
        {
            try
            {
                PreviewOverlayState.Store.Clear();
            }
            catch (Exception ex)
            {
                SafeError("Preview ribbon: clearing the overlay failed.", ex);
            }

            RefreshActiveView(uiApp);
            RefreshRibbon();
        }

        /// <summary>Shows <paramref name="mesh"/> (null draws nothing), redraws the active view and relabels the buttons.</summary>
        internal static void ShowOverlayAndRefresh(UIApplication? uiApp, PreviewMesh? mesh)
        {
            try
            {
                PreviewOverlayState.Store.Set(mesh);
            }
            catch (Exception ex)
            {
                SafeError("Preview ribbon: setting the overlay mesh failed.", ex);
            }

            RefreshActiveView(uiApp);
            RefreshRibbon();
        }

        internal static void RefreshActiveView(UIApplication? uiApp)
        {
            try
            {
                uiApp?.ActiveUIDocument?.RefreshActiveView();
            }
            catch (Exception ex)
            {
                SafeError("Preview ribbon: RefreshActiveView failed; the overlay may not redraw until the next view change.", ex);
            }
        }

        internal static void RefreshRibbon()
        {
            try
            {
                RibbonState.Refresh();
            }
            catch (Exception ex)
            {
                SafeError("Preview ribbon: refreshing the ribbon failed; the button labels may be stale.", ex);
            }
        }

        internal static void SafeInfo(string message)
        {
            try { ShimLog.Info(message); } catch { /* logging must never break a ribbon click */ }
        }

        internal static void SafeError(string message, Exception? ex)
        {
            try { ShimLog.Error(message, ex); } catch { /* logging must never break a ribbon click */ }
        }
    }
}
