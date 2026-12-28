using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Tedd.RTree;

/// <summary>
/// Cache-line-striped distributed reader-writer lock (Big-Reader Lock) that eliminates cross-core
/// and cross-CCD cache-line bouncing on concurrent reads.
/// Readers increment their CPU-indexed 64-byte-padded stripe (staying in L1 Modified state locally)
/// and observe a read-mostly writer flag (staying in L1 Shared state across all cores).
/// </summary>
internal sealed class ScalableRwLock
{
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct ReaderStripe
    {
        [FieldOffset(0)] public int Readers;
    }

    private readonly ReaderStripe[] _stripes;
    private readonly int _stripeMask;
    private readonly Lock _writerLock = new();

    // Separate cache line padding around _writerActive so writer flag stays isolated from object header and lock.
#pragma warning disable CS0169
    private long _pad0, _pad1, _pad2, _pad3, _pad4, _pad5, _pad6, _pad7;
    private int _writerActive;
    private long _pad8, _pad9, _pad10, _pad11, _pad12, _pad13, _pad14, _pad15;
#pragma warning restore CS0169

    internal ScalableRwLock(int desiredStripes = 0)
    {
        int count = desiredStripes > 0
            ? (int)BitOperations.RoundUpToPowerOf2((uint)Math.Clamp(desiredStripes, 4, 64))
            : (int)BitOperations.RoundUpToPowerOf2((uint)Math.Clamp(L3Topology.Current.TotalLogicalProcessors, 4, 64));
        _stripes = new ReaderStripe[count];
        _stripeMask = count - 1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int EnterRead()
    {
        int stripe = Thread.GetCurrentProcessorId() & _stripeMask;
        ref int slot = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_stripes), (nuint)stripe).Readers;
        if (Volatile.Read(ref _writerActive) == 0)
        {
            // Full fence (lock xadd) publishes reader presence before re-checking _writerActive (Dekker).
            Interlocked.Increment(ref slot);
            if (Volatile.Read(ref _writerActive) == 0)
                return stripe;
            Interlocked.Decrement(ref slot);
        }
        return EnterReadSlow(stripe);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private int EnterReadSlow(int stripe)
    {
        ref int slot = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_stripes), (nuint)stripe).Readers;
        var spin = new SpinWait();
        while (true)
        {
            while (Volatile.Read(ref _writerActive) != 0)
            {
                // Avoid Windows 15.6ms Thread.Sleep(1) during microsecond tree updates; yield cleanly first.
                if (spin.Count < 128) spin.SpinOnce(sleep1Threshold: -1);
                else spin.SpinOnce();
            }
            Interlocked.Increment(ref slot);
            if (Volatile.Read(ref _writerActive) == 0)
                return stripe;
            Interlocked.Decrement(ref slot);
            if (spin.Count < 128) spin.SpinOnce(sleep1Threshold: -1);
            else spin.SpinOnce();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ExitRead(int stripe)
    {
        Interlocked.Decrement(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_stripes), (nuint)stripe).Readers);
    }

    internal void EnterWrite()
    {
        _writerLock.Enter();
        Volatile.Write(ref _writerActive, 1);
        // Full fence publishes _writerActive = 1 before scanning reader stripes (Dekker).
        Thread.MemoryBarrier();
        ref ReaderStripe s0 = ref MemoryMarshal.GetArrayDataReference(_stripes);
        int len = _stripes.Length;
        for (nuint i = 0; i < (nuint)len; i++)
        {
            ref int r = ref Unsafe.Add(ref s0, i).Readers;
            if (Volatile.Read(ref r) != 0)
            {
                var spin = new SpinWait();
                while (Volatile.Read(ref r) != 0)
                {
                    if (spin.Count < 128) spin.SpinOnce(sleep1Threshold: -1);
                    else spin.SpinOnce();
                }
            }
        }
    }

    internal void ExitWrite()
    {
        Volatile.Write(ref _writerActive, 0);
        _writerLock.Exit();
    }
}
