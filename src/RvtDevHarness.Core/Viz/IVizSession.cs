using System;
using System.Collections.Generic;

namespace RvtDevHarness.Core.Viz
{
    /// <summary>Revit, or the state of the view, does not allow what was asked. Nothing was changed.</summary>
    internal sealed class VizRefusedException : Exception
    {
        internal VizRefusedException(string code, string message)
            : base(message)
        {
            Code = code;
        }

        internal string Code { get; }
    }

    internal sealed class VizView
    {
        internal long Id { get; set; }

        internal string Name { get; set; } = string.Empty;

        /// <summary>A 3D, plan or section view.</summary>
        internal bool DrawsOverlays { get; set; }
    }

    /// <summary>The elements a request names, and what of it was not found.</summary>
    internal sealed class VizTargets
    {
        internal List<long> Ids { get; } = new List<long>();

        internal List<long> MissingIds { get; } = new List<long>();
    }

    internal sealed class ParameterValues
    {
        internal List<ElementValue> Values { get; } = new List<ElementValue>();

        /// <summary>Elements without the parameter, or with no value in it.</summary>
        internal List<long> Without { get; } = new List<long>();

        internal string Unit { get; set; } = string.Empty;
    }

    internal sealed class ColorOverride
    {
        internal Rgb Color { get; set; }

        internal int Transparency { get; set; }

        internal List<long> Ids { get; } = new List<long>();
    }

    internal sealed class AnalysisPlan
    {
        internal string Style { get; set; } = string.Empty;

        internal string Title { get; set; } = string.Empty;

        internal string Unit { get; set; } = string.Empty;

        internal string Faces { get; set; } = string.Empty;

        internal string Palette { get; set; } = string.Empty;

        internal double Min { get; set; }

        internal double Max { get; set; }

        internal int Steps { get; set; }

        internal int Transparency { get; set; }

        /// <summary>One value per element, painted on its faces or marked at its center.</summary>
        internal List<ElementValue> Values { get; set; } = new List<ElementValue>();

        internal List<VizSample> Samples { get; set; } = new List<VizSample>();

        /// <summary>The elements whose faces <see cref="Samples"/> are painted on.</summary>
        internal List<long> SurfaceIds { get; set; } = new List<long>();
    }

    internal sealed class AnalysisOutcome
    {
        /// <summary>Faces painted, or points marked.</summary>
        internal int Shown { get; set; }

        /// <summary>Elements with no face or location to show a value on.</summary>
        internal List<long> Without { get; } = new List<long>();

        /// <summary>Samples too far from every face.</summary>
        internal int SamplesOff { get; set; }

        internal string StyleName { get; set; } = string.Empty;
    }

    /// <summary>
    /// What the visualization ops need from Revit, for one work item. Every member acts on the active view and runs on
    /// the UI thread. A member that changes the view does it in transactions of its own and throws
    /// <see cref="VizRefusedException"/> when Revit did not keep the change; the gate is the caller's to check.
    /// </summary>
    internal interface IVizSession
    {
        /// <summary>Null when no document is open. Refuses when a document is open without a graphical view.</summary>
        VizView? ActiveView();

        /// <param name="wholeModel">Whether categories take in elements the view does not show.</param>
        VizTargets Resolve(IReadOnlyList<long> ids, IReadOnlyList<string> categories, bool wholeModel);

        ParameterValues ReadParameter(IReadOnlyList<long> ids, string name);

        /// <summary>The element's surface as nine floats per triangle, or an empty list when it has none.</summary>
        List<float> Triangles(long id);

        void Isolate(IReadOnlyList<long> ids);

        void Hide(IReadOnlyList<long> ids);

        void Select(IReadOnlyList<long> ids);

        void Zoom(IReadOnlyList<long> ids);

        /// <summary>Refuses, before anything is changed, a view that cannot take colors or an analysis display.</summary>
        void CheckCanColor();

        void CheckCanAnalyze();

        /// <summary>Runs edits as one step for Undo; when <paramref name="body"/> throws, all of them are taken back.</summary>
        void AsOne(string name, Action body);

        /// <summary>Whether a view of the active document shows the harness frame.</summary>
        bool ShowsFrame(long viewId);

        /// <summary>Shows the harness frame on the view. Returns whether it was not showing before.</summary>
        bool OpenFrame(string title);

        /// <summary>Colors elements inside the harness frame; without <paramref name="add"/>, earlier colors go first.</summary>
        void Color(string title, IReadOnlyList<ColorOverride> overrides, bool add);

        /// <summary>Ends temporary hide/isolate and the harness frame. Returns what was active, for the reply.</summary>
        List<string> ResetView();

        AnalysisOutcome ShowAnalysis(AnalysisPlan plan);

        /// <summary>Removes the harness's own analysis results and display style from the view. Returns whether there were any.</summary>
        bool ClearAnalysis();
    }
}
