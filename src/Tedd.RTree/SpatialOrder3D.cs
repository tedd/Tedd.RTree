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
