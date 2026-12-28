using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Tedd.RTree;

// Inputs are owned/exclusively leased spans of equal length. Vector loops only access
// complete eight-entry blocks; scalar tails preserve the public numeric contract.
internal static class PackedKeyEncoding
{
    internal static void Fill<T>(ReadOnlySpan<SpatialEntry<T>> source, Span<uint> keys, Span<int> order,
        double minX, double minY, double width, double height, double scaleX, double scaleY)
    {
        int i = 0;
        int len = source.Length;
        bool finiteX = double.IsFinite(scaleX), finiteY = double.IsFinite(scaleY);
        if (Avx2.IsSupported && width > 0 && height > 0 && finiteX && finiteY)
        {
            var quarter = Vector256.Create(0.25);
            var originX = Vector256.Create(minX);
            var originY = Vector256.Create(minY);
            var sx = Vector256.Create(scaleX);
            var sy = Vector256.Create(scaleY);
            var zero = Vector256<double>.Zero;
            var maximum = Vector256.Create(65535.0);
            var idxVec = Vector256.Create(0, 1, 2, 3, 4, 5, 6, 7);
            var step8 = Vector256.Create(8);

            ref SpatialEntry<T> srcRef = ref MemoryMarshal.GetReference(source);
            ref uint keysRef = ref MemoryMarshal.GetReference(keys);
            ref int orderRef = ref MemoryMarshal.GetReference(order);

            int end = len & ~7;
            for (; i < end; i += 8)
            {
                nuint u = (nuint)i;
                Rectangle a0 = Unsafe.Add(ref srcRef, u).Bounds;
                Rectangle b0 = Unsafe.Add(ref srcRef, u + 1).Bounds;
                Rectangle c0 = Unsafe.Add(ref srcRef, u + 2).Bounds;
                Rectangle d0 = Unsafe.Add(ref srcRef, u + 3).Bounds;
                Quantize4(in a0, in b0, in c0, in d0, quarter, originX, originY, sx, sy, zero, maximum, out Vector128<uint> ix0, out Vector128<uint> iy0);

                Rectangle a1 = Unsafe.Add(ref srcRef, u + 4).Bounds;
                Rectangle b1 = Unsafe.Add(ref srcRef, u + 5).Bounds;
                Rectangle c1 = Unsafe.Add(ref srcRef, u + 6).Bounds;
                Rectangle d1 = Unsafe.Add(ref srcRef, u + 7).Bounds;
                Quantize4(in a1, in b1, in c1, in d1, quarter, originX, originY, sx, sy, zero, maximum, out Vector128<uint> ix1, out Vector128<uint> iy1);

                Vector256<uint> ix = Vector256.Create(ix0, ix1);
                Vector256<uint> iy = Vector256.Create(iy0, iy1);
                PackedHilbertOrder.Encode(ix, iy).StoreUnsafe(ref keysRef, u);
                idxVec.StoreUnsafe(ref orderRef, u);
                idxVec += step8;
            }
        }
        for (; i < len; i++)
        {
            Rectangle b = source[i].Bounds;
            double x = b.MinX * 0.25 + b.MaxX * 0.25 - minX, y = b.MinY * 0.25 + b.MaxY * 0.25 - minY;
            uint ix = width > 0 ? (uint)Math.Clamp(finiteX ? x * scaleX : x / width * 65535, 0, 65535) : 0;
            uint iy = height > 0 ? (uint)Math.Clamp(finiteY ? y * scaleY : y / height * 65535, 0, 65535) : 0;
            keys[i] = HilbertOrder.Encode(ix, iy);
            order[i] = i;
        }
    }

    internal static void FillKeysOnly<T>(ReadOnlySpan<SpatialEntry<T>> source, Span<uint> keys,
        double minX, double minY, double width, double height, double scaleX, double scaleY)
    {
        int i = 0;
        int len = source.Length;
        bool finiteX = double.IsFinite(scaleX), finiteY = double.IsFinite(scaleY);
        if (Avx2.IsSupported && width > 0 && height > 0 && finiteX && finiteY)
        {
            var quarter = Vector256.Create(0.25);
            var originX = Vector256.Create(minX);
            var originY = Vector256.Create(minY);
            var sx = Vector256.Create(scaleX);
            var sy = Vector256.Create(scaleY);
            var zero = Vector256<double>.Zero;
            var maximum = Vector256.Create(65535.0);

            ref SpatialEntry<T> srcRef = ref MemoryMarshal.GetReference(source);
            ref uint keysRef = ref MemoryMarshal.GetReference(keys);

            int end = len & ~7;
            for (; i < end; i += 8)
            {
                nuint u = (nuint)i;
                Rectangle a0 = Unsafe.Add(ref srcRef, u).Bounds;
                Rectangle b0 = Unsafe.Add(ref srcRef, u + 1).Bounds;
                Rectangle c0 = Unsafe.Add(ref srcRef, u + 2).Bounds;
                Rectangle d0 = Unsafe.Add(ref srcRef, u + 3).Bounds;
                Quantize4(in a0, in b0, in c0, in d0, quarter, originX, originY, sx, sy, zero, maximum, out Vector128<uint> ix0, out Vector128<uint> iy0);

                Rectangle a1 = Unsafe.Add(ref srcRef, u + 4).Bounds;
                Rectangle b1 = Unsafe.Add(ref srcRef, u + 5).Bounds;
                Rectangle c1 = Unsafe.Add(ref srcRef, u + 6).Bounds;
                Rectangle d1 = Unsafe.Add(ref srcRef, u + 7).Bounds;
                Quantize4(in a1, in b1, in c1, in d1, quarter, originX, originY, sx, sy, zero, maximum, out Vector128<uint> ix1, out Vector128<uint> iy1);

                Vector256<uint> ix = Vector256.Create(ix0, ix1);
                Vector256<uint> iy = Vector256.Create(iy0, iy1);
                PackedHilbertOrder.Encode(ix, iy).StoreUnsafe(ref keysRef, u);
            }
        }
        for (; i < len; i++)
        {
            Rectangle b = source[i].Bounds;
            double x = b.MinX * 0.25 + b.MaxX * 0.25 - minX, y = b.MinY * 0.25 + b.MaxY * 0.25 - minY;
            uint ix = width > 0 ? (uint)Math.Clamp(finiteX ? x * scaleX : x / width * 65535, 0, 65535) : 0;
            uint iy = height > 0 ? (uint)Math.Clamp(finiteY ? y * scaleY : y / height * 65535, 0, 65535) : 0;
            keys[i] = HilbertOrder.Encode(ix, iy);
        }
    }

    // Fused SIMD Hilbert key fill + top-byte MSD-256 histogram accumulation in one streaming pass (ALG-07).
    internal static void FillKeysAndTopByteHist<T>(ReadOnlySpan<SpatialEntry<T>> source, Span<uint> keys, Span<int> hist256,
        double minX, double minY, double width, double height, double scaleX, double scaleY)
    {
        FillKeysOnly(source, keys, minX, minY, width, height, scaleX, scaleY);
        ref uint kr = ref MemoryMarshal.GetReference(keys);
        ref int hr = ref MemoryMarshal.GetReference(hist256);
        nuint n = (nuint)keys.Length;
        for (nuint j = 0; j < n; j++)
            Unsafe.Add(ref hr, (nuint)(Unsafe.Add(ref kr, j) >> 24))++;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Quantize4(
        in Rectangle a, in Rectangle b, in Rectangle c, in Rectangle d,
        Vector256<double> quarter, Vector256<double> originX, Vector256<double> originY,
        Vector256<double> sx, Vector256<double> sy, Vector256<double> zero, Vector256<double> maximum,
        out Vector128<uint> ix, out Vector128<uint> iy)
    {
        var va = Vector256.LoadUnsafe(ref Unsafe.As<Rectangle, double>(ref Unsafe.AsRef(in a)));
        var vb = Vector256.LoadUnsafe(ref Unsafe.As<Rectangle, double>(ref Unsafe.AsRef(in b)));
        var vc = Vector256.LoadUnsafe(ref Unsafe.As<Rectangle, double>(ref Unsafe.AsRef(in c)));
        var vd = Vector256.LoadUnsafe(ref Unsafe.As<Rectangle, double>(ref Unsafe.AsRef(in d)));
        var xab = Avx.UnpackLow(va, vb); var xcd = Avx.UnpackLow(vc, vd);
        var yab = Avx.UnpackHigh(va, vb); var ycd = Avx.UnpackHigh(vc, vd);
        var x0 = Avx.Permute2x128(xab, xcd, 0x20); var x1 = Avx.Permute2x128(xab, xcd, 0x31);
        var y0 = Avx.Permute2x128(yab, ycd, 0x20); var y1 = Avx.Permute2x128(yab, ycd, 0x31);
        // Preserve the scalar operation order, including overflow-safe quarter centers.
        var x = ((x0 * quarter + x1 * quarter) - originX) * sx;
        var y = ((y0 * quarter + y1 * quarter) - originY) * sy;
        x = Avx.Min(Avx.Max(x, zero), maximum);
        y = Avx.Min(Avx.Max(y, zero), maximum);
        ix = Avx.ConvertToVector128Int32WithTruncation(x).AsUInt32();
        iy = Avx.ConvertToVector128Int32WithTruncation(y).AsUInt32();
    }
}
