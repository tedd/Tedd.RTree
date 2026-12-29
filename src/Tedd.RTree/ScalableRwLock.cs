using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics.X86;

namespace Tedd.RTree;

/// <summary>
/// Hybrid Optimistic Seqlock + RW lock eliminating cross-core and cross-CCD cache-line bouncing on
/// concurrent reads AND eliminating reader-stripe scans on concurrent writes.
/// - Fast-path readers read a shared cache-line-isolated sequence counter (_seq) with ZERO atomic
///   RMWs and ZERO cache-line writes (lines stay Shared across all cores/CCDs).
/// - Writers acquire a lightweight Lock, increment _seq to odd (full fence), and only wait if
///   fallback/batch readers (_slowReaderCount > 0) are active — avoiding any stripe scan when idle.
/// </summary>
internal sealed class ScalableRwLock
{
    private readonly Lock _writerLock = new();

    // Cache-line isolation between writer lock/state and read-mostly sequence counter (PAR-01).
#pragma warning disable CS0169
    private long _pad0, _pad1, _pad2, _pad3, _pad4, _pad5, _pad6, _pad7;
    private long _seq;
    private long _pad8, _pad9, _pad10, _pad11, _pad12, _pad13, _pad14, _pad15;
    private int _writerActive;
    private int _slowReaderCount;
    private long _pad16, _pad17, _pad18, _pad19, _pad20, _pad21, _pad22, _pad23;
#pragma warning restore CS0169

    internal ScalableRwLock(int desiredStripes = 0)
    {
        _ = desiredStripes;
    }

    /// <summary>Begins a zero-write optimistic read if no writer is currently active.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryBeginOptimisticRead(out long seq)
    {
        long s = Volatile.Read(ref _seq);
        if ((s & 1L) != 0)
        {
            seq = 0;
            return false;
        }
        seq = s;
        return true;
    }

    /// <summary>Verifies that no write overlapped the optimistic read.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool ValidateOptimisticRead(long seq)
    {
        // x86/x64 TSO guarantees hardware LoadLoad ordering; Volatile.Read provides the compiler barrier.
        // Non-x86 (e.g. ARM64) requires an explicit barrier before re-reading _seq.
        if (!X86Base.IsSupported)
            Thread.MemoryBarrier();
        return Volatile.Read(ref _seq) == seq;
    }

    /// <summary>Acquires a blocking shared read lock (used for broad queries, SearchBatch, and optimistic fallbacks).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int EnterRead()
    {
        if (Volatile.Read(ref _writerActive) == 0)
        {
            // Full fence publishes slow reader presence before re-checking _writerActive (Dekker).
            Interlocked.Increment(ref _slowReaderCount);
            if (Volatile.Read(ref _writerActive) == 0)
                return 0;
            Interlocked.Decrement(ref _slowReaderCount);
        }
        return EnterReadSlow();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private int EnterReadSlow()
    {
        var spin = new SpinWait();
        while (true)
        {
            while (Volatile.Read(ref _writerActive) != 0)
            {
                if (spin.Count < 4096) spin.SpinOnce(sleep1Threshold: -1);
                else { Thread.Sleep(1); spin.Reset(); }
            }
            Interlocked.Increment(ref _slowReaderCount);
            if (Volatile.Read(ref _writerActive) == 0)
                return 0;
            Interlocked.Decrement(ref _slowReaderCount);
            if (spin.Count < 4096) spin.SpinOnce(sleep1Threshold: -1);
            else { Thread.Sleep(1); spin.Reset(); }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ExitRead(int token)
    {
        _ = token;
        Interlocked.Decrement(ref _slowReaderCount);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void EnterWrite()
    {
        _writerLock.Enter();
        Volatile.Write(ref _writerActive, 1);
        // Full fence publishes BOTH _writerActive = 1 AND odd _seq before reading _slowReaderCount (Dekker).
        Interlocked.Increment(ref _seq);
        if (Volatile.Read(ref _slowReaderCount) != 0)
            WaitForSlowReaders();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void WaitForSlowReaders()
    {
        var spin = new SpinWait();
        while (Volatile.Read(ref _slowReaderCount) != 0)
        {
            if (spin.Count < 4096) spin.SpinOnce(sleep1Threshold: -1);
            else { Thread.Sleep(1); spin.Reset(); }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ExitWrite()
    {
        // Release store publishes all tree writes before _seq becomes even, then clears _writerActive.
        Volatile.Write(ref _seq, _seq + 1);
        Volatile.Write(ref _writerActive, 0);
        _writerLock.Exit();
    }
}
