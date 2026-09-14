using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using RvtDevHarness.Protocol;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    [TestFixture]
    public class PendingChangeStoreTests
    {
        private static PreviewMesh MakeMesh(int triangles = 1, string overlay = "drawn")
        {
            return new PreviewMesh
            {
                Positions = new float[] { 0, 0, 0 },
                Normals = new float[] { 0, 0, 1 },
                Indices = new int[] { 0, 0, 0 },
                BoundsMin = new double[] { 0, 0, 0 },
                BoundsMax = new double[] { 1, 1, 1 },
                TriangleCount = triangles,
                OverlayMode = overlay,
            };
        }

        private static PendingOption MakeOption(
            string label = "option",
            byte[]? bytes = null,
            string className = "Snippet.Impl",
            long added = 1,
            long modified = 0,
            long deleted = 0,
            PreviewMesh? mesh = null)
        {
            bytes ??= new byte[] { 1, 2, 3 };
            return new PendingOption(
                label,
                bytes,
                null,
                className,
                "stamp",
                new Dictionary<string, object?> { ["note"] = "x" },
                mesh ?? MakeMesh(),
                added,
                modified,
                deleted,
                DateTime.UtcNow);
        }

        [Test]
        public void FreshStore_IsNone_WithNoSelection()
        {
            var store = new PendingChangeStore();

            Assert.That(store.State, Is.EqualTo(PendingChangeStates.None));
            Assert.That(store.SelectedIndex, Is.EqualTo(-1));
            Assert.That(store.OptionCount, Is.EqualTo(0));
            Assert.That(store.Selected, Is.Null);
            Assert.That(store.CreatedUtc, Is.Null);
            Assert.That(store.LastResolved, Is.Null);
        }

        [Test]
        public void Replace_MakesTheSetAwaitingHuman_AtIndexZero()
        {
            var store = new PendingChangeStore();
            var option = MakeOption();

            var index = store.Replace(option);

            Assert.That(index, Is.EqualTo(0));
            Assert.That(store.State, Is.EqualTo(PendingChangeStates.AwaitingHuman));
            Assert.That(store.SelectedIndex, Is.EqualTo(0));
            Assert.That(store.OptionCount, Is.EqualTo(1));
            Assert.That(store.Selected, Is.SameAs(option));
        }

        [Test]
        public void Append_WhileAwaiting_AddsOption_SelectedStaysPut()
        {
            var store = new PendingChangeStore();
            var first = MakeOption("first");
            var second = MakeOption("second");
            store.Replace(first);

            var index = store.Append(second);

            Assert.That(index, Is.EqualTo(1));
            Assert.That(store.OptionCount, Is.EqualTo(2));
            Assert.That(store.SelectedIndex, Is.EqualTo(0));
            Assert.That(store.Selected, Is.SameAs(first));
        }

        [Test]
        public void Append_WhenNotAwaiting_BehavesAsReplace()
        {
            var store = new PendingChangeStore();
            var option = MakeOption();

            var index = store.Append(option);

            Assert.That(index, Is.EqualTo(0));
            Assert.That(store.State, Is.EqualTo(PendingChangeStates.AwaitingHuman));
            Assert.That(store.OptionCount, Is.EqualTo(1));
        }

        [Test]
        public void NextAndPrev_Wrap_AndReturnFalse_WithOneOption()
        {
            var store = new PendingChangeStore();
            store.Replace(MakeOption("only"));

            Assert.That(store.Next(), Is.False);
            Assert.That(store.Prev(), Is.False);
            Assert.That(store.SelectedIndex, Is.EqualTo(0));
        }

        [Test]
        public void Next_WrapsAroundWithMultipleOptions()
        {
            var store = new PendingChangeStore();
            store.Replace(MakeOption("a"));
            store.Append(MakeOption("b"));

            Assert.That(store.Next(), Is.True);
            Assert.That(store.SelectedIndex, Is.EqualTo(1));
            Assert.That(store.Next(), Is.True);
            Assert.That(store.SelectedIndex, Is.EqualTo(0));
        }

        [Test]
        public void Prev_WrapsAroundWithMultipleOptions()
        {
            var store = new PendingChangeStore();
            store.Replace(MakeOption("a"));
            store.Append(MakeOption("b"));

            Assert.That(store.Prev(), Is.True);
            Assert.That(store.SelectedIndex, Is.EqualTo(1));
        }

        [Test]
        public void TryBeginAccept_False_WhenNothingPending()
        {
            var store = new PendingChangeStore();

            var ok = store.TryBeginAccept(out var option);

            Assert.That(ok, Is.False);
            Assert.That(option, Is.Null);
        }

        [Test]
        public void TryBeginAccept_False_AfterReject()
        {
            var store = new PendingChangeStore();
            store.Replace(MakeOption());
            store.Resolve(PendingChangeStates.Rejected, null);

            var ok = store.TryBeginAccept(out var option);

            Assert.That(ok, Is.False);
            Assert.That(option, Is.Null);
        }

        [Test]
        public void TryBeginAccept_True_WhenAwaitingHuman()
        {
            var store = new PendingChangeStore();
            var opt = MakeOption();
            store.Replace(opt);

            var ok = store.TryBeginAccept(out var option);

            Assert.That(ok, Is.True);
            Assert.That(option, Is.SameAs(opt));
            // Does not itself change state.
            Assert.That(store.State, Is.EqualTo(PendingChangeStates.AwaitingHuman));
        }

        [Test]
        public void Resolve_Accepted_RecordsLastResolved_AndEmptiesOptions()
        {
            var store = new PendingChangeStore();
            var option = MakeOption("chosen");
            store.Replace(option);

            store.Resolve(PendingChangeStates.Accepted, null);

            Assert.That(store.State, Is.EqualTo(PendingChangeStates.Accepted));
            Assert.That(store.OptionCount, Is.EqualTo(0));
            Assert.That(store.SelectedIndex, Is.EqualTo(-1));
            Assert.That(store.LastResolved, Is.Not.Null);
            Assert.That(store.LastResolved!.Id, Is.EqualTo(option.Id));
            Assert.That(store.LastResolved!.Label, Is.EqualTo("chosen"));
            Assert.That(store.LastResolved!.State, Is.EqualTo(PendingChangeStates.Accepted));
        }

        [Test]
        public void Resolve_InvalidState_Throws()
        {
            var store = new PendingChangeStore();
            store.Replace(MakeOption());

            Assert.Throws<ArgumentException>(() => store.Resolve("not-a-real-state", null));
        }

        [Test]
        public void MarkStale_OnlyWhenAwaiting()
        {
            var store = new PendingChangeStore();

            store.MarkStale();
            Assert.That(store.State, Is.EqualTo(PendingChangeStates.None));

            store.Replace(MakeOption());
            store.MarkStale();

            Assert.That(store.State, Is.EqualTo(PendingChangeStates.Stale));
            Assert.That(store.OptionCount, Is.EqualTo(0));
        }

        [Test]
        public void MarkTamper_OnlyWhenAwaiting()
        {
            var store = new PendingChangeStore();

            store.MarkTamper();
            Assert.That(store.State, Is.EqualTo(PendingChangeStates.None));

            store.Replace(MakeOption());
            store.MarkTamper();

            Assert.That(store.State, Is.EqualTo(PendingChangeStates.DiscardedTamper));
        }

        [Test]
        public void Clear_ReturnsFalse_WhenNothingPending()
        {
            var store = new PendingChangeStore();

            Assert.That(store.Clear(), Is.False);
        }

        [Test]
        public void Clear_ReturnsTrue_AndResolvesAsCleared_WhenAwaiting()
        {
            var store = new PendingChangeStore();
            store.Replace(MakeOption());

            Assert.That(store.Clear(), Is.True);
            Assert.That(store.State, Is.EqualTo(PendingChangeStates.Cleared));
        }

        [Test]
        public void Replace_OverAnAwaitingSet_RecordsLastResolvedAsCleared()
        {
            var store = new PendingChangeStore();
            var first = MakeOption("first");
            store.Replace(first);

            var second = MakeOption("second");
            store.Replace(second);

            Assert.That(store.LastResolved, Is.Not.Null);
            Assert.That(store.LastResolved!.Id, Is.EqualTo(first.Id));
            Assert.That(store.LastResolved!.State, Is.EqualTo(PendingChangeStates.Cleared));
            Assert.That(store.OptionCount, Is.EqualTo(1));
            Assert.That(store.Selected, Is.SameAs(second));
        }

        [Test]
        public void ComputeId_IsDeterministic()
        {
            var bytes = new byte[] { 9, 8, 7 };

            var a = PendingOption.ComputeId(bytes, "Foo.Bar");
            var b = PendingOption.ComputeId(bytes, "Foo.Bar");

            Assert.That(a, Is.EqualTo(b));
        }

        [Test]
        public void ComputeId_IsStableAcrossSeparateEqualInputs()
        {
            // Same content, different array instances: the id must be a function of the bytes, not identity.
            var a = PendingOption.ComputeId(new byte[] { 0x41, 0x42 }, "Foo.Bar");
            var b = PendingOption.ComputeId(new byte[] { 0x41, 0x42 }, "Foo.Bar");

            Assert.That(a, Is.EqualTo(b));
        }

        [Test]
        public void ComputeId_DoesNotCollideWhenTheFieldBoundaryMoves()
        {
            // A bare bytes||UTF8(className) concatenation hashes these two identically ("AB" + "C" vs
            // "A" + "BC"), so two different accepted change sets would share one id. The length prefix
            // is what keeps the boundary part of the hashed input.
            var shiftedRight = PendingOption.ComputeId(new byte[] { 0x41, 0x42 }, "C");
            var shiftedLeft = PendingOption.ComputeId(new byte[] { 0x41 }, "BC");

            Assert.That(shiftedRight, Is.Not.EqualTo(shiftedLeft));
        }

        [Test]
        public void ComputeId_DiffersWhenClassNameDiffers()
        {
            var bytes = new byte[] { 9, 8, 7 };

            var a = PendingOption.ComputeId(bytes, "Foo.Bar");
            var b = PendingOption.ComputeId(bytes, "Foo.Baz");

            Assert.That(a, Is.Not.EqualTo(b));
        }

        [Test]
        public void Describe_OptionCarries_TrianglesAndOverlayFromMesh()
        {
            var store = new PendingChangeStore();
            store.Replace(MakeOption(mesh: MakeMesh(triangles: 42, overlay: "bbox-only")));

            var describe = store.Describe();
            var options = (List<Dictionary<string, object?>>)describe["options"]!;

            Assert.That(options[0]["triangles"], Is.EqualTo(42L));
            Assert.That(options[0]["overlay"], Is.EqualTo("bbox-only"));
        }

        [Test]
        public void Describe_NeverContainsAByteArrayOrPreviewMesh()
        {
            var store = new PendingChangeStore();
            store.Replace(MakeOption());
            store.Append(MakeOption("second"));

            var describe = store.Describe();

            AssertNoForbiddenTypes(describe);
        }

        private static void AssertNoForbiddenTypes(object? value)
        {
            switch (value)
            {
                case null:
                case string:
                case bool:
                case long:
                case int:
                    return;
                case IDictionary<string, object?> dict:
                    foreach (var kvp in dict)
                    {
                        AssertNoForbiddenTypes(kvp.Value);
                    }
                    return;
                case IEnumerable enumerable and not string:
                    foreach (var item in enumerable)
                    {
                        AssertNoForbiddenTypes(item);
                    }
                    return;
                default:
                    Assert.Fail($"Describe() contained a disallowed value type: {value.GetType()}");
                    return;
            }
        }
    }
}
