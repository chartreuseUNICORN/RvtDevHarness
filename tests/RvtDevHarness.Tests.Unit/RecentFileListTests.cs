using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using RvtDevHarness.Core.Docs;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Revit's recent file list (Revit.ini, <c>[Recent File List]</c>, <c>FileN=</c>). The parser is pure and driven
    /// with strings; the reader is driven against a temp "AppData" root of the test's own.
    /// </summary>
    [TestFixture]
    public class RecentFileListTests
    {
        private string _root = string.Empty;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "rvth-recent-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                Directory.Delete(_root, true);
            }
            catch (IOException)
            {
            }
        }

        private string WriteIni(string year, string text, Encoding encoding)
        {
            var dir = Path.Combine(_root, "Autodesk", "Revit", "Autodesk Revit " + year);
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "Revit.ini");
            File.WriteAllText(path, text, encoding);   // Encoding.Unicode writes the UTF-16 LE BOM, as Revit does
            return path;
        }

        [Test]
        public void Parse_OrdersByIndexAscending()
        {
            var text = "[Recent File List]\r\nFile3=C:\\c.rvt\r\nFile1=C:\\a.rvt\r\nFile2=C:\\b.rvt\r\n";

            var entries = RecentFileList.Parse(text, out var found);

            Assert.That(found, Is.True);
            Assert.That(entries.Select(e => e.Index), Is.EqualTo(new[] { 1, 2, 3 }));
            Assert.That(entries.Select(e => e.Path), Is.EqualTo(new[] { @"C:\a.rvt", @"C:\b.rvt", @"C:\c.rvt" }));
        }

        [Test]
        public void Parse_KeepsGapsAsGaps_AndDoesNotCapTheCount()
        {
            var sb = new StringBuilder("[Recent File List]\r\nFile1=C:\\1.rvt\r\nFile5=C:\\5.rvt\r\n");
            for (var i = 10; i <= 40; i++)
            {
                sb.Append("File").Append(i).Append("=C:\\m").Append(i).Append(".rvt\r\n");
            }

            var entries = RecentFileList.Parse(sb.ToString(), out _);

            Assert.That(entries[0].Index, Is.EqualTo(1));
            Assert.That(entries[1].Index, Is.EqualTo(5));
            Assert.That(entries.Count, Is.EqualTo(2 + 31));
            Assert.That(entries.Last().Index, Is.EqualTo(40));
        }

        [Test]
        public void Parse_MissingSection_IsEmptyAndReported()
        {
            var entries = RecentFileList.Parse("[Other]\r\nFile1=C:\\a.rvt\r\n", out var found);

            Assert.That(found, Is.False);
            Assert.That(entries, Is.Empty);
        }

        [Test]
        public void Parse_NullOrEmptyText_IsEmpty()
        {
            Assert.That(RecentFileList.Parse(null, out var f1), Is.Empty);
            Assert.That(f1, Is.False);
            Assert.That(RecentFileList.Parse(string.Empty, out var f2), Is.Empty);
            Assert.That(f2, Is.False);
        }

        [Test]
        public void Parse_SectionAndKeysMatchCaseInsensitively()
        {
            var entries = RecentFileList.Parse("[recent FILE list]\nfile2=C:\\b.rvt\nFILE1=C:\\a.rvt\n", out var found);

            Assert.That(found, Is.True);
            Assert.That(entries.Select(e => e.Index), Is.EqualTo(new[] { 1, 2 }));
        }

        [Test]
        public void Parse_SkipsEmptyValues_KeepsFirstDuplicate_IgnoresNonFileKeys()
        {
            var text = string.Join("\r\n", new[]
            {
                "[Recent File List]",
                "File1=",
                "File2=   ",
                "File3=C:\\first.rvt",
                "File3=C:\\second.rvt",
                "File0=C:\\zero.rvt",
                "File=C:\\none.rvt",
                "FileX=C:\\x.rvt",
                "File-4=C:\\neg.rvt",
                "Other=C:\\other.rvt",
                "; File9=C:\\comment.rvt",
                "File4 = C:\\spaced.rvt ",
            });

            var entries = RecentFileList.Parse(text, out _);

            Assert.That(entries.Select(e => e.Index), Is.EqualTo(new[] { 3, 4 }));
            Assert.That(entries[0].Path, Is.EqualTo(@"C:\first.rvt"));
            Assert.That(entries[1].Path, Is.EqualTo(@"C:\spaced.rvt"));
        }

        [Test]
        public void Parse_StopsAtTheNextSection()
        {
            var text = "[Recent File List]\r\nFile1=C:\\a.rvt\r\n[Next]\r\nFile2=C:\\b.rvt\r\n";

            var entries = RecentFileList.Parse(text, out _);

            Assert.That(entries.Select(e => e.Index), Is.EqualTo(new[] { 1 }));
        }

        [Test]
        public void Parse_ValueKeepsEverythingAfterTheFirstEquals()
        {
            var entries = RecentFileList.Parse("[Recent File List]\r\nFile1=\\\\srv\\a=b\\m.rvt\r\n", out _);

            Assert.That(entries.Single().Path, Is.EqualTo(@"\\srv\a=b\m.rvt"));
        }

        [TestCase("File1", true, 1)]
        [TestCase("file35", true, 35)]
        [TestCase("File0", false, 0)]
        [TestCase("File", false, 0)]
        [TestCase("File1a", false, 0)]
        [TestCase("File+1", false, 0)]
        [TestCase("File99999999999", false, 0)]
        [TestCase("Recent1", false, 0)]
        public void TryParseFileKey(string key, bool ok, int n)
        {
            Assert.That(RecentFileList.TryParseFileKey(key, out var parsed), Is.EqualTo(ok));
            if (ok)
            {
                Assert.That(parsed, Is.EqualTo(n));
            }
        }

        [TestCase("2024", true)]
        [TestCase("2027", true)]
        [TestCase("24", false)]
        [TestCase("20245", false)]
        [TestCase("..\\x", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void IsFourDigitYear(string? version, bool expected)
        {
            Assert.That(RecentFileList.IsFourDigitYear(version), Is.EqualTo(expected));
        }

        [Test]
        public void IniPathFor_ComposesThePerUserLocation()
        {
            Assert.That(RecentFileList.IniPathFor("2024", @"C:\Users\u\AppData\Roaming"),
                Is.EqualTo(@"C:\Users\u\AppData\Roaming\Autodesk\Revit\Autodesk Revit 2024\Revit.ini"));
            Assert.That(RecentFileList.IniPathFor("20x4", @"C:\r"), Is.Null);
            Assert.That(RecentFileList.IniPathFor("2024", ""), Is.Null);
        }

        [Test]
        public void DecodeIniBytes_HandlesBomAndBomlessUtf16_AndUtf8()
        {
            const string text = "[Recent File List]\r\nFile1=C:\\ü.rvt\r\n";

            var withBom = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(text)).ToArray();
            Assert.That(RecentFileList.DecodeIniBytes(withBom), Is.EqualTo(text));
            Assert.That(RecentFileList.DecodeIniBytes(Encoding.Unicode.GetBytes(text)), Is.EqualTo(text));
            Assert.That(RecentFileList.DecodeIniBytes(Encoding.UTF8.GetBytes(text)), Is.EqualTo(text));
            Assert.That(RecentFileList.DecodeIniBytes(new byte[0]), Is.EqualTo(string.Empty));
        }

        [Test]
        public void Read_Utf16Ini_WithNonAsciiPaths_ReportsEntriesExistenceAndLastWrite()
        {
            const string nonAscii = @"C:\Projekte\Müller Straße\建筑 模型.rvt";
            var ini = WriteIni("2024",
                "[Settings]\r\nFoo=1\r\n[Recent File List]\r\nFile1=" + nonAscii + "\r\nFile2=C:\\gone.rvt\r\n",
                Encoding.Unicode);

            var snapshot = RecentFileList.Read("2024", _root, p => p == nonAscii);

            Assert.That(snapshot.IniFound, Is.True);
            Assert.That(snapshot.IniPath, Is.EqualTo(ini));
            Assert.That(snapshot.SectionFound, Is.True);
            Assert.That(snapshot.Available, Is.True);
            Assert.That(snapshot.Note, Is.Null);
            Assert.That(snapshot.IniLastWriteUtc, Is.EqualTo(File.GetLastWriteTimeUtc(ini)));
            Assert.That(snapshot.Files.Count, Is.EqualTo(2));
            Assert.That(snapshot.Files[0].Path, Is.EqualTo(nonAscii));
            Assert.That(snapshot.Files[0].Exists, Is.True);
            Assert.That(snapshot.Files[1].Exists, Is.False);
        }

        [Test]
        public void Read_MissingIni_IsNotFoundWithANote()
        {
            var snapshot = RecentFileList.Read("2025", _root, _ => true);

            Assert.That(snapshot.IniFound, Is.False);
            Assert.That(snapshot.Available, Is.False);
            Assert.That(snapshot.IniPath, Does.EndWith(@"Autodesk Revit 2025\Revit.ini"));
            Assert.That(snapshot.IniLastWriteUtc, Is.Null);
            Assert.That(snapshot.Files, Is.Empty);
            Assert.That(snapshot.Note, Does.Contain("no Revit.ini"));
        }

        [Test]
        public void Read_MissingSection_IsFoundButUnavailable_With2023Caveat()
        {
            WriteIni("2023", "[Settings]\r\nFoo=1\r\n", Encoding.Unicode);

            var snapshot = RecentFileList.Read("2023", _root, _ => true);

            Assert.That(snapshot.IniFound, Is.True);
            Assert.That(snapshot.SectionFound, Is.False);
            Assert.That(snapshot.Available, Is.False);
            Assert.That(snapshot.Files, Is.Empty);
            Assert.That(snapshot.Note, Does.Contain("no [Recent File List] section"));
            Assert.That(snapshot.Note, Does.Contain("unverified"));
        }

        [Test]
        public void Read_NonFourDigitVersion_FormsNoPath()
        {
            var snapshot = RecentFileList.Read("2024.1", _root, _ => true);

            Assert.That(snapshot.IniPath, Is.Null);
            Assert.That(snapshot.IniFound, Is.False);
            Assert.That(snapshot.Note, Does.Contain("not a four-digit year"));
        }

        [Test]
        public void Read_ExistsProbeThatThrows_IsFalseNotAFailure()
        {
            WriteIni("2024", "[Recent File List]\r\nFile1=C:\\a.rvt\r\n", Encoding.Unicode);

            var snapshot = RecentFileList.Read("2024", _root, _ => throw new IOException("network"));

            Assert.That(snapshot.Available, Is.True);
            Assert.That(snapshot.Files.Single().Exists, Is.False);
        }

        [Test]
        public void Read_UncEntries_AreNeverProbed_ExistsIsNull_LocalStillProbed()
        {
            // Audit M3: a UNC probe on the transport thread could stall all CLI traffic for an SMB timeout.
            WriteIni("2024",
                "[Recent File List]\r\nFile1=\\\\srv\\share\\a.rvt\r\nFile2=//srv/share/b.rvt\r\nFile3=C:\\local.rvt\r\n",
                Encoding.Unicode);
            var probed = new List<string>();

            var snapshot = RecentFileList.Read("2024", _root, p => { probed.Add(p); return true; });

            Assert.That(snapshot.Files.Count, Is.EqualTo(3));
            Assert.That(snapshot.Files[0].Exists, Is.Null);
            Assert.That(snapshot.Files[1].Exists, Is.Null);
            Assert.That(snapshot.Files[2].Exists, Is.True);
            Assert.That(probed, Is.EqualTo(new[] { @"C:\local.rvt" }), "only the local path is probed");
        }

        [TestCase(@"\\srv\share\a.rvt", true)]
        [TestCase(@"//srv/share/a.rvt", true)]
        [TestCase(@"C:\a.rvt", false)]
        [TestCase(@"\a.rvt", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void IsUnc(string? path, bool expected)
        {
            Assert.That(RecentFileList.IsUnc(path), Is.EqualTo(expected));
        }

        [Test]
        public void Read_IniHeldOpenForWriting_IsStillReadable()
        {
            var ini = WriteIni("2024", "[Recent File List]\r\nFile1=C:\\a.rvt\r\n", Encoding.Unicode);

            using (new FileStream(ini, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                var snapshot = RecentFileList.Read("2024", _root, _ => false);

                Assert.That(snapshot.Available, Is.True, snapshot.Note);
                Assert.That(snapshot.Files.Single().Path, Is.EqualTo(@"C:\a.rvt"));
            }
        }
    }
}
