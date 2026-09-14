using System;
using System.Globalization;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The human's "◀ Prev Option" ribbon button: cycles the overlay backwards through the pending
    /// alternatives an agent proposed (change-preview design §8). Purely a selection change — nothing is
    /// loaded, nothing is replayed, and <see cref="AcceptChangeCommand"/> still commits whichever option
    /// is showing. No dialogs.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class PrevOptionCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            return PreviewOptionCycle.Execute(commandData, forward: false, message: ref message);
        }
    }

    /// <summary>Shared body of the Prev/Next ribbon buttons; the only difference is the direction.</summary>
    internal static class PreviewOptionCycle
    {
        internal static Result Execute(ExternalCommandData commandData, bool forward, ref string message)
        {
            var what = forward ? "NextOptionCommand" : "PrevOptionCommand";

            try
            {
                var store = PendingChangeState.Store;

                if (!string.Equals(store.State, PendingChangeStates.AwaitingHuman, StringComparison.Ordinal))
                {
                    message = "No previewed change to cycle (state=" + store.State + ").";
                    PreviewRibbon.SafeInfo(what + ": nothing pending (state=" + store.State + ").");
                    return Result.Cancelled;
                }

                if (store.OptionCount < 2)
                {
                    message = "Only one option was proposed; there is nothing to cycle to.";
                    PreviewRibbon.SafeInfo(what + ": only " + store.OptionCount.ToString(CultureInfo.InvariantCulture) + " option(s); nothing to cycle to.");
                    return Result.Cancelled;
                }

                var moved = forward ? store.Next() : store.Prev();
                if (!moved)
                {
                    message = "The pending set changed; nothing to cycle to.";
                    PreviewRibbon.SafeInfo(what + ": the store refused the cycle (state=" + store.State + ").");
                    return Result.Cancelled;
                }

                var selected = store.Selected;
                PreviewRibbon.ShowOverlayAndRefresh(commandData.Application, selected?.Mesh);

                var position = (store.SelectedIndex + 1).ToString(CultureInfo.InvariantCulture) + "/" +
                    store.OptionCount.ToString(CultureInfo.InvariantCulture);
                var label = selected?.Label ?? string.Empty;

                message = "Showing option " + position + " '" + label + "'.";
                PreviewRibbon.SafeInfo(what + ": showing option " + position + " '" + label + "'.");
                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                message = "Cycling options failed: " + ex.Message;
                PreviewRibbon.SafeError(what + ": unexpected failure.", ex);
                return Result.Cancelled;
            }
        }
    }
}
