using NUnit.Framework;
using RvtDevHarness.Protocol;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    [TestFixture]
    public class PreviewOverlayStoreTests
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

        [Test]
        public void FreshStore_HasNoMesh()
        {
            var store = new PreviewOverlayStore();

            Assert.That(store.Current, Is.Null);
            Assert.That(store.HasMesh, Is.False);
            Assert.That(store.Version, Is.EqualTo(0));
        }

        [Test]
        public void Set_BumpsVersionAndHasMesh()
        {
            var store = new PreviewOverlayStore();
            var mesh = MakeMesh();

            store.Set(mesh);

            Assert.That(store.Current, Is.SameAs(mesh));
            Assert.That(store.HasMesh, Is.True);
            Assert.That(store.Version, Is.EqualTo(1));
        }

        [Test]
        public void Clear_WhenEmpty_DoesNotBumpVersion()
        {
            var store = new PreviewOverlayStore();

            store.Clear();

            Assert.That(store.Version, Is.EqualTo(0));
            Assert.That(store.HasMesh, Is.False);
        }

        [Test]
        public void Clear_AfterSet_ClearsAndBumpsVersion()
        {
            var store = new PreviewOverlayStore();
            store.Set(MakeMesh());

            store.Clear();

            Assert.That(store.Current, Is.Null);
            Assert.That(store.HasMesh, Is.False);
            Assert.That(store.Version, Is.EqualTo(2));
        }

        [Test]
        public void SetNull_ClearsTheMesh()
        {
            var store = new PreviewOverlayStore();
            store.Set(MakeMesh());

            store.Set(null);

            Assert.That(store.Current, Is.Null);
            Assert.That(store.HasMesh, Is.False);
            Assert.That(store.Version, Is.EqualTo(2));
        }

        [Test]
        public void Current_ReturnsWhatWasSet()
        {
            var store = new PreviewOverlayStore();
            var mesh = MakeMesh();

            store.Set(mesh);

            Assert.That(store.Current, Is.SameAs(mesh));
        }

        [Test]
        public void TryGet_WhenEmpty_IsFalseWithNoMeshAndTheCurrentVersion()
        {
            var store = new PreviewOverlayStore();

            Assert.That(store.TryGet(out var mesh, out var version), Is.False);
            Assert.That(mesh, Is.Null);
            Assert.That(version, Is.EqualTo(0));

            store.Set(MakeMesh());
            store.Clear();

            Assert.That(store.TryGet(out var clearedMesh, out var clearedVersion), Is.False);
            Assert.That(clearedMesh, Is.Null);
            Assert.That(clearedVersion, Is.EqualTo(2), "a cleared store still reports the live version");
        }

        [Test]
        public void TryGet_ReturnsTheMeshAndItsOwnVersionTogether()
        {
            var store = new PreviewOverlayStore();
            var first = MakeMesh();
            var second = MakeMesh();

            store.Set(first);
            Assert.That(store.TryGet(out var got, out var version), Is.True);
            Assert.That(got, Is.SameAs(first));
            Assert.That(version, Is.EqualTo(store.Version));
            Assert.That(version, Is.EqualTo(1));

            store.Set(second);
            Assert.That(store.TryGet(out var got2, out var version2), Is.True);
            Assert.That(got2, Is.SameAs(second), "the mesh must be the one the version belongs to");
            Assert.That(version2, Is.EqualTo(2));
        }

        [Test]
        public void PreviewOverlayState_Store_IsAProcessWideSingleton()
        {
            Assert.That(PreviewOverlayState.Store, Is.SameAs(PreviewOverlayState.Store));
        }
    }
}
