using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using RvtDevHarness.Graph;

namespace RvtDevHarness.Tests.Unit
{
    /// <summary>
    /// The writer-preferring async read/write lease behind <see cref="GraphStore"/> (WP-KG.2a). The cases
    /// that matter are the ones a naive lock gets wrong: concurrent readers, writer preference, and a
    /// cancelled waiter that must not leak the turnstile or the reader count. Writer-versus-writer order
    /// rests on SemaphoreSlim and is deliberately not asserted.
    /// </summary>
    [TestFixture]
    public class AsyncReadWriteLeaseTests
    {
        private static readonly TimeSpan Generous = TimeSpan.FromSeconds(10);

        [Test]
        public async Task Readers_AreConcurrent()
        {
            var lease = new AsyncReadWriteLease();
            var r1 = await lease.AcquireReadAsync().WaitAsync(Generous);
            var r2 = await lease.AcquireReadAsync().WaitAsync(Generous);
            Assert.That(lease.ReadersHeld, Is.EqualTo(2));
            Assert.That(lease.WriterHeld, Is.False);

            r1.Dispose();
            Assert.That(lease.ReadersHeld, Is.EqualTo(1));
            r2.Dispose();
            Assert.That(lease.ReadersHeld, Is.EqualTo(0));
        }

        [Test]
        public async Task Writer_ExcludesReaders()
        {
            var lease = new AsyncReadWriteLease();
            var w = await lease.AcquireWriteAsync().WaitAsync(Generous);
            Assert.That(lease.WriterHeld, Is.True);

            var readTask = lease.AcquireReadAsync();
            await Task.Delay(100);
            Assert.That(readTask.IsCompleted, Is.False, "a reader must wait while the write lease is held");

            w.Dispose();
            Assert.That(lease.WriterHeld, Is.False);
            var r = await readTask.WaitAsync(Generous);
            Assert.That(lease.ReadersHeld, Is.EqualTo(1));
            r.Dispose();
        }

        [Test]
        public async Task Writer_Preference()
        {
            var lease = new AsyncReadWriteLease();
            var r1 = await lease.AcquireReadAsync().WaitAsync(Generous);

            var writeTask = lease.AcquireWriteAsync();
            await Task.Delay(50);
            Assert.That(writeTask.IsCompleted, Is.False, "the writer waits for the held reader");

            // Requested AFTER the queued writer: must not slip past it.
            var read2Task = lease.AcquireReadAsync();
            await Task.Delay(50);
            Assert.That(read2Task.IsCompleted, Is.False, "a reader arriving behind a queued writer must wait");
            Assert.That(writeTask.IsCompleted, Is.False);

            r1.Dispose();
            var w = await writeTask.WaitAsync(Generous);
            await Task.Delay(50);
            Assert.That(read2Task.IsCompleted, Is.False, "the writer is granted BEFORE the second reader");

            w.Dispose();
            var r2 = await read2Task.WaitAsync(Generous);
            r2.Dispose();
        }

        [Test]
        public async Task NoDeadlock_ManyMixed()
        {
            var lease = new AsyncReadWriteLease();
            var tasks = new List<Task>();
            for (var i = 0; i < 50; i++)
            {
                var write = i % 5 == 0;
                tasks.Add(Task.Run(async () =>
                {
                    using (write ? await lease.AcquireWriteAsync() : await lease.AcquireReadAsync())
                    {
                        await Task.Delay(1);
                    }
                }));
            }

            await Task.WhenAll(tasks).WaitAsync(Generous);
            Assert.That(lease.ReadersHeld, Is.EqualTo(0));
            Assert.That(lease.WriterHeld, Is.False);
        }

        [Test]
        public async Task CancelledWaitingWriter_ReleasesTurnstile()
        {
            var lease = new AsyncReadWriteLease();
            var r1 = await lease.AcquireReadAsync().WaitAsync(Generous);

            using (var cts = new CancellationTokenSource())
            {
                var writeTask = lease.AcquireWriteAsync(cts.Token);
                await Task.Delay(50);
                Assert.That(writeTask.IsCompleted, Is.False);

                cts.Cancel();
                Assert.CatchAsync<OperationCanceledException>(async () => await writeTask.WaitAsync(Generous));
            }

            // A leaked turnstile would hang this reader forever.
            var r2 = await lease.AcquireReadAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(lease.ReadersHeld, Is.EqualTo(2));
            r2.Dispose();
            r1.Dispose();

            // And a writer can still get in once the readers are gone.
            var w = await lease.AcquireWriteAsync().WaitAsync(TimeSpan.FromSeconds(5));
            w.Dispose();
        }

        [Test]
        public async Task CancelledFirstReader_LeavesCountZero()
        {
            var lease = new AsyncReadWriteLease();
            var w = await lease.AcquireWriteAsync().WaitAsync(Generous);

            using (var cts = new CancellationTokenSource())
            {
                var readTask = lease.AcquireReadAsync(cts.Token);
                await Task.Delay(50);
                Assert.That(readTask.IsCompleted, Is.False);

                cts.Cancel();
                Assert.CatchAsync<OperationCanceledException>(async () => await readTask.WaitAsync(Generous));
            }

            Assert.That(lease.ReadersHeld, Is.EqualTo(0));
            w.Dispose();

            var r = await lease.AcquireReadAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(lease.ReadersHeld, Is.EqualTo(1));
            r.Dispose();
        }

        [Test]
        public async Task Dispose_IsIdempotent()
        {
            var lease = new AsyncReadWriteLease();
            var r = await lease.AcquireReadAsync().WaitAsync(Generous);
            r.Dispose();
            r.Dispose();
            Assert.That(lease.ReadersHeld, Is.EqualTo(0));

            var w = await lease.AcquireWriteAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(lease.WriterHeld, Is.True);
            w.Dispose();
            w.Dispose();
            Assert.That(lease.WriterHeld, Is.False);

            // A double write-dispose must not over-release the semaphores: a second writer still excludes a reader.
            var w2 = await lease.AcquireWriteAsync().WaitAsync(TimeSpan.FromSeconds(5));
            var readTask = lease.AcquireReadAsync();
            await Task.Delay(50);
            Assert.That(readTask.IsCompleted, Is.False);
            w2.Dispose();
            (await readTask.WaitAsync(Generous)).Dispose();
        }

        [Test]
        public void PreCancelledToken_Throws()
        {
            var lease = new AsyncReadWriteLease();
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                Assert.CatchAsync<OperationCanceledException>(async () => await lease.AcquireReadAsync(cts.Token));
                Assert.CatchAsync<OperationCanceledException>(async () => await lease.AcquireWriteAsync(cts.Token));
            }

            Assert.That(lease.ReadersHeld, Is.EqualTo(0));
            Assert.That(lease.WriterHeld, Is.False);
        }
    }
}
