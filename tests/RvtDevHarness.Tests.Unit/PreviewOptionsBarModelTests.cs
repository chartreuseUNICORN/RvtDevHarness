using System;
using System.Collections.Generic;
using NUnit.Framework;
using RvtDevHarness.Protocol;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Dogfoods the change-preview options bar's visible behaviour Revit-free, the same way
    /// <c>PreviewOverlayStyleTests</c> dogfoods the overlay style. <c>PreviewOptionsBar</c> itself is WPF
    /// against Revit's ribbon tree and only a live Revit can exercise it; everything a human actually reads
    /// off the bar — whether it is there at all, whether it offers <c>&lt;&lt;</c>/<c>&gt;&gt;</c>, and what
    /// the caption claims about the pending set — is decided here and asserted here.
    /// </summary>
    [TestFixture]
    public sealed class PreviewOptionsBarModelTests
    {
        private static PreviewMesh MakeMesh()
        {
            return new PreviewMesh
            {
                Positions = new float[] { 0, 0, 0 },
                Normals = new float[] { 0, 0, 1 },
                Indices = new int[] { 0, 0, 0 },
                BoundsMin = new double[] { 0, 0, 0 },
                BoundsMax = new double[] { 1, 1, 1 },
                TriangleCount = 1,
                OverlayMode = "drawn",
            };
        }

        private static PendingOption MakeOption(string label, byte[] bytes, long added = 3, long modified = 1, long deleted = 0)
        {
            return new PendingOption(
                label,
                bytes,
                null,
                "Snippet.Impl",
                "stamp",
                new Dictionary<string, object?> { ["note"] = "x" },
                MakeMesh(),
                added,
                modified,
                deleted,
                DateTime.UtcNow);
        }

        [Test]
        public void NotAwaitingHuman_HidesTheBar()
        {
            foreach (var state in new[]
            {
                PendingChangeStates.None,
                PendingChangeStates.Accepted,
                PendingChangeStates.AcceptedDiverged,
                PendingChangeStates.Rejected,
                PendingChangeStates.Cleared,
                PendingChangeStates.Stale,
                PendingChangeStates.DiscardedTamper,
                null,
            })
            {
                var model = PreviewOptionsBarModel.From(state, 2, 0, "north wall", 3, 1, 0);

                Assert.Multiple(() =>
                {
                    Assert.That(model.Visible, Is.False, "state=" + (state ?? "(null)"));
                    Assert.That(model.ShowCycle, Is.False, "state=" + (state ?? "(null)"));
                    Assert.That(model.Caption, Is.Empty, "state=" + (state ?? "(null)"));
                    Assert.That(model.Position, Is.Zero, "state=" + (state ?? "(null)"));
                    Assert.That(model.Count, Is.Zero, "state=" + (state ?? "(null)"));
                });
            }
        }

        [Test]
        public void AwaitingHumanWithNoOptions_HidesTheBar()
        {
            var model = PreviewOptionsBarModel.From(PendingChangeStates.AwaitingHuman, 0, -1, "north wall", 3, 1, 0);

            Assert.That(model.Visible, Is.False);
        }

        [Test]
        public void SingleOption_ShowsTheBarWithoutCycling()
        {
            var model = PreviewOptionsBarModel.From(PendingChangeStates.AwaitingHuman, 1, 0, "north wall", 3, 1, 0);

            Assert.Multiple(() =>
            {
                Assert.That(model.Visible, Is.True);
                Assert.That(model.ShowCycle, Is.False);
                Assert.That(model.Position, Is.EqualTo(1));
                Assert.That(model.Count, Is.EqualTo(1));
                Assert.That(model.Caption, Does.Contain("(1 of 1)"));
                Assert.That(model.Caption, Does.Contain("'north wall'"));
                Assert.That(
                    model.Caption,
                    Is.EqualTo("RvtDevHarness proposed change: 'north wall' (1 of 1)  +3 ~1 -0"));
            });
        }

        [Test]
        public void ThreeOptions_ShowCyclingAndThePositionOfTheSelectedOne()
        {
            var model = PreviewOptionsBarModel.From(PendingChangeStates.AwaitingHuman, 3, 1, "north wall", 3, 1, 0);

            Assert.Multiple(() =>
            {
                Assert.That(model.Visible, Is.True);
                Assert.That(model.ShowCycle, Is.True);
                Assert.That(model.Position, Is.EqualTo(2));
                Assert.That(model.Count, Is.EqualTo(3));
                Assert.That(
                    model.Caption,
                    Is.EqualTo("RvtDevHarness proposed change: 'north wall' (2 of 3)  +3 ~1 -0"));
            });
        }

        [Test]
        public void EmptyOrWhitespaceLabel_DropsTheQuotesEntirely()
        {
            foreach (var label in new[] { null, string.Empty, "   ", "\t" })
            {
                var model = PreviewOptionsBarModel.From(PendingChangeStates.AwaitingHuman, 1, 0, label, 0, 0, 0);

                Assert.Multiple(() =>
                {
                    Assert.That(model.Caption, Does.Not.Contain("'"), "label=" + (label ?? "(null)"));
                    Assert.That(
                        model.Caption,
                        Is.EqualTo("RvtDevHarness proposed change: (1 of 1)  +0 ~0 -0"),
                        "label=" + (label ?? "(null)"));
                });
            }
        }

        [Test]
        public void LongLabel_IsTrimmedAndElidedAtFortyCharacters()
        {
            var label = "  " + new string('x', 60) + "  ";

            var model = PreviewOptionsBarModel.From(PendingChangeStates.AwaitingHuman, 1, 0, label, 1, 0, 0);

            var expected = new string('x', 39) + "…";
            Assert.Multiple(() =>
            {
                Assert.That(model.Caption, Does.Contain("'" + expected + "'"));
                Assert.That(
                    model.Caption,
                    Is.EqualTo("RvtDevHarness proposed change: '" + expected + "' (1 of 1)  +1 ~0 -0"));
            });
        }

        [Test]
        public void LabelOfExactlyFortyCharacters_IsNotElided()
        {
            var label = new string('y', 40);

            var model = PreviewOptionsBarModel.From(PendingChangeStates.AwaitingHuman, 1, 0, label, 1, 0, 0);

            Assert.That(model.Caption, Does.Contain("'" + label + "'"));
            Assert.That(model.Caption, Does.Not.Contain("…"));
        }

        [TestCase(-5, 1)]
        [TestCase(-1, 1)]
        [TestCase(0, 1)]
        [TestCase(2, 3)]
        [TestCase(3, 3)]
        [TestCase(99, 3)]
        public void OutOfRangeSelectedIndex_IsClampedIntoTheValidRange(int selectedIndex, int expectedPosition)
        {
            var model = PreviewOptionsBarModel.From(PendingChangeStates.AwaitingHuman, 3, selectedIndex, "l", 0, 0, 0);

            Assert.Multiple(() =>
            {
                Assert.That(model.Position, Is.EqualTo(expectedPosition));
                Assert.That(model.Caption, Does.Contain("(" + expectedPosition + " of 3)"));
            });
        }

        [Test]
        public void Counts_AreRenderedAsPlusTildeMinusInInvariantCulture()
        {
            var model = PreviewOptionsBarModel.From(PendingChangeStates.AwaitingHuman, 1, 0, "l", 3, 1, 0);

            Assert.That(model.Caption, Does.EndWith("  +3 ~1 -0"));
        }

        [Test]
        public void NullStore_HidesTheBar()
        {
            var model = PreviewOptionsBarModel.From((PendingChangeStore?)null);

            Assert.That(model.Visible, Is.False);
        }

        // ---- ribbon UI cleanup: prompting colour and the hidden-by-default fallback buttons ----

        [Test]
        public void PromptingAndIdleBackgrounds_AreTheSpecifiedColours()
        {
            Assert.That(PreviewOptionsBarModel.PromptingBackgroundRgb, Is.EqualTo(0x9BCCC7));
            Assert.That(PreviewOptionsBarModel.IdleBackgroundRgb, Is.EqualTo(0xF0F0F0));
        }

        [TestCase(1)]
        [TestCase(3)]
        public void PendingChange_IsPrompting_AndPaintsTheStripTeal(int options)
        {
            var model = PreviewOptionsBarModel.From(PendingChangeStates.AwaitingHuman, options, 0, "north wall", 3, 1, 0);

            Assert.That(model.IsPrompting, Is.True);
            Assert.That(model.BackgroundRgb, Is.EqualTo(PreviewOptionsBarModel.PromptingBackgroundRgb));
        }

        [Test]
        public void NothingPending_IsNotPrompting_AndKeepsTheIdleGrey()
        {
            var models = new List<PreviewOptionsBarModel>
            {
                PreviewOptionsBarModel.From((PendingChangeStore?)null),
                PreviewOptionsBarModel.From(PendingChangeStates.AwaitingHuman, 0, -1, "x", 0, 0, 0),
                PreviewOptionsBarModel.From(PendingChangeStates.Accepted, 2, 0, "x", 0, 0, 0),
                PreviewOptionsBarModel.From(PendingChangeStates.Stale, 1, 0, "x", 0, 0, 0),
                PreviewOptionsBarModel.From(null, 1, 0, "x", 0, 0, 0),
            };

            foreach (var model in models)
            {
                Assert.That(model.IsPrompting, Is.False);
                Assert.That(model.BackgroundRgb, Is.EqualTo(PreviewOptionsBarModel.IdleBackgroundRgb));
            }
        }

        // The four Accept/Reject/Prev/Next ribbon buttons are hidden by default: shown ONLY while a change is
        // pending and the bar is not on screen showing it, so a pending change is never stranded and the human
        // never has two decision surfaces at once.
        [TestCase(true, false, true, TestName = "Fallback_PendingAndBarNotShowing_ShowsTheButtons")]
        [TestCase(true, true, false, TestName = "Fallback_PendingAndBarShowing_HidesTheButtons")]
        [TestCase(false, false, false, TestName = "Fallback_NothingPendingAndNoBar_HidesTheButtons")]
        [TestCase(false, true, false, TestName = "Fallback_NothingPendingButBarStillUp_HidesTheButtons")]
        public void FallbackButtons_ShowOnlyWhenPendingAndTheBarIsNotShowing(bool pending, bool barShowing, bool expected)
        {
            var model = pending
                ? PreviewOptionsBarModel.From(PendingChangeStates.AwaitingHuman, 2, 0, "x", 1, 0, 0)
                : PreviewOptionsBarModel.From(PendingChangeStates.None, 0, -1, null, 0, 0, 0);

            Assert.That(model.ShowFallbackButtons(barShowing), Is.EqualTo(expected));
        }

        [Test]
        public void StoreOverload_AgreesWithThePrimitiveOverloadAcrossAWholeLifecycle()
        {
            var store = new PendingChangeStore();

            // Fresh store: nothing has ever been previewed.
            AssertAgrees(store);
            Assert.That(PreviewOptionsBarModel.From(store).Visible, Is.False);

            // One option pending.
            store.Replace(MakeOption("north wall", new byte[] { 1 }, 3, 1, 0));
            AssertAgrees(store);
            var single = PreviewOptionsBarModel.From(store);
            Assert.Multiple(() =>
            {
                Assert.That(single.Visible, Is.True);
                Assert.That(single.ShowCycle, Is.False);
                Assert.That(single.Caption, Is.EqualTo("RvtDevHarness proposed change: 'north wall' (1 of 1)  +3 ~1 -0"));
            });

            // Three options; cycle to the second.
            store.Append(MakeOption("south wall", new byte[] { 2 }, 1, 0, 0));
            store.Append(MakeOption("east wall", new byte[] { 3 }, 0, 0, 2));
            Assert.That(store.Next(), Is.True);
            AssertAgrees(store);
            var cycled = PreviewOptionsBarModel.From(store);
            Assert.Multiple(() =>
            {
                Assert.That(cycled.ShowCycle, Is.True);
                Assert.That(cycled.Caption, Is.EqualTo("RvtDevHarness proposed change: 'south wall' (2 of 3)  +1 ~0 -0"));
            });

            // Resolved: the bar goes away again.
            store.Resolve(PendingChangeStates.Accepted, null);
            AssertAgrees(store);
            Assert.That(PreviewOptionsBarModel.From(store).Visible, Is.False);

            store.ResetForTests();
            AssertAgrees(store);
        }

        /// <summary>Asserts the store overload is exactly the primitive overload applied to that store's snapshot.</summary>
        private static void AssertAgrees(PendingChangeStore store)
        {
            var selected = store.Selected;
            var expected = PreviewOptionsBarModel.From(
                store.State,
                store.OptionCount,
                store.SelectedIndex,
                selected?.Label,
                selected?.Added ?? 0L,
                selected?.Modified ?? 0L,
                selected?.Deleted ?? 0L);

            var actual = PreviewOptionsBarModel.From(store);

            Assert.Multiple(() =>
            {
                Assert.That(actual.Visible, Is.EqualTo(expected.Visible), "Visible (state=" + store.State + ")");
                Assert.That(actual.ShowCycle, Is.EqualTo(expected.ShowCycle), "ShowCycle (state=" + store.State + ")");
                Assert.That(actual.Caption, Is.EqualTo(expected.Caption), "Caption (state=" + store.State + ")");
                Assert.That(actual.Position, Is.EqualTo(expected.Position), "Position (state=" + store.State + ")");
                Assert.That(actual.Count, Is.EqualTo(expected.Count), "Count (state=" + store.State + ")");
            });
        }
    }
}
