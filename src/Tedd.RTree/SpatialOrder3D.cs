using System.Runtime.CompilerServices;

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
