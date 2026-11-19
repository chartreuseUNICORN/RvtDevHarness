using System;
using System.Globalization;
using System.Text;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Everything the change-preview options bar draws, as a PURE FUNCTION of a
    /// <see cref="PendingChangeStore"/> snapshot (change-preview design §8): whether the strip is on
    /// screen at all, the one line of text it shows, whether the <c>&lt;&lt;</c>/<c>&gt;&gt;</c> buttons
    /// are there, which option of how many is currently selected, the strip's background colour, and
    /// whether the fallback ribbon buttons should be visible.
    ///
    /// WHY IT IS A SEPARATE TYPE. <see cref="PreviewOptionsBar"/> itself is pure WPF plumbing against
    /// Revit's own ribbon visual tree — untestable outside a live Revit. The decisions that matter to a
    /// human (does the bar appear? does it offer cycling? what does the caption claim about the pending
    /// set?) are all here instead, with no WPF and no Revit types, so this file link-compiles into the
    /// net8 unit test project exactly like <see cref="PreviewOverlayStyle"/> and
    /// <see cref="PendingChangeStore"/> do.
    ///
    /// Only <c>System.*</c> may ever be used here. Never throws for any input: a null state, a negative
    /// count or an out-of-range selected index all degrade to a sane bar rather than costing the kernel a
    /// refresh (there is no dialog in shim code to report such a failure in).
    /// </summary>
    public sealed class PreviewOptionsBarModel
    {
        /// <summary>Fixed prefix of every caption; the string a human recognises as "this is the harness, not Revit".</summary>
        public const string CaptionPrefix = "RvtDevHarness proposed change:";

        /// <summary>Longest option label the caption shows before it is elided with an ellipsis.</summary>
        public const int MaxLabelChars = 40;

        /// <summary>Whether the options bar should be on screen at all.</summary>
        public bool Visible { get; set; }

        /// <summary>The single line of text the bar shows; empty when <see cref="Visible"/> is false.</summary>
        public string Caption { get; set; } = string.Empty;

        /// <summary>Whether the <c>&lt;&lt;</c> / <c>&gt;&gt;</c> buttons should be shown (2+ options pending).</summary>
        public bool ShowCycle { get; set; }

        /// <summary>1-based position of the selected option within the pending set; 0 when nothing is pending.</summary>
        public int Position { get; set; }

        /// <summary>Number of options in the pending set; 0 when nothing is pending.</summary>
        public int Count { get; set; }

        /// <summary>Strip background while the bar prompts the human about a pending change (#9BCCC7).</summary>
        public const int PromptingBackgroundRgb = 0x9BCCC7;

        /// <summary>Strip background otherwise (#F0F0F0, the bar's original neutral grey).</summary>
        public const int IdleBackgroundRgb = 0xF0F0F0;

        /// <summary>
        /// True while the bar is prompting the human: a change is awaiting a decision and the bar carries its
        /// [Accept] [Reject] controls. Today that is exactly <see cref="Visible"/> — the bar is only ever on
        /// screen to prompt — but the colour and the fallback-button decisions below are stated in terms of
        /// "prompting" so a future non-prompting bar state cannot silently inherit them.
        /// </summary>
        public bool IsPrompting => Visible;

        /// <summary>The strip's background colour, as 0xRRGGBB: <see cref="PromptingBackgroundRgb"/> while prompting, else <see cref="IdleBackgroundRgb"/>.</summary>
        public int BackgroundRgb => IsPrompting ? PromptingBackgroundRgb : IdleBackgroundRgb;

        /// <summary>
        /// Whether the four fallback ribbon buttons (Accept/Reject/Prev/Next) should be visible. They are
        /// hidden by default and shown ONLY while a change is pending AND the options bar is not on screen
        /// showing it — so a pending change can never be stranded without a decision surface, and the human
        /// never sees two surfaces that could disagree. <paramref name="barShowing"/> is the options bar's
        /// own "my prompt is on screen" fact, which is stricter than "attached": a bar that attached but
        /// failed to show still leaves the buttons up.
        /// </summary>
        public bool ShowFallbackButtons(bool barShowing) => IsPrompting && !barShowing;

        /// <summary>
        /// The bar for a raw store snapshot. Visible only when <paramref name="state"/> is
        /// <see cref="PendingChangeStates.AwaitingHuman"/> AND at least one option is pending — every other
        /// state (none / accepted / rejected / stale / discarded-tamper) describes a set the human can no
        /// longer act on, so the bar goes away and Revit's own options bar comes back.
        ///
        /// <paramref name="selectedIndex"/> is CLAMPED rather than trusted: the store hands back -1 between
        /// transitions, and a caption that reads "(0 of 3)" would be a worse lie than picking the nearest
        /// real option.
        /// </summary>
        public static PreviewOptionsBarModel From(
            string? state,
            int optionCount,
            int selectedIndex,
            string? label,
            long added,
            long modified,
            long deleted)
        {
            var awaiting = string.Equals(state, PendingChangeStates.AwaitingHuman, StringComparison.Ordinal);
            if (!awaiting || optionCount < 1)
            {
                return new PreviewOptionsBarModel();
            }

            var index = selectedIndex;
            if (index < 0)
            {
                index = 0;
            }
            else if (index >= optionCount)
            {
                index = optionCount - 1;
            }

            var model = new PreviewOptionsBarModel
            {
                Visible = true,
                ShowCycle = optionCount >= 2,
                Position = index + 1,
                Count = optionCount,
            };

            model.Caption = BuildCaption(model.Position, model.Count, label, added, modified, deleted);
            return model;
        }

        /// <summary>
        /// The bar for the live <see cref="PendingChangeStore"/>. Reads the store ONCE per field — the
        /// store locks per property, so a transition mid-read can in principle mix two snapshots; that is
        /// harmless here (the worst case is one stale caption, corrected by the next
        /// <c>RibbonState.Refresh</c>) and is why the index is clamped rather than asserted. A null store
        /// yields the hidden bar.
        /// </summary>
        public static PreviewOptionsBarModel From(PendingChangeStore? store)
        {
            if (store == null)
            {
                return new PreviewOptionsBarModel();
            }

            var selected = store.Selected;
            return From(
                store.State,
                store.OptionCount,
                store.SelectedIndex,
                selected?.Label,
                selected?.Added ?? 0L,
                selected?.Modified ?? 0L,
                selected?.Deleted ?? 0L);
        }

        /// <summary>
        /// Builds e.g. <c>RvtDevHarness proposed change: 'north wall' (2 of 3)  +3 ~1 -0</c>. The quoted
        /// label is omitted entirely when it is empty or whitespace (an unlabelled option would otherwise
        /// read as <c>''</c>, which looks like a bug), and the two spaces before the counts are deliberate:
        /// they separate "which option" from "what it does" on a single line with no separator glyph.
        /// </summary>
        private static string BuildCaption(int position, int count, string? label, long added, long modified, long deleted)
        {
            var caption = new StringBuilder(CaptionPrefix);

            var elided = Elide(label);
            if (elided.Length > 0)
            {
                caption.Append(" '").Append(elided).Append('\'');
            }

            caption.Append(" (")
                .Append(position.ToString(CultureInfo.InvariantCulture))
                .Append(" of ")
                .Append(count.ToString(CultureInfo.InvariantCulture))
                .Append(')');

            caption.Append("  +").Append(added.ToString(CultureInfo.InvariantCulture))
                .Append(" ~").Append(modified.ToString(CultureInfo.InvariantCulture))
                .Append(" -").Append(deleted.ToString(CultureInfo.InvariantCulture));

            return caption.ToString();
        }

        /// <summary>
        /// Trims an option label and cuts it to <see cref="MaxLabelChars"/>, ending with an ellipsis when
        /// it had to cut. Whitespace-only labels come back empty so the caller drops the quotes.
        /// </summary>
        private static string Elide(string? label)
        {
            if (string.IsNullOrEmpty(label))
            {
                return string.Empty;
            }

            var trimmed = label!.Trim();
            if (trimmed.Length == 0 || trimmed.Length <= MaxLabelChars)
            {
                return trimmed;
            }

            return trimmed.Substring(0, MaxLabelChars - 1) + "…";
        }
    }
}
