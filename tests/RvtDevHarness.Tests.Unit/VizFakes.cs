using System;
using System.Collections.Generic;
using System.Linq;
using RvtDevHarness.Core.Viz;

namespace RvtDevHarness.Core.Viz
{
    /// <summary>The Revit-free stand-in for the core's factory, compiled only into this test project.</summary>
    internal static class VizSessionFactory
    {
        internal static IVizSession Create(object uiApp) => throw new NotSupportedException("no Revit in the unit tests");
    }
}

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>A view and a few elements: ids 1 to 9 exist, 9 has no surface, and "Walls" is 1 to 3.</summary>
    internal sealed class FakeVizSession : IVizSession
    {
        public VizView? View { get; set; } = new VizView { Id = 7, Name = "Level 1", DrawsOverlays = true };

        /// <summary>The frame on the view, or null.</summary>
        public string? Frame { get; set; }

        public ParameterValues Parameter { get; set; } = new ParameterValues();

        public Exception? AnalysisRefusal { get; set; }

        public bool HasAnalysis { get; set; }

        public List<string> Calls { get; } = new List<string>();

        public IReadOnlyList<ColorOverride> Overrides { get; private set; } = new List<ColorOverride>();

        public bool Added { get; private set; }

        public AnalysisPlan? Plan { get; private set; }

        public VizView? ActiveView() => View;

        public VizTargets Resolve(IReadOnlyList<long> ids, IReadOnlyList<string> categories, bool wholeModel)
        {
            var targets = new VizTargets();
            targets.Ids.AddRange(ids.Where(i => i < 10));
            targets.MissingIds.AddRange(ids.Where(i => i >= 10));
            if (categories.Contains("Walls"))
            {
                targets.Ids.AddRange(new long[] { 1, 2, 3 });
            }
            return targets;
        }

        public ParameterValues ReadParameter(IReadOnlyList<long> ids, string name) => Parameter;

        public List<float> Triangles(long id) => id == 9 ? new List<float>() : new List<float> { 0, 0, 0, 1, 0, 0, 0, 1, id };

        public void Isolate(IReadOnlyList<long> ids) => Calls.Add("isolate " + string.Join(",", ids));

        public void Hide(IReadOnlyList<long> ids) => Calls.Add("hide " + string.Join(",", ids));

        public void Select(IReadOnlyList<long> ids) => Calls.Add("select " + string.Join(",", ids));

        public void Zoom(IReadOnlyList<long> ids) => Calls.Add("zoom " + string.Join(",", ids));

        public VizRefusedException? CannotAnalyze { get; set; }

        public void CheckCanColor()
        {
        }

        public void CheckCanAnalyze()
        {
            if (CannotAnalyze != null)
            {
                throw CannotAnalyze;
            }
        }

        /// <summary>Takes the frame back when the work throws, as a rolled-back transaction group does.</summary>
        public void AsOne(string name, Action body)
        {
            var before = Frame;
            try
            {
                body();
            }
            catch (Exception)
            {
                Frame = before;
                throw;
            }
        }

        public bool ShowsFrame(long viewId) => viewId == View?.Id && Frame != null;

        public bool OpenFrame(string title)
        {
            var opened = Frame == null;
            Frame = title;
            Calls.Add("frame " + title);
            return opened;
        }

        public void Color(string title, IReadOnlyList<ColorOverride> overrides, bool add)
        {
            Calls.Add("color");
            Overrides = overrides;
            Added = add;
        }

        public List<string> ResetView()
        {
            Calls.Add("reset");
            Frame = null;
            return new List<string> { "frame" };
        }

        public AnalysisOutcome ShowAnalysis(AnalysisPlan plan)
        {
            if (AnalysisRefusal != null)
            {
                throw AnalysisRefusal;
            }
            Plan = plan;
            return new AnalysisOutcome { Shown = plan.Values.Count + plan.Samples.Count, StyleName = "S" };
        }

        public bool ClearAnalysis()
        {
            var had = HasAnalysis;
            HasAnalysis = false;
            return had;
        }
    }
}
