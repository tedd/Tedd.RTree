using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Tedd.RTree;

internal static class SpatialOrder3D
{
    private static readonly uint[] SpreadLut = CreateSpreadLut();

    // Interleave all three 10-bit axes into a 30-bit spatial key.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint Morton(uint x, uint y, uint z)
    {
        uint[] lut = SpreadLut;
        return (lut[x & 1023] << 2) | (lut[y & 1023] << 1) | lut[z & 1023];
    }

    // 8-wide AVX2 30-bit Morton interleaving (SIMD-16, verified by SpatialKeyVectorChecks).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector256<uint> Morton(Vector256<uint> x, Vector256<uint> y, Vector256<uint> z)
    {
        Vector256<uint> sx = SpreadVector(x);
        Vector256<uint> sy = SpreadVector(y);
        Vector256<uint> sz = SpreadVector(z);
        return (sx << 2) | (sy << 1) | sz;
    }

    // 10-bit/axis -> 30-bit Skilling (2004) 3D Hilbert curve index.
    // Eliminates octant-boundary discontinuities of Morton Z-order, tightening 3D R-tree branch MBRs.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint Hilbert(uint x, uint y, uint z)
    {
        uint X = x & 1023u, Y = y & 1023u, Z = z & 1023u;
        for (uint q = 512u; q > 1u; q >>= 1)
        {
            uint p = q - 1u;
            if ((X & q) != 0) X ^= p;
            if ((Y & q) != 0) X ^= p;
            else { uint t = (X ^ Y) & p; X ^= t; Y ^= t; }
            if ((Z & q) != 0) X ^= p;
            else { uint t = (X ^ Z) & p; X ^= t; Z ^= t; }
        }
        Y ^= X;
        Z ^= Y;
        uint g = Z >> 1;
        g ^= g >> 1;
        g ^= g >> 2;
        g ^= g >> 4;
        g ^= g >> 8;
        X ^= g; Y ^= g; Z ^= g;
        return Morton(X, Y, Z);
    }

    // 8-wide branchless AVX2 30-bit Skilling 3D Hilbert transform (10 bits/axis).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector256<uint> Hilbert(Vector256<uint> x, Vector256<uint> y, Vector256<uint> z)
    {
        Vector256<uint> mask10 = Vector256.Create(1023u);
        x &= mask10;
        y &= mask10;
        z &= mask10;

        for (uint q = 512u; q > 1u; q >>= 1)
        {
            Vector256<uint> vq = Vector256.Create(q);
            Vector256<uint> vp = Vector256.Create(q - 1u);

            x ^= vp & Vector256.Equals(x & vq, vq);

            Vector256<uint> m1 = Vector256.Equals(y & vq, vq);
            Vector256<uint> t1 = Avx2.AndNot(m1, (x ^ y) & vp);
            x ^= (vp & m1) ^ t1;
            y ^= t1;

            Vector256<uint> m2 = Vector256.Equals(z & vq, vq);
            Vector256<uint> t2 = Avx2.AndNot(m2, (x ^ z) & vp);
            x ^= (vp & m2) ^ t2;
            z ^= t2;
        }

        y ^= x;
        z ^= y;
        Vector256<uint> g = z >>> 1;
        g ^= g >>> 1;
        g ^= g >>> 2;
        g ^= g >>> 4;
        g ^= g >>> 8;
        x ^= g;
        y ^= g;
        z ^= g;
        return Morton(x, y, z);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<uint> SpreadVector(Vector256<uint> x)
    {
        x &= Vector256.Create(1023u);
        x = (x | (x << 16)) & Vector256.Create(0x030000FFu);
        x = (x | (x << 8)) & Vector256.Create(0x0300F00Fu);
        x = (x | (x << 4)) & Vector256.Create(0x030C30C3u);
        return (x | (x << 2)) & Vector256.Create(0x09249249u);
    }

    private static uint[] CreateSpreadLut()
    {
        uint[] lut = new uint[1024];
        for (uint i = 0; i < 1024; i++)
        {
            uint x = i;
            x = (x | (x << 16)) & 0x030000FF;
            x = (x | (x << 8)) & 0x0300F00F;
            x = (x | (x << 4)) & 0x030C30C3;
            lut[i] = (x | (x << 2)) & 0x09249249;
        }
        return lut;
    }
}
