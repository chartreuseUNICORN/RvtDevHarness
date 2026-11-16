// Wired up in ShimApp.OnStartup (Attach, after PreviewStaleness) and OnShutdown (Detach, before the core is stopped).

using System;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The Revit-side source of the application-event relay (WP-1.6b). Subscribes ONCE, for the whole
    /// session, to <c>DocumentOpened</c>, <c>DocumentClosing</c>, <c>DocumentChanged</c> (on the
    /// <see cref="ControlledApplication"/>) and <c>Idling</c> (on the <see cref="UIControlledApplication"/>),
    /// and forwards each into <see cref="AppEventRelayState.Relay"/>, which owns sink registration,
    /// the per-delivery <c>RailSnapshot</c> bracket and exception isolation.
    ///
    /// <para>Revit's events therefore only ever hold delegates into THIS (kernel) assembly; a hot-loaded
    /// core's sink lives only in the relay, which revokes it on swap, failed start and shutdown.</para>
    ///
    /// <para>What this source deliberately does NOT do: it never cancels an event (no <c>Cancel()</c>, even
    /// on the cancellable <c>DocumentClosing</c>), never asks Revit to raise Idling sooner (the relay must not
    /// change Revit's idle cadence), and hands the relay nothing beyond the sink contract: the document
    /// object for Opened/Closing, the document plus the args object for Changed, nothing for Idle. The
    /// <c>Idling</c> sender (a <c>UIApplication</c>) is not forwarded. The harness's own document changes
    /// (preview dry run, PySandbox rollback and <c>Close(false)</c>, Accept replay) are forwarded like any
    /// other; sinks filter on <c>Operation</c>.</para>
    ///
    /// <para>Same shape as <see cref="PreviewStaleness"/>: attached once from <c>OnStartup</c>, idempotent,
    /// and every handler body is fully guarded, because these run inside Revit's event pipeline and must
    /// never throw. The two subscriptions are independent delegates on the same application.</para>
    /// </summary>
    internal static class AppEventRevitSource
    {
        private static readonly object Gate = new object();

        private static ControlledApplication? _controlled;
        private static UIControlledApplication? _ui;

        // Which subscriptions actually attached (each is attempted independently).
        private static bool _opened, _closing, _changed, _idling;

        /// <summary>Whether the session-long subscription is currently attached. Diagnostics only.</summary>
        internal static bool IsAttached
        {
            get { lock (Gate) { return _controlled != null || _ui != null; } }
        }

        /// <summary>
        /// Subscribes the four events. Idempotent and never throws; each subscription is attempted on its
        /// own, so one failure costs only that event, and the summary line records which attached.
        /// </summary>
        internal static void Attach(UIControlledApplication application)
        {
            try
            {
                if (application == null)
                {
                    SafeLog("AppEventRevitSource.Attach called with a null UIControlledApplication; app events NOT relayed.", null, isError: true);
                    return;
                }

                lock (Gate)
                {
                    if (_controlled != null || _ui != null)
                    {
                        SafeLog("AppEventRevitSource.Attach called again; already attached, ignoring.", null);
                        return;
                    }

                    var controlled = application.ControlledApplication;
                    if (controlled == null)
                    {
                        SafeLog("AppEventRevitSource.Attach found no ControlledApplication; app events NOT relayed.", null, isError: true);
                        return;
                    }

                    try
                    {
                        controlled.DocumentOpened += OnDocumentOpened;
                        _opened = true;
                    }
                    catch (Exception ex)
                    {
                        SafeLog("AppEventRevitSource: subscribing DocumentOpened failed; DocumentOpened NOT relayed.", ex);
                    }

                    try
                    {
                        controlled.DocumentClosing += OnDocumentClosing;
                        _closing = true;
                    }
                    catch (Exception ex)
                    {
                        SafeLog("AppEventRevitSource: subscribing DocumentClosing failed; DocumentClosing NOT relayed.", ex);
                    }

                    try
                    {
                        controlled.DocumentChanged += OnDocumentChanged;
                        _changed = true;
                    }
                    catch (Exception ex)
                    {
                        SafeLog("AppEventRevitSource: subscribing DocumentChanged failed; DocumentChanged NOT relayed.", ex);
                    }

                    try
                    {
                        application.Idling += OnIdling;
                        _idling = true;
                    }
                    catch (Exception ex)
                    {
                        SafeLog("AppEventRevitSource: subscribing Idling failed; Idling NOT relayed.", ex);
                    }

                    _controlled = controlled;
                    _ui = application;

                    SafeLog(
                        "AppEventRevitSource attached: opened=" + _opened + " closing=" + _closing +
                        " changed=" + _changed + " idling=" + _idling + ".",
                        null);
                }
            }
            catch (Exception ex)
            {
                SafeLog("AppEventRevitSource.Attach failed; app events may NOT be relayed.", ex);
            }
        }

        /// <summary>Unsubscribes whatever attached. Idempotent; never throws.</summary>
        internal static void Detach()
        {
            try
            {
                lock (Gate)
                {
                    var controlled = _controlled;
                    var ui = _ui;
                    if (controlled == null && ui == null)
                    {
                        return;
                    }

                    if (_opened && controlled != null)
                    {
                        try
                        {
                            controlled.DocumentOpened -= OnDocumentOpened;
                        }
                        catch (Exception ex)
                        {
                            SafeLog("AppEventRevitSource: unsubscribing DocumentOpened failed.", ex);
                        }
                    }

                    if (_closing && controlled != null)
                    {
                        try
                        {
                            controlled.DocumentClosing -= OnDocumentClosing;
                        }
                        catch (Exception ex)
                        {
                            SafeLog("AppEventRevitSource: unsubscribing DocumentClosing failed.", ex);
                        }
                    }

                    if (_changed && controlled != null)
                    {
                        try
                        {
                            controlled.DocumentChanged -= OnDocumentChanged;
                        }
                        catch (Exception ex)
                        {
                            SafeLog("AppEventRevitSource: unsubscribing DocumentChanged failed.", ex);
                        }
                    }

                    if (_idling && ui != null)
                    {
                        try
                        {
                            ui.Idling -= OnIdling;
                        }
                        catch (Exception ex)
                        {
                            SafeLog("AppEventRevitSource: unsubscribing Idling failed.", ex);
                        }
                    }

                    _opened = _closing = _changed = _idling = false;
                    _controlled = null;
                    _ui = null;

                    SafeLog("AppEventRevitSource detached.", null);
                }
            }
            catch (Exception ex)
            {
                SafeLog("AppEventRevitSource.Detach failed.", ex);
            }
        }

        private static void OnDocumentOpened(object? sender, DocumentOpenedEventArgs e)
        {
            try
            {
                // Raised even when the open failed; the relay drops a null document. Status is not read.
                AppEventRelayState.Relay.RaiseDocumentOpened(e.Document);
            }
            catch (Exception ex)
            {
                SafeLog("AppEventRevitSource: the DocumentOpened handler failed.", ex);
            }
        }

        private static void OnDocumentClosing(object? sender, DocumentClosingEventArgs e)
        {
            try
            {
                // Only the document object is forwarded, never the args: a sink cannot cancel the close.
                AppEventRelayState.Relay.RaiseDocumentClosing(e.Document);
            }
            catch (Exception ex)
            {
                SafeLog("AppEventRevitSource: the DocumentClosing handler failed.", ex);
            }
        }

        private static void OnDocumentChanged(object? sender, DocumentChangedEventArgs e)
        {
            try
            {
                // DocumentChangedEventArgs is not cancellable; the Protocol contract forbids retaining it.
                AppEventRelayState.Relay.RaiseDocumentChanged(e.GetDocument(), e);
            }
            catch (Exception ex)
            {
                SafeLog("AppEventRevitSource: the DocumentChanged handler failed.", ex);
            }
        }

        private static void OnIdling(object? sender, IdlingEventArgs e)
        {
            try
            {
                // Neither the sender (a UIApplication) nor the args are forwarded; the idle cadence is
                // Revit's own (no request to raise it sooner).
                AppEventRelayState.Relay.RaiseIdle();
            }
            catch (Exception ex)
            {
                SafeLog("AppEventRevitSource: the Idling handler failed.", ex);
            }
        }

        private static void SafeLog(string message, Exception? ex, bool isError = false)
        {
            try
            {
                if (ex != null || isError)
                {
                    ShimLog.Error(message, ex);
                }
                else
                {
                    ShimLog.Info(message);
                }
            }
            catch
            {
                // Relaying must never depend on logging succeeding.
            }
        }
    }
}
