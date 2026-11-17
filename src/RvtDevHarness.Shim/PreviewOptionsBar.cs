using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Autodesk.Windows;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// The change-preview options bar (change-preview design §8): a WPF strip that appears directly under
    /// the ribbon — in the slot Revit's OWN Options Bar occupies — whenever a previewed change is awaiting
    /// a human, offering [Accept] [Reject] and, only when two or more options are pending, [&lt;&lt;]
    /// [&gt;&gt;].
    ///
    /// THE TECHNIQUE (from https://github.com/atomatiq/OptionsBar): walk up from
    /// <see cref="ComponentManager.Ribbon"/> to the <see cref="Grid"/> named <c>rootGrid</c>, find Revit's
    /// built-in options bar inside it, insert one auto-height <see cref="RowDefinition"/> at row 2 and push
    /// every lower child down a row, then park a <see cref="ContentPresenter"/> in the new row. Showing the
    /// bar sets that presenter's content and collapses the built-in panel to zero height; hiding restores
    /// the panel's ORIGINAL height, whatever it was.
    ///
    /// TWO DELIBERATE DIFFERENCES FROM THE SAMPLE.
    /// (1) <c>UIFramework.dll</c> is NOT referenced. Revit's built-in panel is matched by
    ///     <c>GetType().Name == "DialogBarControl"</c>, so a Revit whose internals were renamed or moved
    ///     degrades to "could not attach" instead of taking the whole kernel down with a TypeLoadException
    ///     at JIT time. Only <c>AdWindows.dll</c> is referenced, reference-only, for
    ///     <see cref="ComponentManager"/>.
    /// (2) The built-in panel's original <see cref="FrameworkElement.Height"/> is REMEMBERED (it is
    ///     typically <c>NaN</c>, i.e. auto) and restored verbatim. The sample hardcodes 26 on hide, which
    ///     would permanently pin Revit's own options bar to that height for the rest of the session.
    ///
    /// TRUST. This is a human-only control surface, exactly like the four preview ribbon buttons. Its click
    /// handlers call <see cref="PreviewDecisionEvents.Request"/> and NOTHING else — in particular not one
    /// Revit API call, because a modeless WPF handler runs outside Revit's API context where every such
    /// call throws. The decision event marshals onto the UI thread for them.
    ///
    /// FAILURE TOLERANCE. Every entry point swallows its own exceptions and logs (no dialogs are permitted
    /// in shim code). Attaching is tried at most <see cref="MaxAttachAttempts"/> times per session; after
    /// that the bar gives up for good and the four ribbon buttons stay visible as the fallback. A cosmetic
    /// strip must never cost a human their decision surface.
    /// </summary>
    internal static class PreviewOptionsBar
    {
        /// <summary>Name of the ribbon's root grid in Revit's visual tree.</summary>
        private const string RootGridName = "rootGrid";

        /// <summary>Type name (NOT a compile-time type) of Revit's built-in options bar.</summary>
        private const string BuiltInPanelTypeName = "DialogBarControl";

        /// <summary>Grid row the harness bar is inserted at, matching the sample's placement under the ribbon.</summary>
        private const int PanelRow = 2;

        /// <summary>How many times attaching is attempted per session before giving up permanently.</summary>
        private const int MaxAttachAttempts = 3;

        /// <summary>Height of the strip, matching Revit's own options bar.</summary>
        private const double BarHeight = 26d;

        private static Grid? _rootGrid;
        private static ContentPresenter? _presenter;
        private static FrameworkElement? _builtInPanel;
        private static double _builtInPanelOriginalHeight = double.NaN;

        private static StackPanel? _content;
        private static TextBlock? _caption;
        private static Button? _prevButton;
        private static Button? _nextButton;
        private static Border? _cycleSeparator;

        private static int _attachAttempts;
        private static bool _gaveUp;

        // Written only on the WPF/UI thread (Show/Hide/Detach); volatile so RibbonState may read it from anywhere.
        private static volatile bool _showing;

        /// <summary>True once the strip has been injected into Revit's ribbon grid.</summary>
        internal static bool IsAttached => _presenter != null;

        /// <summary>
        /// True while the strip is attached AND actually on screen with its prompt: set at the end of
        /// <see cref="Show"/>, cleared by <see cref="Hide"/> and <see cref="Detach"/>. This, not
        /// <see cref="IsAttached"/>, is the signal <see cref="RibbonState"/> uses to keep the fallback ribbon
        /// buttons hidden (<see cref="PreviewOptionsBarModel.ShowFallbackButtons"/>): an attached bar that
        /// failed to show must not strand a pending change.
        /// </summary>
        internal static bool IsShowing => _showing;

        /// <summary>
        /// Brings the bar in line with <paramref name="model"/>: shows it (attaching lazily on the first
        /// refresh that needs it — the ribbon's visual tree does not exist yet during <c>OnStartup</c>),
        /// updates the caption and the cycle buttons, or takes it down again. Never throws.
        ///
        /// Marshals onto the WPF thread when called from anywhere else. In practice every caller is already
        /// on Revit's UI thread (<c>RibbonState.Refresh</c> runs from <c>KernelServices</c> after a preview,
        /// from <c>PreviewStaleness</c>, from the decisions themselves and from startup), so the dispatcher
        /// hop is belt-and-braces against a future caller that is not.
        /// </summary>
        internal static void Refresh(PreviewOptionsBarModel model)
        {
            if (model == null)
            {
                return;
            }

            try
            {
                var dispatcher = ResolveDispatcher();
                if (dispatcher != null && !dispatcher.CheckAccess())
                {
                    dispatcher.BeginInvoke(new Action(() => Refresh(model)));
                    return;
                }

                RefreshOnUiThread(model);
            }
            catch (Exception ex)
            {
                PreviewRibbon.SafeError("Preview options bar: refresh failed; the ribbon buttons remain the human's controls.", ex);
            }
        }

        /// <summary>
        /// Takes the bar down and gives Revit back its own options bar row. Called from
        /// <c>ShimApp.OnShutdown</c>; safe to call when nothing ever attached.
        ///
        /// The early return below is only safe because <see cref="TryAttach"/> is all-or-nothing (see the
        /// invariant named there): when it returns false the grid was left exactly as it was found, so a
        /// null <see cref="_rootGrid"/>/<see cref="_presenter"/> pair really does mean there is nothing to
        /// undo.
        /// </summary>
        internal static void Detach()
        {
            if (_presenter == null && _rootGrid == null)
            {
                return;
            }

            try
            {
                Hide();

                var grid = _rootGrid;
                var presenter = _presenter;

                if (grid != null)
                {
                    if (presenter != null)
                    {
                        grid.Children.Remove(presenter);
                    }

                    // Undo the inserted row: drop it, then pull every child that was pushed down back up.
                    if (grid.RowDefinitions.Count > PanelRow)
                    {
                        grid.RowDefinitions.RemoveAt(PanelRow);
                    }

                    foreach (UIElement child in grid.Children)
                    {
                        var row = Grid.GetRow(child);
                        if (row > PanelRow)
                        {
                            Grid.SetRow(child, row - 1);
                        }
                    }
                }

                PreviewRibbon.SafeInfo("Preview options bar detached; Revit's own options bar row was restored.");
            }
            catch (Exception ex)
            {
                PreviewRibbon.SafeError("Preview options bar: detaching failed; Revit's own options bar row may be left shifted until restart.", ex);
            }
            finally
            {
                _showing = false;
                _rootGrid = null;
                _presenter = null;
                _builtInPanel = null;
                _builtInPanelOriginalHeight = double.NaN;
                _content = null;
                _caption = null;
                _prevButton = null;
                _nextButton = null;
                _cycleSeparator = null;
            }
        }

        /// <summary>
        /// The Hide/Show decision is made FIRST and the background is applied LAST, in its own guard
        /// (<see cref="ApplyBackground"/>): the colour is cosmetic, and a failure while setting it must never
        /// stop the strip from appearing (or from going away), nor leave <see cref="IsShowing"/> disagreeing
        /// with what the human sees.
        /// </summary>
        private static void RefreshOnUiThread(PreviewOptionsBarModel model)
        {
            if (!model.Visible)
            {
                if (_presenter != null)
                {
                    Hide();
                }

                ApplyBackground(model);
                return;
            }

            if (_presenter == null && !TryAttach())
            {
                return;
            }

            if (_caption != null)
            {
                _caption.Text = model.Caption;
            }

            var cycle = model.ShowCycle ? Visibility.Visible : Visibility.Collapsed;
            if (_prevButton != null) { _prevButton.Visibility = cycle; }
            if (_nextButton != null) { _nextButton.Visibility = cycle; }
            if (_cycleSeparator != null) { _cycleSeparator.Visibility = cycle; }

            Show();
            ApplyBackground(model);
        }

        /// <summary>
        /// Paints the strip from <see cref="PreviewOptionsBarModel.BackgroundRgb"/> (#9BCCC7 while prompting,
        /// #F0F0F0 otherwise). Never throws: a failure is logged and the strip keeps its previous colour.
        /// </summary>
        private static void ApplyBackground(PreviewOptionsBarModel model)
        {
            if (_content == null)
            {
                return;
            }

            try
            {
                _content.Background = BackgroundFor(model);
            }
            catch (Exception ex)
            {
                PreviewRibbon.SafeError(
                    "Preview options bar: setting the strip background failed; the strip keeps its previous colour and stays usable.",
                    ex);
            }
        }

        /// <summary>
        /// Finds Revit's ribbon root grid and built-in options bar and injects the presenter row. Answers
        /// false (logged once, never thrown) when any step fails, and stops trying altogether after
        /// <see cref="MaxAttachAttempts"/> failures so a Revit whose UI tree does not match is not probed on
        /// every single preview.
        /// </summary>
        private static bool TryAttach()
        {
            if (_gaveUp)
            {
                return false;
            }

            _attachAttempts++;

            try
            {
                var ribbon = ComponentManager.Ribbon;
                if (ribbon == null)
                {
                    return GiveUpOrRetry("Autodesk.Windows.ComponentManager.Ribbon was null");
                }

                var rootGrid = FindVisualParent<Grid>(ribbon, RootGridName);
                if (rootGrid == null)
                {
                    return GiveUpOrRetry("no Grid named '" + RootGridName + "' above the ribbon");
                }

                var builtIn = FindVisualChildByTypeName(rootGrid, BuiltInPanelTypeName, string.Empty);
                if (builtIn == null)
                {
                    return GiveUpOrRetry("no unnamed '" + BuiltInPanelTypeName + "' under the ribbon root grid");
                }

                if (rootGrid.RowDefinitions.Count < PanelRow)
                {
                    return GiveUpOrRetry(
                        "the ribbon root grid has only " +
                        rootGrid.RowDefinitions.Count.ToString(CultureInfo.InvariantCulture) + " row(s)");
                }

                // Everything that can throw WITHOUT touching the grid happens first, so the only failure
                // the rollback below has to cover is the grid mutation itself. The built-in panel's height
                // is remembered BEFORE anything sets it to 0, and restored verbatim on hide. It is
                // normally NaN (auto) — never the sample's hardcoded 26.
                var builtInOriginalHeight = builtIn.Height;
                var content = BuildContent();

                // INVARIANT: the grid mutation is ALL-OR-NOTHING. When TryAttach returns false the root
                // grid's RowDefinitions count and every child's Grid.Row are exactly what they were on
                // entry. Without that, a throw after the insert would leave Revit's own rows shifted for
                // the whole session (Detach cannot help: it early-returns while the fields are null) and
                // the next of the MaxAttachAttempts tries would insert a SECOND row on top of the first.
                var rowInserted = false;
                var shifted = new List<KeyValuePair<UIElement, int>>();
                ContentPresenter? presenter = null;

                try
                {
                    rootGrid.RowDefinitions.Insert(PanelRow, new RowDefinition { Height = new GridLength(1, GridUnitType.Auto) });
                    rowInserted = true;

                    foreach (UIElement child in rootGrid.Children)
                    {
                        var row = Grid.GetRow(child);
                        if (row > PanelRow - 1)
                        {
                            // Recorded BEFORE the shift, so the undo restores the exact original row even
                            // if this loop itself is the step that throws.
                            shifted.Add(new KeyValuePair<UIElement, int>(child, row));
                            Grid.SetRow(child, row + 1);
                        }
                    }

                    presenter = new ContentPresenter { Visibility = Visibility.Collapsed };
                    Grid.SetRow(presenter, PanelRow);
                    rootGrid.Children.Add(presenter);
                }
                catch (Exception mutationEx)
                {
                    RollBackAttach(rootGrid, rowInserted, shifted, presenter);
                    return FailAttach(
                        "Preview options bar could not attach (the ribbon grid mutation failed); the attach was rolled back, the grid is exactly as it was found, and the ribbon buttons remain the human's controls.",
                        mutationEx);
                }

                // Nothing below here can throw, so the mutation above and these fields cannot disagree.
                _rootGrid = rootGrid;
                _presenter = presenter;
                _builtInPanel = builtIn;
                _builtInPanelOriginalHeight = builtInOriginalHeight;
                _content = content;

                PreviewRibbon.SafeInfo("Preview options bar attached under the ribbon.");
                return true;
            }
            catch (Exception ex)
            {
                return FailAttach(
                    "Preview options bar could not attach (unexpected failure); the ribbon buttons remain the human's controls.",
                    ex);
            }
        }

        /// <summary>
        /// Undoes exactly the grid mutations <see cref="TryAttach"/> managed to make, in reverse order:
        /// the presenter leaves <c>Children</c> (a no-op when the add is what threw), every child whose
        /// row was pushed down goes back to the row recorded for it, and the inserted
        /// <see cref="RowDefinition"/> at <see cref="PanelRow"/> is removed. Swallows and logs its own
        /// failure — it is already on a failure path and no dialog may be shown from shim code.
        /// </summary>
        private static void RollBackAttach(
            Grid rootGrid,
            bool rowInserted,
            List<KeyValuePair<UIElement, int>> shifted,
            ContentPresenter? presenter)
        {
            try
            {
                if (presenter != null)
                {
                    rootGrid.Children.Remove(presenter);
                }

                foreach (var entry in shifted)
                {
                    Grid.SetRow(entry.Key, entry.Value);
                }

                if (rowInserted && rootGrid.RowDefinitions.Count > PanelRow)
                {
                    rootGrid.RowDefinitions.RemoveAt(PanelRow);
                }
            }
            catch (Exception ex)
            {
                PreviewRibbon.SafeError(
                    "Preview options bar: rolling the failed attach back did not fully succeed; Revit's own options bar row may be left shifted until restart.",
                    ex);
            }
        }

        /// <summary>
        /// Logs one Error line for a failed attach, records whether the bar has now given up for the
        /// session, and answers false — the bounded-attempt bookkeeping the exception paths share.
        /// </summary>
        private static bool FailAttach(string message, Exception ex)
        {
            PreviewRibbon.SafeError(message, ex);
            if (_attachAttempts >= MaxAttachAttempts)
            {
                _gaveUp = true;
            }

            return false;
        }

        /// <summary>Logs one Info line for a failed attach and records whether the bar has now given up.</summary>
        private static bool GiveUpOrRetry(string reason)
        {
            if (_attachAttempts >= MaxAttachAttempts)
            {
                _gaveUp = true;
            }

            PreviewRibbon.SafeInfo(
                "Preview options bar could not attach (" + reason + "); the ribbon buttons remain the human's controls." +
                (_gaveUp ? " Giving up for this session." : string.Empty));
            return false;
        }

        private static void Show()
        {
            var presenter = _presenter;
            if (presenter == null)
            {
                return;
            }

            presenter.Content = _content;
            presenter.Visibility = Visibility.Visible;
            _showing = true;

            if (_builtInPanel != null)
            {
                _builtInPanel.Height = 0d;
            }
        }

        private static void Hide()
        {
            var presenter = _presenter;
            if (presenter == null)
            {
                return;
            }

            _showing = false;
            presenter.Content = null;
            presenter.Visibility = Visibility.Collapsed;

            if (_builtInPanel != null)
            {
                _builtInPanel.Height = _builtInPanelOriginalHeight;
            }
        }

        // Two frozen brushes, built lazily on first use (never in a static initializer: a throwing type
        // initializer would cost every later call into this class, Detach included). The colour decision
        // itself is PreviewOptionsBarModel.BackgroundRgb (Revit-free, unit-pinned); this only maps it to WPF.
        // Only touched on the UI thread, inside the callers' try/catch.
        private static SolidColorBrush? _promptingBrush;
        private static SolidColorBrush? _idleBrush;

        private static SolidColorBrush PromptingBrush => _promptingBrush ??= FrozenBrush(PreviewOptionsBarModel.PromptingBackgroundRgb);

        private static SolidColorBrush IdleBrush => _idleBrush ??= FrozenBrush(PreviewOptionsBarModel.IdleBackgroundRgb);

        private static SolidColorBrush BackgroundFor(PreviewOptionsBarModel model) =>
            model.BackgroundRgb == PreviewOptionsBarModel.PromptingBackgroundRgb ? PromptingBrush : IdleBrush;

        private static SolidColorBrush FrozenBrush(int rgb)
        {
            var brush = new SolidColorBrush(Color.FromRgb((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF)));
            brush.Freeze();
            return brush;
        }

        /// <summary>
        /// Builds the strip in code (no XAML — the kernel ships as a bare assembly and a resource lookup is
        /// one more thing that can fail at load time). Background and foreground are set EXPLICITLY rather
        /// than inherited, because Revit's dark theme would otherwise leave dark text on a dark ribbon. The
        /// background starts idle (#F0F0F0) and every refresh sets it from
        /// <see cref="PreviewOptionsBarModel.BackgroundRgb"/>: #9BCCC7 while the bar is prompting. The
        /// caption's #202020 is about 9:1 against #9BCCC7 (about 15:1 against #F0F0F0), and the buttons keep
        /// WPF's own chrome (their own light face and dark text), so they read the same on either.
        /// </summary>
        private static StackPanel BuildContent()
        {
            var panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Height = BarHeight,
                Background = IdleBrush,
            };

            _caption = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 10, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20)),
                Text = string.Empty,
            };
            panel.Children.Add(_caption);

            panel.Children.Add(MakeButton("Accept", "Replay the previewed change for real", 60, PreviewDecisionKind.Accept));
            panel.Children.Add(MakeButton("Reject", "Discard the previewed change", 60, PreviewDecisionKind.Reject));

            _cycleSeparator = new Border
            {
                Width = 1,
                Margin = new Thickness(6, 4, 6, 4),
                Background = new SolidColorBrush(Color.FromRgb(0xB0, 0xB0, 0xB0)),
                Visibility = Visibility.Collapsed,
            };
            panel.Children.Add(_cycleSeparator);

            _prevButton = MakeButton("<<", "Show the previous option", 36, PreviewDecisionKind.Prev);
            _prevButton.Visibility = Visibility.Collapsed;
            panel.Children.Add(_prevButton);

            _nextButton = MakeButton(">>", "Show the next option", 36, PreviewDecisionKind.Next);
            _nextButton.Visibility = Visibility.Collapsed;
            panel.Children.Add(_nextButton);

            return panel;
        }

        /// <summary>
        /// One button whose click does exactly one thing: queue <paramref name="kind"/> on the kernel's
        /// private preview-decision external event via <see cref="PreviewDecisionEvents.Request"/>.
        /// A refused request (none pending, one already queued, event unavailable) has already logged its
        /// reason, so the handler shows nothing — there is no dialog to show it in.
        /// </summary>
        private static Button MakeButton(string content, string toolTip, double minWidth, PreviewDecisionKind kind)
        {
            var button = new Button
            {
                Content = content,
                ToolTip = toolTip,
                MinWidth = minWidth,
                Margin = new Thickness(4, 2, 4, 2),
                VerticalAlignment = VerticalAlignment.Center,
            };

            button.Click += (sender, args) =>
            {
                try
                {
                    PreviewDecisionEvents.Request(kind);
                }
                catch (Exception ex)
                {
                    PreviewRibbon.SafeError("Preview options bar: the " + kind + " click could not be queued.", ex);
                }
            };

            return button;
        }

        /// <summary>
        /// The WPF thread the bar lives on: the presenter's once attached, otherwise the ribbon's (or the
        /// application's). Null when none can be determined, in which case <see cref="Refresh"/> simply runs
        /// inline and its own try/catch covers a wrong-thread failure.
        /// </summary>
        private static Dispatcher? ResolveDispatcher()
        {
            try
            {
                var presenter = _presenter;
                if (presenter != null)
                {
                    return presenter.Dispatcher;
                }

                var ribbon = ComponentManager.Ribbon;
                if (ribbon != null)
                {
                    return ribbon.Dispatcher;
                }

                return Application.Current?.Dispatcher;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Walks visual parents from <paramref name="start"/> looking for a <typeparamref name="T"/> whose
        /// <see cref="FrameworkElement.Name"/> is <paramref name="name"/>. Uses <c>is</c> rather than the
        /// sample's hard cast so a non-<see cref="FrameworkElement"/> ancestor does not end the walk with an
        /// <see cref="InvalidCastException"/>.
        /// </summary>
        private static T? FindVisualParent<T>(DependencyObject? start, string name) where T : FrameworkElement
        {
            if (start == null)
            {
                return null;
            }

            var current = VisualTreeHelper.GetParent(start);
            while (current != null)
            {
                if (current is T typed && string.Equals(typed.Name, name, StringComparison.Ordinal))
                {
                    return typed;
                }

                current = VisualTreeHelper.GetParent(current);
            }

            return null;
        }

        /// <summary>
        /// Depth-first search for a descendant whose RUNTIME TYPE NAME is <paramref name="typeName"/> and
        /// whose <see cref="FrameworkElement.Name"/> is <paramref name="name"/>. Matching by name and not by
        /// type is the whole point: it keeps <c>UIFramework.dll</c> out of the kernel's reference closure.
        /// </summary>
        private static FrameworkElement? FindVisualChildByTypeName(DependencyObject root, string typeName, string name)
        {
            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);

                if (child is FrameworkElement element
                    && string.Equals(element.GetType().Name, typeName, StringComparison.Ordinal)
                    && string.Equals(element.Name ?? string.Empty, name, StringComparison.Ordinal))
                {
                    return element;
                }

                var deeper = FindVisualChildByTypeName(child, typeName, name);
                if (deeper != null)
                {
                    return deeper;
                }
            }

            return null;
        }
    }
}
