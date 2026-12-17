using System;
using System.Threading;
using System.Threading.Tasks;

namespace RvtDevHarness.Graph
{
    /// <summary>
    /// A writer-preferring async read/write lease (the "turnstile" pattern over two semaphores). Many readers
    /// may hold it at once; a writer holds it alone; and once a writer is queued, readers that arrive after
    /// it wait until that writer's lease is disposed, so a steady stream of readers cannot starve a writer.
    /// Writer-to-writer order rests on <see cref="SemaphoreSlim"/> and is not specified.
    /// NOT reentrant: acquiring the write lease while holding a read lease on the same flow deadlocks.
    /// A cancelled or pre-cancelled wait throws <see cref="OperationCanceledException"/> and leaves nothing held.
    /// </summary>
    public sealed class AsyncReadWriteLease
    {
        private readonly SemaphoreSlim _turnstile = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _resource = new SemaphoreSlim(1, 1);
        private readonly object _lock = new object();
        private int _readers;
        private volatile bool _writerHeld;

        /// <summary>The number of read leases currently held (read under the internal lock).</summary>
        public int ReadersHeld
        {
            get
            {
                lock (_lock)
                {
                    return _readers;
                }
            }
        }

        /// <summary>True while a write lease is held.</summary>
        public bool WriterHeld => _writerHeld;

        public async Task<IDisposable> AcquireReadAsync(CancellationToken ct = default)
        {
            await _turnstile.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                bool first;
                lock (_lock)
                {
                    first = _readers == 0;
                    if (!first) _readers++;
                }

                if (first)
                {
                    // Holding the turnstile means no other reader is here at the same time; a writer already
                    // holding the resource would also be holding the turnstile, so this waits only for a
                    // writer that is finishing, or for nothing. A cancellation leaves _readers untouched.
                    await _resource.WaitAsync(ct).ConfigureAwait(false);
                    lock (_lock)
                    {
                        _readers++;
                    }
                }
            }
            finally
            {
                _turnstile.Release();
            }

            return new ReadLease(this);
        }

        public async Task<IDisposable> AcquireWriteAsync(CancellationToken ct = default)
        {
            // Holding the turnstile while waiting for the resource is what blocks every later reader.
            await _turnstile.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await _resource.WaitAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                _turnstile.Release();
                throw;
            }

            _writerHeld = true;
            return new WriteLease(this);
        }

        private void ReleaseRead()
        {
            lock (_lock)
            {
                if (--_readers == 0) _resource.Release();
            }
        }

        private void ReleaseWrite()
        {
            _writerHeld = false;
            _resource.Release();
            _turnstile.Release();
        }

        private sealed class ReadLease : IDisposable
        {
            private AsyncReadWriteLease? _owner;

            public ReadLease(AsyncReadWriteLease owner)
            {
                _owner = owner;
            }

            public void Dispose()
            {
                Interlocked.Exchange(ref _owner, null)?.ReleaseRead();
            }
        }

        private sealed class WriteLease : IDisposable
        {
            private AsyncReadWriteLease? _owner;

            public WriteLease(AsyncReadWriteLease owner)
            {
                _owner = owner;
            }

            public void Dispose()
            {
                Interlocked.Exchange(ref _owner, null)?.ReleaseWrite();
            }
        }
    }
}
