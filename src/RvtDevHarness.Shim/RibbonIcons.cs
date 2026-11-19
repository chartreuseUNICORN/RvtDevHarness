using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Draws the two ribbon status icons in code: an EMPTY circle (outline only) for
    /// <see cref="RibbonIndicatorState.Off"/> and a GREEN filled circle for <see cref="RibbonIndicatorState.On"/>,
    /// each at 32x32 (<c>LargeImage</c>) and 16x16 (<c>Image</c>). No image files and no resources: the kernel
    /// ships as a bare assembly, and a resource lookup is one more thing that can fail at load time.
    ///
    /// Each bitmap is a <see cref="DrawingVisual"/> rendered once into a <see cref="RenderTargetBitmap"/> and
    /// FROZEN, so it is immutable, thread-agnostic and cached for the session. The state-to-shape-and-colour
    /// decision is <see cref="RibbonIndicator"/> (Revit-free, unit-pinned); this class only paints it.
    ///
    /// Never throws: a failed render is logged ONCE per (state, size), is not retried, and answers null from then
    /// on; the caller then leaves the button's previous image (or none) in place. A cosmetic icon must never
    /// cost the ribbon, nor flood the log on every refresh.
    /// </summary>
    internal static class RibbonIcons
    {
        /// <summary>Pixel size of a ribbon button's <c>LargeImage</c>.</summary>
        internal const int LargeSize = 32;

        /// <summary>Pixel size of a ribbon button's <c>Image</c>.</summary>
        internal const int SmallSize = 16;

        private static readonly object CacheLock = new object();

        // One slot per (state, size), indexed by SlotOf. A slot is either still untried, a drawn bitmap, or
        // marked failed. A failed slot is NOT retried: a render that failed once (the same constant drawing on
        // the same machine) would fail again, and retrying would log the same error on every RibbonState.Refresh.
        // So a failure is logged exactly once per (state, size), and that button keeps its previous image
        // for the session.
        private static readonly ImageSource?[] Drawn = new ImageSource?[4];
        private static readonly bool[] Failed = new bool[4];

        /// <summary>The 32x32 icon for <paramref name="state"/>, or null when it could not be drawn.</summary>
        internal static ImageSource? Large(RibbonIndicatorState state) => Cached(state, LargeSize);

        /// <summary>The 16x16 icon for <paramref name="state"/>, or null when it could not be drawn.</summary>
        internal static ImageSource? Small(RibbonIndicatorState state) => Cached(state, SmallSize);

        private static int SlotOf(RibbonIndicatorState state, int size) =>
            (state == RibbonIndicatorState.On ? 0 : 2) + (size == LargeSize ? 0 : 1);

        private static ImageSource? Cached(RibbonIndicatorState state, int size)
        {
            var slot = SlotOf(state, size);
            lock (CacheLock)
            {
                if (Drawn[slot] != null || Failed[slot])
                {
                    return Drawn[slot];
                }

                var image = Render(state, size);
                if (image == null)
                {
                    Failed[slot] = true;
                }
                else
                {
                    Drawn[slot] = image;
                }

                return image;
            }
        }

        private static ImageSource? Render(RibbonIndicatorState state, int size)
        {
            try
            {
                // Circle geometry: about 70% of the icon, centred, so the 32px and 16px versions read as the
                // same symbol. Strokes are scaled to the size so the ring stays visible at 16px.
                var center = new Point(size / 2.0, size / 2.0);
                var radius = size * 0.34;

                var visual = new DrawingVisual();
                using (var context = visual.RenderOpen())
                {
                    if (RibbonIndicator.IsFilled(state))
                    {
                        var fill = Frozen(new SolidColorBrush(ToColor(RibbonIndicator.OnFillRgb)));
                        var rim = Frozen(new Pen(Frozen(new SolidColorBrush(ToColor(RibbonIndicator.OnRimRgb))), size >= LargeSize ? 1.5 : 1.0));
                        context.DrawEllipse(fill, rim, center, radius, radius);
                    }
                    else
                    {
                        // Two-tone outline, no fill: a dark ring just outside a light ring of the same width,
                        // so one of the two always contrasts with the ribbon (see RibbonIndicator).
                        var band = size >= LargeSize ? 1.5 : 1.0;
                        var outer = Frozen(new Pen(Frozen(new SolidColorBrush(ToColor(RibbonIndicator.OffOuterRgb))), band));
                        var inner = Frozen(new Pen(Frozen(new SolidColorBrush(ToColor(RibbonIndicator.OffInnerRgb))), band));
                        context.DrawEllipse(null, outer, center, radius + band / 2.0, radius + band / 2.0);
                        context.DrawEllipse(null, inner, center, radius - band / 2.0, radius - band / 2.0);
                    }
                }

                var bitmap = new RenderTargetBitmap(size, size, 96d, 96d, PixelFormats.Pbgra32);
                bitmap.Render(visual);
                bitmap.Freeze();
                return bitmap;
            }
            catch (Exception ex)
            {
                try { ShimLog.Error("RibbonIcons: drawing the " + state + " icon at " + size + "px failed; the button keeps its previous image for this session (not retried, logged once).", ex); } catch { /* ignore */ }
                return null;
            }
        }

        private static Color ToColor(int rgb) =>
            Color.FromRgb((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));

        private static T Frozen<T>(T freezable) where T : Freezable
        {
            freezable.Freeze();
            return freezable;
        }
    }
}
