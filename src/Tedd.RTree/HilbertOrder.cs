using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Tedd.RTree;

// Fast 16-bit Hilbert transform, derived from the public-domain algorithm by
// rawrunprotected/hilbert_curves (also used by Flatbush and the Rust packed indexes).
internal static class HilbertOrder
{
    internal static void SortIndices(ReadOnlySpan<uint> keys, Span<int> order, Span<int> scratch)
    {
        int n = order.Length;
        if (n <= 1) return;

        Span<int> hist = stackalloc int[256 * 4];

        ref uint keysRef = ref MemoryMarshal.GetReference(keys);
        ref int h0 = ref MemoryMarshal.GetReference(hist);
        ref int h1 = ref Unsafe.Add(ref h0, 256);
        ref int h2 = ref Unsafe.Add(ref h0, 512);
        ref int h3 = ref Unsafe.Add(ref h0, 768);

        // Build all four byte histograms in one sequential pass over keys (no random gathers).
        for (nuint i = 0; i < (nuint)n; i++)
        {
            uint k = Unsafe.Add(ref keysRef, i);
            Unsafe.Add(ref h0, (nuint)(k & 255))++;
            Unsafe.Add(ref h1, (nuint)((k >> 8) & 255))++;
            Unsafe.Add(ref h2, (nuint)((k >> 16) & 255))++;
            Unsafe.Add(ref h3, (nuint)(k >> 24))++;
        }

        Span<int> src = order;
        Span<int> dst = scratch;
        int passes = 0;

        for (int pass = 0; pass < 4; pass++)
        {
            int shift = pass << 3;
            ref int offsets = ref Unsafe.Add(ref h0, pass << 8);

            // Check if all keys fall into one bucket (uniform byte -> skip pass) and compute prefix sums.
            int total = 0;
            bool skip = false;
            for (nuint bucket = 0; bucket < 256; bucket++)
            {
                ref int slot = ref Unsafe.Add(ref offsets, bucket);
                int count = slot;
                if (count == n)
                {
                    skip = true;
                    break;
                }
                slot = total;
                total += count;
            }
            if (skip) continue;

            ref int srcRef = ref MemoryMarshal.GetReference(src);
            ref int dstRef = ref MemoryMarshal.GetReference(dst);
            for (nuint i = 0; i < (nuint)n; i++)
            {
                int index = Unsafe.Add(ref srcRef, i);
                nuint bucket = (Unsafe.Add(ref keysRef, (nuint)index) >> shift) & 255;
                ref int pos = ref Unsafe.Add(ref offsets, bucket);
                Unsafe.Add(ref dstRef, (nuint)pos) = index;
                pos++;
            }

            Span<int> swap = src;
            src = dst;
            dst = swap;
            passes++;
        }

        // If an odd number of passes executed, copy final permutation back to caller's order buffer.
        if ((passes & 1) != 0)
            src.CopyTo(order);
    }

    internal static uint Encode(uint x, uint y)
    {
        uint a = x ^ y, b = 0xFFFF ^ a, c = 0xFFFF ^ (x | y), d = x & (y ^ 0xFFFF);
        uint A = a | (b >> 1), B = (a >> 1) ^ a;
        uint C = ((c >> 1) ^ (b & (d >> 1))) ^ c;
        uint D = ((a & (c >> 1)) ^ (d >> 1)) ^ d;
        a = A; b = B; c = C; d = D;
        A = (a & (a >> 2)) ^ (b & (b >> 2));
        B = (a & (b >> 2)) ^ (b & ((a ^ b) >> 2));
        C ^= (a & (c >> 2)) ^ (b & (d >> 2));
        D ^= (b & (c >> 2)) ^ ((a ^ b) & (d >> 2));
        a = A; b = B; c = C; d = D;
        A = (a & (a >> 4)) ^ (b & (b >> 4));
        B = (a & (b >> 4)) ^ (b & ((a ^ b) >> 4));
        C ^= (a & (c >> 4)) ^ (b & (d >> 4));
        D ^= (b & (c >> 4)) ^ ((a ^ b) & (d >> 4));
        a = A; b = B; c = C; d = D;
        C ^= (a & (c >> 8)) ^ (b & (d >> 8));
        D ^= (b & (c >> 8)) ^ ((a ^ b) & (d >> 8));
        a = C ^ (C >> 1); b = D ^ (D >> 1);
        uint i0 = x ^ y, i1 = b | (0xFFFF ^ (i0 | a));
        i0 = Spread(i0); i1 = Spread(i1);
        return (i1 << 1) | i0;
    }

    private static uint Spread(uint x)
    {
        x = (x | (x << 8)) & 0x00FF00FF;
        x = (x | (x << 4)) & 0x0F0F0F0F;
        x = (x | (x << 2)) & 0x33333333;
        return (x | (x << 1)) & 0x55555555;
    }
}
