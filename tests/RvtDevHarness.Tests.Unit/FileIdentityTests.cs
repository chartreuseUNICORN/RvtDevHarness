using System;
using System.IO;
using System.Runtime.InteropServices;
using NUnit.Framework;
using RvtDevHarness.Core.Docs;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// <see cref="FileIdentity"/> against real temp files: identity is volume serial + file index, so aliases of one
    /// file (hard link, admin share) compare as the same file and anything unreadable is Unknown.
    /// </summary>
    [TestFixture]
    public class FileIdentityTests
    {
        private string _temp = string.Empty;

        [SetUp]
        public void SetUp()
        {
            _temp = Path.Combine(Path.GetTempPath(), "rvth-fileid-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_temp);
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                Directory.Delete(_temp, true);
            }
            catch (IOException)
            {
            }
        }

        private string NewFile(string name)
        {
            var path = Path.Combine(_temp, name);
            File.WriteAllText(path, name);
            return path;
        }

        [Test]
        public void SamePath_IsSameFile()
        {
            var file = NewFile("a.rvt");

            Assert.That(FileIdentity.Compare(file, file), Is.EqualTo(FileIdentityResult.SameFile));
        }

        [Test]
        public void TwoDifferentFiles_AreDifferentFile()
        {
            var a = NewFile("a.rvt");
            var b = NewFile("b.rvt");

            Assert.That(FileIdentity.Compare(a, b), Is.EqualTo(FileIdentityResult.DifferentFile));
        }

        [Test]
        public void MissingFile_IsUnknown()
        {
            var a = NewFile("a.rvt");
            var missing = Path.Combine(_temp, "missing.rvt");

            Assert.That(FileIdentity.Compare(a, missing), Is.EqualTo(FileIdentityResult.Unknown));
            Assert.That(FileIdentity.Compare(missing, a), Is.EqualTo(FileIdentityResult.Unknown));
        }

        [Test]
        public void EmptyOrNull_IsUnknown()
        {
            var a = NewFile("a.rvt");

            Assert.That(FileIdentity.Compare(a, ""), Is.EqualTo(FileIdentityResult.Unknown));
            Assert.That(FileIdentity.Compare(null, a), Is.EqualTo(FileIdentityResult.Unknown));
        }

        [Test]
        public void FileHeldOpenByAnotherWriter_IsStillIdentified()
        {
            var a = NewFile("a.rvt");
            using (new FileStream(a, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                Assert.That(FileIdentity.Compare(a, a), Is.EqualTo(FileIdentityResult.SameFile));
            }
        }

        [Test]
        public void HardLink_IsSameFile()
        {
            var a = NewFile("a.rvt");
            var link = Path.Combine(_temp, "link.rvt");
            if (!CreateHardLink(link, a, IntPtr.Zero))
            {
                Assert.Ignore("CreateHardLink failed (win32 " + Marshal.GetLastWin32Error() + ")");
            }

            Assert.That(PathRulesSamePath(a, link), Is.False);
            Assert.That(FileIdentity.Compare(a, link), Is.EqualTo(FileIdentityResult.SameFile));
        }

        [Test]
        public void AdminShareAlias_IsSameFile()
        {
            var a = NewFile("a.rvt");
            var full = Path.GetFullPath(a);
            if (full.Length < 3 || full[1] != ':' || full[2] != '\\')
            {
                Assert.Ignore("temp path is not on a drive letter: " + full);
            }

            var unc = @"\\localhost\" + full[0] + "$" + full.Substring(2);
            if (!File.Exists(unc))
            {
                Assert.Ignore("admin share not reachable: " + unc);
            }

            Assert.That(PathRulesSamePath(a, unc), Is.False);
            Assert.That(FileIdentity.Compare(unc, a), Is.EqualTo(FileIdentityResult.SameFile));
        }

        private static bool PathRulesSamePath(string a, string b) => PathRules.SamePath(a, b);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);
    }
}
