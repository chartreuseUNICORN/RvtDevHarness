using System;
using System.Collections.Generic;
using System.Net;
using NUnit.Framework;
using RvtDevHarness.Shim;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The loopback port probe (design §4). These tests bind REAL <see cref="HttpListener"/>s, because
    /// the behaviour under test is exactly what http.sys does on a conflict — a mock would prove
    /// nothing. They use a high, otherwise-unused range (52100+) rather than the shim's own 51100 base
    /// so a running shim on this machine cannot influence them, and every listener is closed in a
    /// finally.
    ///
    /// Observed while writing these (worth knowing before touching HttpPortProbe): a failed
    /// <see cref="HttpListener.Start"/> DISPOSES the listener, on net48 and net8 alike. That is why the
    /// probe takes a factory and builds a fresh listener per attempt — reusing one instance would make
    /// the second attempt throw ObjectDisposedException instead of trying the next port.
    /// </summary>
    [TestFixture]
    public class HttpPortProbeTests
    {
        private static readonly Action<string, Exception?> NoLog = (_, __) => { };

        [Test]
        public void TryBind_BindsTheFirstFreeLoopbackPort()
        {
            const int basePort = 52100;
            HttpListener? bound = null;
            try
            {
                var port = HttpPortProbe.TryBind(() => new HttpListener(), basePort, 10, NoLog, out bound);

                if (port == 0)
                {
                    Assert.Ignore(
                        "No loopback port in " + basePort + "-" + (basePort + 9) + " could be bound on this machine. " +
                        "If this is an access-denied failure, the account needs a `netsh http add urlacl` reservation.");
                }

                Assert.That(port, Is.InRange(basePort, basePort + 9));
                Assert.That(bound, Is.Not.Null);
                Assert.That(bound!.IsListening, Is.True);
                Assert.That(bound.Prefixes, Has.Exactly(1).EqualTo(HttpRouting.PrefixFor(port)));
            }
            finally
            {
                Close(bound);
            }
        }

        [Test]
        public void TryBind_SkipsAPortAlreadyHeldByAnotherListener()
        {
            const int basePort = 52120;
            HttpListener? occupant = null;
            HttpListener? bound = null;
            try
            {
                // Confirm the port we EXPECT the probe to fall through to is free right now, so a
                // stray occupant elsewhere on the machine cannot make this assertion misleading.
                if (!IsBindable(basePort) || !IsBindable(basePort + 1))
                {
                    Assert.Ignore("Ports " + basePort + "/" + (basePort + 1) + " are not both free on this machine.");
                }

                occupant = new HttpListener();
                occupant.Prefixes.Add(HttpRouting.PrefixFor(basePort));
                occupant.Start();

                var port = HttpPortProbe.TryBind(() => new HttpListener(), basePort, 5, NoLog, out bound);

                Assert.That(port, Is.EqualTo(basePort + 1), "the probe should have stepped past the occupied base port");
                Assert.That(bound, Is.Not.Null);
                Assert.That(bound!.IsListening, Is.True);
            }
            finally
            {
                Close(bound);
                Close(occupant);
            }
        }

        [Test]
        public void TryBind_LogsEachFailedAttemptAtTheCallersLevel()
        {
            const int basePort = 52140;
            HttpListener? occupant = null;
            HttpListener? bound = null;
            var messages = new List<string>();
            try
            {
                if (!IsBindable(basePort) || !IsBindable(basePort + 1))
                {
                    Assert.Ignore("Ports " + basePort + "/" + (basePort + 1) + " are not both free on this machine.");
                }

                occupant = new HttpListener();
                occupant.Prefixes.Add(HttpRouting.PrefixFor(basePort));
                occupant.Start();

                var port = HttpPortProbe.TryBind(
                    () => new HttpListener(), basePort, 5, (message, _) => messages.Add(message), out bound);

                Assert.That(port, Is.EqualTo(basePort + 1));
                Assert.That(messages, Has.Exactly(1).Contains(HttpRouting.PrefixFor(basePort)),
                    "the skipped port should have been logged once");
            }
            finally
            {
                Close(bound);
                Close(occupant);
            }
        }

        [Test]
        public void TryBind_ReturnsZeroWhenGivenNoAttempts()
        {
            var port = HttpPortProbe.TryBind(() => new HttpListener(), 52160, 0, NoLog, out var bound);

            Assert.That(port, Is.Zero);
            Assert.That(bound, Is.Null);
        }

        [Test]
        public void TryBind_ReturnsZeroForNegativeAttempts()
        {
            var port = HttpPortProbe.TryBind(() => new HttpListener(), 52160, -5, NoLog, out var bound);

            Assert.That(port, Is.Zero);
            Assert.That(bound, Is.Null);
        }

        [Test]
        public void TryBind_ReturnsZeroWithoutThrowingWhenTheFactoryIsNull()
        {
            var port = HttpPortProbe.TryBind(null!, 52160, 5, NoLog, out var bound);

            Assert.That(port, Is.Zero);
            Assert.That(bound, Is.Null);
        }

        /// <summary>A factory that always throws must be swallowed, not surfaced: HTTP is optional.</summary>
        [Test]
        public void TryBind_ReturnsZeroWithoutThrowingWhenEveryAttemptFails()
        {
            var attempts = 0;
            var port = HttpPortProbe.TryBind(
                () => { attempts++; throw new InvalidOperationException("no listener for you"); },
                52180,
                3,
                NoLog,
                out var bound);

            Assert.That(port, Is.Zero);
            Assert.That(bound, Is.Null);
            Assert.That(attempts, Is.EqualTo(3), "every port in the range should have been attempted");
        }

        private static bool IsBindable(int port)
        {
            var listener = new HttpListener();
            try
            {
                listener.Prefixes.Add(HttpRouting.PrefixFor(port));
                listener.Start();
                return true;
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                Close(listener);
            }
        }

        private static void Close(HttpListener? listener)
        {
            if (listener == null)
            {
                return;
            }

            try
            {
                listener.Close();
            }
            catch (Exception)
            {
                // Already disposed by a failed Start(), or never started. Nothing to clean up.
            }
        }
    }
}
