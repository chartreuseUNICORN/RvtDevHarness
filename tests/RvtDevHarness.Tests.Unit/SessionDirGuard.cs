using System;
using System.IO;
using NUnit.Framework;
using RvtDevHarness.Protocol;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// Points the whole suite at a temporary session folder. CLI verbs delete the session files of processes that
    /// are not running, and most tests fake the process list: one that forgot to redirect the folder deleted the
    /// files of the developer's open Revits. Fixtures may still set their own folder; they restore this one.
    /// </summary>
    [SetUpFixture]
    public sealed class SessionDirGuard
    {
        private string _dir = string.Empty;
        private string? _original;

        [OneTimeSetUp]
        public void Redirect()
        {
            _dir = Path.Combine(Path.GetTempPath(), "RvtDevHarnessTests", "guard-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _original = SessionStamp.BaseDirOverride;
            SessionStamp.BaseDirOverride = _dir;
        }

        [OneTimeTearDown]
        public void Restore()
        {
            SessionStamp.BaseDirOverride = _original;
            Directory.Delete(_dir, recursive: true);
        }
    }
}
