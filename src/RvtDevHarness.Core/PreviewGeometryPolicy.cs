using System;

namespace RvtDevHarness.Core
{
    /// <summary>
    /// Decides WHICH touched elements the preview overlay is allowed to draw (design §4:
    /// "Modified elements whose before and after geometry hash the same ... are not drawn, so the
    /// overlay shows only geometry that moved").
    ///
    /// A single new wall makes Revit report a tail of side-effect modifications — the Spaces it
    /// bounds, their tags, connected Electrical Equipment, schedules, the "System Data" internal
    /// element. Drawing those turned a one-wall preview into a room-and-slab soup on screen
    /// (live Revit 2024 observation: 1 added + 10 modified, and the human saw the spaces). Two
    /// rules fix that: never draw a non-model or room-like category, and never draw a modified
    /// element whose geometry did not actually change.
    ///
    /// Deliberately Revit-free, the same pattern as <see cref="PreviewMeshBuilder"/>: it takes
    /// plain strings, longs and doubles so the whole policy is link-compiled into the Revit-free
    /// unit tests. <see cref="ChangeSetCapture"/> is the only caller that knows what a Revit
    /// <c>Category</c> is, and it is responsible for translating one into these arguments.
    /// </summary>
    public static class PreviewGeometryPolicy
    {
        // Category-type ordinals. These are OUR OWN stable numbering, NOT Autodesk's: the local
        // API reference records the CategoryType members (Model, Annotation, Internal, Invalid,
        // AnalyticalModel) but not their numeric values, so ChangeSetCapture maps the live enum
        // onto these constants with an explicit switch rather than a cast. That keeps this file
        // Revit-free and keeps the policy correct even if Autodesk renumbers the enum.

        /// <summary>Ordinal meaning <c>Autodesk.Revit.DB.CategoryType.Model</c>.</summary>
        public const int CategoryTypeModel = 1;

        /// <summary>Ordinal meaning <c>Autodesk.Revit.DB.CategoryType.Annotation</c>.</summary>
        public const int CategoryTypeAnnotation = 2;

        /// <summary>Ordinal meaning <c>Autodesk.Revit.DB.CategoryType.Internal</c>.</summary>
        public const int CategoryTypeInternal = 3;

        /// <summary>Ordinal meaning <c>Autodesk.Revit.DB.CategoryType.AnalyticalModel</c>.</summary>
        public const int CategoryTypeAnalyticalModel = 4;

        /// <summary>Ordinal meaning <c>Autodesk.Revit.DB.CategoryType.Invalid</c>, or anything unknown.</summary>
        public const int CategoryTypeInvalid = 0;

        // Built-in category ids of the three "volume" categories that are never drawn even though
        // they ARE model categories: a Room/Space/Area is an invisible bounded volume, so drawing
        // it hides the actual change behind a floor-to-ceiling box. The numbers are the
        // BuiltInCategory enum values; ChangeSetCapture cross-checks them against the live enum at
        // runtime and falls back to the enum if they ever disagree, so a stale number here can
        // only ever cost the belt, never the braces.

        /// <summary><c>BuiltInCategory.OST_Rooms</c>.</summary>
        public const long RoomsCategoryId = -2000160L;

        /// <summary><c>BuiltInCategory.OST_MEPSpaces</c>.</summary>
        public const long MepSpacesCategoryId = -2003600L;

        /// <summary><c>BuiltInCategory.OST_Areas</c>.</summary>
        public const long AreasCategoryId = -2003200L;

        /// <summary>
        /// True when an element in this category must never contribute geometry to the overlay:
        /// the category is missing or unnamed (internal bookkeeping elements such as
        /// "System Data"), its category type is anything other than Model (annotation, internal,
        /// analytical), or it is Rooms / MEP Spaces / Areas.
        /// </summary>
        /// <param name="categoryName">The category's name, or null when the element has no category.</param>
        /// <param name="builtInCategoryId">The category id as a number, or null when it is not readable.</param>
        /// <param name="categoryTypeOrdinal">One of the <c>CategoryType*</c> constants on this type, or null when unreadable.</param>
        public static bool IsExcludedCategory(string? categoryName, long? builtInCategoryId, int? categoryTypeOrdinal)
        {
            if (string.IsNullOrWhiteSpace(categoryName))
            {
                return true;
            }

            // Unreadable category type: exclude. A preview that draws too little is a cosmetic
            // miss; one that draws phantom volumes is the bug this policy exists to stop.
            if (!categoryTypeOrdinal.HasValue || categoryTypeOrdinal.Value != CategoryTypeModel)
            {
                return true;
            }

            if (builtInCategoryId.HasValue)
            {
                var id = builtInCategoryId.Value;
                if (id == RoomsCategoryId || id == MepSpacesCategoryId || id == AreasCategoryId)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// True when a modified element's geometry really moved between the original and the
        /// proposed state, and so is worth drawing. A parameter-only edit (a renamed space, a
        /// recomputed schedule value, a connected-load change) leaves both the bounding box and the
        /// triangle count identical and comes back false.
        ///
        /// A bounding box that exists on one side and not the other counts as a change: the
        /// element gained or lost drawable geometry. Both sides missing is not, by itself, a
        /// change — only the triangle counts can speak then.
        /// </summary>
        public static bool GeometryChanged(
            double[]? beforeMin,
            double[]? beforeMax,
            double[]? afterMin,
            double[]? afterMax,
            int beforeTriangles,
            int afterTriangles,
            double tolerance = 1e-6)
        {
            if (beforeTriangles != afterTriangles)
            {
                return true;
            }

            var beforeMissing = !IsPoint(beforeMin) || !IsPoint(beforeMax);
            var afterMissing = !IsPoint(afterMin) || !IsPoint(afterMax);

            if (beforeMissing != afterMissing)
            {
                return true;
            }

            if (beforeMissing)
            {
                return false;
            }

            return Differs(beforeMin!, afterMin!, tolerance) || Differs(beforeMax!, afterMax!, tolerance);
        }

        private static bool IsPoint(double[]? point) => point != null && point.Length >= 3;

        private static bool Differs(double[] left, double[] right, double tolerance)
        {
            var limit = Math.Abs(tolerance);
            for (var i = 0; i < 3; i++)
            {
                var delta = left[i] - right[i];
                if (double.IsNaN(delta) || Math.Abs(delta) > limit)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// The per-element geometry dispositions the summary carries, as named constants so the
    /// capturer, the overlay and the tests cannot drift on a spelling.
    /// </summary>
    public static class PreviewElementGeometry
    {
        /// <summary>Real triangulated geometry for this element is in the overlay mesh.</summary>
        public const string Drawn = "drawn";

        /// <summary>Only this element's bounding box is in the overlay mesh.</summary>
        public const string Bbox = "bbox";

        /// <summary>The element's category is never drawn (non-model, room-like, or unnamed).</summary>
        public const string SkippedCategory = "skipped-category";

        /// <summary>The element was modified, but its geometry is identical in both states.</summary>
        public const string Unchanged = "unchanged";

        /// <summary>No geometry was captured for this record (deleted, before-state, or overlay skipped).</summary>
        public const string None = "none";
    }
}
