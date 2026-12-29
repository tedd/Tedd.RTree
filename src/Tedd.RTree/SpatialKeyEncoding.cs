using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Tedd.RTree;

/// <summary>
/// Vectorized 2D Hilbert and 3D Morton key encoding + extent union helpers for generic coordinates.
/// Uses AVX2 8-wide kernels for int, float, and double while preserving exact SpatialKeyAxis
/// Int128 quantization for long and arbitrary INumber&lt;TCoordinate&gt; types.
/// </summary>
internal static class SpatialKeyEncoding
{
    internal static Rectangle2D<TCoordinate> UnionAll2D<TCoordinate, T>(ReadOnlySpan<SpatialEntry2D<TCoordinate, T>> items)
        where TCoordinate : struct, INumber<TCoordinate>
    {
        int len = items.Length;
        ref SpatialEntry2D<TCoordinate, T> r0 = ref MemoryMarshal.GetReference(items);
        Rectangle2D<TCoordinate> ext = r0.Bounds;
        for (nuint i = 1; i < (nuint)len; i++)
            ext = Rectangle2D<TCoordinate>.Union(ext, Unsafe.Add(ref r0, i).Bounds);
        return ext;
    }

    internal static Box<TCoordinate> UnionAll3D<TCoordinate, T>(ReadOnlySpan<SpatialEntry3D<TCoordinate, T>> items)
        where TCoordinate : struct, INumber<TCoordinate>
    {
        int len = items.Length;
        ref SpatialEntry3D<TCoordinate, T> r0 = ref MemoryMarshal.GetReference(items);
        Box<TCoordinate> ext = r0.Bounds;
        for (nuint i = 1; i < (nuint)len; i++)
            ext = Box<TCoordinate>.Union(ext, Unsafe.Add(ref r0, i).Bounds);
        return ext;
    }

    internal static void FillKeys2D<TCoordinate, T>(
        ReadOnlySpan<SpatialEntry2D<TCoordinate, T>> items,
        Span<uint> keys,
        in Rectangle2D<TCoordinate> extent)
        where TCoordinate : struct, INumber<TCoordinate>
    {
        int len = items.Length;
        if (Avx2.IsSupported && typeof(TCoordinate) == typeof(int) && len >= 8)
        {
            FillKeys2DIntAvx2(items, keys, in extent);
            return;
        }
        if (Avx2.IsSupported && typeof(TCoordinate) == typeof(float) && len >= 8)
        {
            FillKeys2DFloatAvx2(items, keys, in extent);
            return;
        }
        if (Avx2.IsSupported && typeof(TCoordinate) == typeof(double) && len >= 8)
        {
            FillKeys2DDoubleAvx2(items, keys, in extent);
            return;
        }
        if (Avx2.IsSupported && typeof(TCoordinate) == typeof(long) && len >= 8)
        {
            if (TryFillKeys2DLongAvx2(items, keys, in extent))
                return;
        }

        var axisX = new SpatialKeyAxis<TCoordinate>(extent.MinX, extent.MaxX, 65535);
        var axisY = new SpatialKeyAxis<TCoordinate>(extent.MinY, extent.MaxY, 65535);
        ref SpatialEntry2D<TCoordinate, T> src = ref MemoryMarshal.GetReference(items);
        ref uint kr = ref MemoryMarshal.GetReference(keys);
        for (nuint i = 0; i < (nuint)len; i++)
        {
            Rectangle2D<TCoordinate> b = Unsafe.Add(ref src, i).Bounds;
            Unsafe.Add(ref kr, i) = HilbertOrder.Encode(axisX.Center(b.MinX, b.MaxX), axisY.Center(b.MinY, b.MaxY));
        }
    }

    internal static void FillKeysAndTopByteHist2D<TCoordinate, T>(
        ReadOnlySpan<SpatialEntry2D<TCoordinate, T>> items,
        Span<uint> keys,
        Span<int> hist256,
        in Rectangle2D<TCoordinate> extent)
        where TCoordinate : struct, INumber<TCoordinate>
    {
        FillKeys2D(items, keys, in extent);
        ref uint kr = ref MemoryMarshal.GetReference(keys);
        ref int hr = ref MemoryMarshal.GetReference(hist256);
        nuint n = (nuint)keys.Length;
        for (nuint j = 0; j < n; j++)
            Unsafe.Add(ref hr, (nuint)(Unsafe.Add(ref kr, j) >> 24))++;
    }

    internal static void FillKeys3D<TCoordinate, T>(
        ReadOnlySpan<SpatialEntry3D<TCoordinate, T>> items,
        Span<uint> keys,
        in Box<TCoordinate> extent)
        where TCoordinate : struct, INumber<TCoordinate>
    {
        int len = items.Length;
        if (Avx2.IsSupported && typeof(TCoordinate) == typeof(int) && len >= 8)
        {
            FillKeys3DIntAvx2(items, keys, in extent);
            return;
        }
        if (Avx2.IsSupported && typeof(TCoordinate) == typeof(float) && len >= 8)
        {
            FillKeys3DFloatAvx2(items, keys, in extent);
            return;
        }
        if (Avx2.IsSupported && typeof(TCoordinate) == typeof(double) && len >= 8)
        {
            FillKeys3DDoubleAvx2(items, keys, in extent);
            return;
        }
        if (Avx2.IsSupported && typeof(TCoordinate) == typeof(long) && len >= 8)
        {
            if (TryFillKeys3DLongAvx2(items, keys, in extent))
                return;
        }

        var axisX = new SpatialKeyAxis<TCoordinate>(extent.MinX, extent.MaxX, 1023);
        var axisY = new SpatialKeyAxis<TCoordinate>(extent.MinY, extent.MaxY, 1023);
        var axisZ = new SpatialKeyAxis<TCoordinate>(extent.MinZ, extent.MaxZ, 1023);
        ref SpatialEntry3D<TCoordinate, T> src = ref MemoryMarshal.GetReference(items);
        ref uint kr = ref MemoryMarshal.GetReference(keys);
        for (nuint i = 0; i < (nuint)len; i++)
        {
            Box<TCoordinate> b = Unsafe.Add(ref src, i).Bounds;
            Unsafe.Add(ref kr, i) = SpatialOrder3D.Hilbert(
                axisX.Center(b.MinX, b.MaxX),
                axisY.Center(b.MinY, b.MaxY),
                axisZ.Center(b.MinZ, b.MaxZ));
        }
    }

    internal static void FillKeysAndTopByteHist3D<TCoordinate, T>(
        ReadOnlySpan<SpatialEntry3D<TCoordinate, T>> items,
        Span<uint> keys,
        Span<int> hist256,
        in Box<TCoordinate> extent)
        where TCoordinate : struct, INumber<TCoordinate>
    {
        FillKeys3D(items, keys, in extent);
        ref uint kr = ref MemoryMarshal.GetReference(keys);
        ref int hr = ref MemoryMarshal.GetReference(hist256);
        nuint n = (nuint)keys.Length;
        for (nuint j = 0; j < n; j++)
            Unsafe.Add(ref hr, (nuint)(Unsafe.Add(ref kr, j) >> 24))++;
    }

    private static void FillKeys3DIntAvx2<TCoordinate, T>(
        ReadOnlySpan<SpatialEntry3D<TCoordinate, T>> items, Span<uint> keys, in Box<TCoordinate> extent)
        where TCoordinate : struct, INumber<TCoordinate>
    {
        Box<int> ext = Unsafe.As<Box<TCoordinate>, Box<int>>(ref Unsafe.AsRef(in extent));
        double origX = (double)((long)ext.MinX * 2L);
        double origY = (double)((long)ext.MinY * 2L);
        double origZ = (double)((long)ext.MinZ * 2L);
        double widthX = (double)(((long)ext.MaxX - ext.MinX) * 2L);
        double widthY = (double)(((long)ext.MaxY - ext.MinY) * 2L);
        double widthZ = (double)(((long)ext.MaxZ - ext.MinZ) * 2L);
        double scaleX = widthX > 0 ? 1023.0 / widthX : 0.0;
        double scaleY = widthY > 0 ? 1023.0 / widthY : 0.0;
        double scaleZ = widthZ > 0 ? 1023.0 / widthZ : 0.0;

        var vOrigX = Vector256.Create(origX);
        var vOrigY = Vector256.Create(origY);
        var vOrigZ = Vector256.Create(origZ);
        var vScaleX = Vector256.Create(scaleX);
        var vScaleY = Vector256.Create(scaleY);
        var vScaleZ = Vector256.Create(scaleZ);
        var vZero = Vector256<double>.Zero;
        var vMax = Vector256.Create(1023.0);

        ref SpatialEntry3D<TCoordinate, T> src = ref MemoryMarshal.GetReference(items);
        ref uint kr = ref MemoryMarshal.GetReference(keys);
        int len = items.Length;
        int end = len & ~7;
        int i = 0;

        for (; i < end; i += 8)
        {
            nuint u = (nuint)i;
            Quantize4Box3DInt(ref src, u, vOrigX, vOrigY, vOrigZ, vScaleX, vScaleY, vScaleZ, vZero, vMax,
                out Vector128<uint> ix0, out Vector128<uint> iy0, out Vector128<uint> iz0);
            Quantize4Box3DInt(ref src, u + 4, vOrigX, vOrigY, vOrigZ, vScaleX, vScaleY, vScaleZ, vZero, vMax,
                out Vector128<uint> ix1, out Vector128<uint> iy1, out Vector128<uint> iz1);
            SpatialOrder3D.Hilbert(Vector256.Create(ix0, ix1), Vector256.Create(iy0, iy1), Vector256.Create(iz0, iz1))
                .StoreUnsafe(ref kr, u);
        }

        for (; i < len; i++)
        {
            Box<TCoordinate> bc = Unsafe.Add(ref src, (nuint)i).Bounds;
            Box<int> b = Unsafe.As<Box<TCoordinate>, Box<int>>(ref bc);
            uint ix = (uint)Math.Clamp(((double)b.MinX + b.MaxX - origX) * scaleX, 0.0, 1023.0);
            uint iy = (uint)Math.Clamp(((double)b.MinY + b.MaxY - origY) * scaleY, 0.0, 1023.0);
            uint iz = (uint)Math.Clamp(((double)b.MinZ + b.MaxZ - origZ) * scaleZ, 0.0, 1023.0);
            Unsafe.Add(ref kr, (nuint)i) = SpatialOrder3D.Hilbert(ix, iy, iz);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Quantize4Box3DInt<TCoordinate, T>(
        ref SpatialEntry3D<TCoordinate, T> src, nuint u,
        Vector256<double> vOrigX, Vector256<double> vOrigY, Vector256<double> vOrigZ,
        Vector256<double> vScaleX, Vector256<double> vScaleY, Vector256<double> vScaleZ,
        Vector256<double> vZero, Vector256<double> vMax,
        out Vector128<uint> ix, out Vector128<uint> iy, out Vector128<uint> iz)
        where TCoordinate : struct, INumber<TCoordinate>
    {
        Box<TCoordinate> c0 = Unsafe.Add(ref src, u).Bounds;
        Box<TCoordinate> c1 = Unsafe.Add(ref src, u + 1).Bounds;
        Box<TCoordinate> c2 = Unsafe.Add(ref src, u + 2).Bounds;
        Box<TCoordinate> c3 = Unsafe.Add(ref src, u + 3).Bounds;
        Box<int> b0 = Unsafe.As<Box<TCoordinate>, Box<int>>(ref c0);
        Box<int> b1 = Unsafe.As<Box<TCoordinate>, Box<int>>(ref c1);
        Box<int> b2 = Unsafe.As<Box<TCoordinate>, Box<int>>(ref c2);
        Box<int> b3 = Unsafe.As<Box<TCoordinate>, Box<int>>(ref c3);

        var minX = Avx.ConvertToVector256Double(Vector128.Create(b0.MinX, b1.MinX, b2.MinX, b3.MinX));
        var maxX = Avx.ConvertToVector256Double(Vector128.Create(b0.MaxX, b1.MaxX, b2.MaxX, b3.MaxX));
        var minY = Avx.ConvertToVector256Double(Vector128.Create(b0.MinY, b1.MinY, b2.MinY, b3.MinY));
        var maxY = Avx.ConvertToVector256Double(Vector128.Create(b0.MaxY, b1.MaxY, b2.MaxY, b3.MaxY));
        var minZ = Avx.ConvertToVector256Double(Vector128.Create(b0.MinZ, b1.MinZ, b2.MinZ, b3.MinZ));
        var maxZ = Avx.ConvertToVector256Double(Vector128.Create(b0.MaxZ, b1.MaxZ, b2.MaxZ, b3.MaxZ));

        var x = Avx.Min(Avx.Max(((minX + maxX) - vOrigX) * vScaleX, vZero), vMax);
        var y = Avx.Min(Avx.Max(((minY + maxY) - vOrigY) * vScaleY, vZero), vMax);
        var z = Avx.Min(Avx.Max(((minZ + maxZ) - vOrigZ) * vScaleZ, vZero), vMax);

        ix = Avx.ConvertToVector128Int32WithTruncation(x).AsUInt32();
        iy = Avx.ConvertToVector128Int32WithTruncation(y).AsUInt32();
        iz = Avx.ConvertToVector128Int32WithTruncation(z).AsUInt32();
    }

    private static void FillKeys3DFloatAvx2<TCoordinate, T>(
        ReadOnlySpan<SpatialEntry3D<TCoordinate, T>> items, Span<uint> keys, in Box<TCoordinate> extent)
        where TCoordinate : struct, INumber<TCoordinate>
    {
        Box<float> ext = Unsafe.As<Box<TCoordinate>, Box<float>>(ref Unsafe.AsRef(in extent));
        double origX = ext.MinX * 0.5, origY = ext.MinY * 0.5, origZ = ext.MinZ * 0.5;
        double widthX = ext.MaxX * 0.5 - origX, widthY = ext.MaxY * 0.5 - origY, widthZ = ext.MaxZ * 0.5 - origZ;
        double scaleX = widthX > 0 ? 1023.0 / widthX : 0.0;
        double scaleY = widthY > 0 ? 1023.0 / widthY : 0.0;
        double scaleZ = widthZ > 0 ? 1023.0 / widthZ : 0.0;
        if (!double.IsFinite(scaleX) || !double.IsFinite(scaleY) || !double.IsFinite(scaleZ))
        {
            FillKeys3DScalar(items, keys, in extent);
            return;
        }

        var vQuarter = Vector256.Create(0.25);
        var vOrigX = Vector256.Create(origX);
        var vOrigY = Vector256.Create(origY);
        var vOrigZ = Vector256.Create(origZ);
        var vScaleX = Vector256.Create(scaleX);
        var vScaleY = Vector256.Create(scaleY);
        var vScaleZ = Vector256.Create(scaleZ);
        var vZero = Vector256<double>.Zero;
        var vMax = Vector256.Create(1023.0);

        ref SpatialEntry3D<TCoordinate, T> src = ref MemoryMarshal.GetReference(items);
        ref uint kr = ref MemoryMarshal.GetReference(keys);
        int len = items.Length;
        int end = len & ~7;
        int i = 0;

        for (; i < end; i += 8)
        {
            nuint u = (nuint)i;
            Quantize4Box3DFloat(ref src, u, vQuarter, vOrigX, vOrigY, vOrigZ, vScaleX, vScaleY, vScaleZ, vZero, vMax,
                out Vector128<uint> ix0, out Vector128<uint> iy0, out Vector128<uint> iz0);
            Quantize4Box3DFloat(ref src, u + 4, vQuarter, vOrigX, vOrigY, vOrigZ, vScaleX, vScaleY, vScaleZ, vZero, vMax,
                out Vector128<uint> ix1, out Vector128<uint> iy1, out Vector128<uint> iz1);
            SpatialOrder3D.Hilbert(Vector256.Create(ix0, ix1), Vector256.Create(iy0, iy1), Vector256.Create(iz0, iz1))
                .StoreUnsafe(ref kr, u);
        }

        for (; i < len; i++)
        {
            Box<TCoordinate> bc = Unsafe.Add(ref src, (nuint)i).Bounds;
            Box<float> b = Unsafe.As<Box<TCoordinate>, Box<float>>(ref bc);
            uint ix = (uint)Math.Clamp((b.MinX * 0.25 + b.MaxX * 0.25 - origX) * scaleX, 0.0, 1023.0);
            uint iy = (uint)Math.Clamp((b.MinY * 0.25 + b.MaxY * 0.25 - origY) * scaleY, 0.0, 1023.0);
            uint iz = (uint)Math.Clamp((b.MinZ * 0.25 + b.MaxZ * 0.25 - origZ) * scaleZ, 0.0, 1023.0);
            Unsafe.Add(ref kr, (nuint)i) = SpatialOrder3D.Hilbert(ix, iy, iz);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Quantize4Box3DFloat<TCoordinate, T>(
        ref SpatialEntry3D<TCoordinate, T> src, nuint u,
        Vector256<double> vQuarter,
        Vector256<double> vOrigX, Vector256<double> vOrigY, Vector256<double> vOrigZ,
        Vector256<double> vScaleX, Vector256<double> vScaleY, Vector256<double> vScaleZ,
        Vector256<double> vZero, Vector256<double> vMax,
        out Vector128<uint> ix, out Vector128<uint> iy, out Vector128<uint> iz)
        where TCoordinate : struct, INumber<TCoordinate>
    {
        Box<TCoordinate> c0 = Unsafe.Add(ref src, u).Bounds;
        Box<TCoordinate> c1 = Unsafe.Add(ref src, u + 1).Bounds;
        Box<TCoordinate> c2 = Unsafe.Add(ref src, u + 2).Bounds;
        Box<TCoordinate> c3 = Unsafe.Add(ref src, u + 3).Bounds;
        Box<float> b0 = Unsafe.As<Box<TCoordinate>, Box<float>>(ref c0);
        Box<float> b1 = Unsafe.As<Box<TCoordinate>, Box<float>>(ref c1);
        Box<float> b2 = Unsafe.As<Box<TCoordinate>, Box<float>>(ref c2);
        Box<float> b3 = Unsafe.As<Box<TCoordinate>, Box<float>>(ref c3);

        var minX = Avx.ConvertToVector256Double(Vector128.Create(b0.MinX, b1.MinX, b2.MinX, b3.MinX));
        var maxX = Avx.ConvertToVector256Double(Vector128.Create(b0.MaxX, b1.MaxX, b2.MaxX, b3.MaxX));
        var minY = Avx.ConvertToVector256Double(Vector128.Create(b0.MinY, b1.MinY, b2.MinY, b3.MinY));
        var maxY = Avx.ConvertToVector256Double(Vector128.Create(b0.MaxY, b1.MaxY, b2.MaxY, b3.MaxY));
        var minZ = Avx.ConvertToVector256Double(Vector128.Create(b0.MinZ, b1.MinZ, b2.MinZ, b3.MinZ));
        var maxZ = Avx.ConvertToVector256Double(Vector128.Create(b0.MaxZ, b1.MaxZ, b2.MaxZ, b3.MaxZ));

        var x = Avx.Min(Avx.Max((minX * vQuarter + maxX * vQuarter - vOrigX) * vScaleX, vZero), vMax);
        var y = Avx.Min(Avx.Max((minY * vQuarter + maxY * vQuarter - vOrigY) * vScaleY, vZero), vMax);
        var z = Avx.Min(Avx.Max((minZ * vQuarter + maxZ * vQuarter - vOrigZ) * vScaleZ, vZero), vMax);

        ix = Avx.ConvertToVector128Int32WithTruncation(x).AsUInt32();
        iy = Avx.ConvertToVector128Int32WithTruncation(y).AsUInt32();
        iz = Avx.ConvertToVector128Int32WithTruncation(z).AsUInt32();
    }

    private static void FillKeys3DDoubleAvx2<TCoordinate, T>(
        ReadOnlySpan<SpatialEntry3D<TCoordinate, T>> items, Span<uint> keys, in Box<TCoordinate> extent)
        where TCoordinate : struct, INumber<TCoordinate>
    {
        Box<double> ext = Unsafe.As<Box<TCoordinate>, Box<double>>(ref Unsafe.AsRef(in extent));
        double origX = ext.MinX * 0.5, origY = ext.MinY * 0.5, origZ = ext.MinZ * 0.5;
        double widthX = ext.MaxX * 0.5 - origX, widthY = ext.MaxY * 0.5 - origY, widthZ = ext.MaxZ * 0.5 - origZ;
        double scaleX = widthX > 0 ? 1023.0 / widthX : 0.0;
        double scaleY = widthY > 0 ? 1023.0 / widthY : 0.0;
        double scaleZ = widthZ > 0 ? 1023.0 / widthZ : 0.0;
        if (!double.IsFinite(scaleX) || !double.IsFinite(scaleY) || !double.IsFinite(scaleZ))
        {
            FillKeys3DScalar(items, keys, in extent);
            return;
        }

        var vQuarter = Vector256.Create(0.25);
        var vOrigX = Vector256.Create(origX);
        var vOrigY = Vector256.Create(origY);
        var vOrigZ = Vector256.Create(origZ);
        var vScaleX = Vector256.Create(scaleX);
        var vScaleY = Vector256.Create(scaleY);
        var vScaleZ = Vector256.Create(scaleZ);
        var vZero = Vector256<double>.Zero;
        var vMax = Vector256.Create(1023.0);

        ref SpatialEntry3D<TCoordinate, T> src = ref MemoryMarshal.GetReference(items);
        ref uint kr = ref MemoryMarshal.GetReference(keys);
        int len = items.Length;
        int end = len & ~7;
        int i = 0;

        for (; i < end; i += 8)
        {
            nuint u = (nuint)i;
            Quantize4Box3DDouble(ref src, u, vQuarter, vOrigX, vOrigY, vOrigZ, vScaleX, vScaleY, vScaleZ, vZero, vMax,
                out Vector128<uint> ix0, out Vector128<uint> iy0, out Vector128<uint> iz0);
            Quantize4Box3DDouble(ref src, u + 4, vQuarter, vOrigX, vOrigY, vOrigZ, vScaleX, vScaleY, vScaleZ, vZero, vMax,
                out Vector128<uint> ix1, out Vector128<uint> iy1, out Vector128<uint> iz1);
            SpatialOrder3D.Hilbert(Vector256.Create(ix0, ix1), Vector256.Create(iy0, iy1), Vector256.Create(iz0, iz1))
                .StoreUnsafe(ref kr, u);
        }

        for (; i < len; i++)
        {
            Box<TCoordinate> bc = Unsafe.Add(ref src, (nuint)i).Bounds;
            Box<double> b = Unsafe.As<Box<TCoordinate>, Box<double>>(ref bc);
            uint ix = (uint)Math.Clamp((b.MinX * 0.25 + b.MaxX * 0.25 - origX) * scaleX, 0.0, 1023.0);
            uint iy = (uint)Math.Clamp((b.MinY * 0.25 + b.MaxY * 0.25 - origY) * scaleY, 0.0, 1023.0);
            uint iz = (uint)Math.Clamp((b.MinZ * 0.25 + b.MaxZ * 0.25 - origZ) * scaleZ, 0.0, 1023.0);
            Unsafe.Add(ref kr, (nuint)i) = SpatialOrder3D.Hilbert(ix, iy, iz);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Quantize4Box3DDouble<TCoordinate, T>(
        ref SpatialEntry3D<TCoordinate, T> src, nuint u,
        Vector256<double> vQuarter,
        Vector256<double> vOrigX, Vector256<double> vOrigY, Vector256<double> vOrigZ,
        Vector256<double> vScaleX, Vector256<double> vScaleY, Vector256<double> vScaleZ,
        Vector256<double> vZero, Vector256<double> vMax,
        out Vector128<uint> ix, out Vector128<uint> iy, out Vector128<uint> iz)
        where TCoordinate : struct, INumber<TCoordinate>
    {
        Box<TCoordinate> c0 = Unsafe.Add(ref src, u).Bounds;
        Box<TCoordinate> c1 = Unsafe.Add(ref src, u + 1).Bounds;
        Box<TCoordinate> c2 = Unsafe.Add(ref src, u + 2).Bounds;
        Box<TCoordinate> c3 = Unsafe.Add(ref src, u + 3).Bounds;
        Box<double> b0 = Unsafe.As<Box<TCoordinate>, Box<double>>(ref c0);
        Box<double> b1 = Unsafe.As<Box<TCoordinate>, Box<double>>(ref c1);
        Box<double> b2 = Unsafe.As<Box<TCoordinate>, Box<double>>(ref c2);
        Box<double> b3 = Unsafe.As<Box<TCoordinate>, Box<double>>(ref c3);

        var minX = Vector256.Create(b0.MinX, b1.MinX, b2.MinX, b3.MinX);
        var maxX = Vector256.Create(b0.MaxX, b1.MaxX, b2.MaxX, b3.MaxX);
        var minY = Vector256.Create(b0.MinY, b1.MinY, b2.MinY, b3.MinY);
        var maxY = Vector256.Create(b0.MaxY, b1.MaxY, b2.MaxY, b3.MaxY);
        var minZ = Vector256.Create(b0.MinZ, b1.MinZ, b2.MinZ, b3.MinZ);
        var maxZ = Vector256.Create(b0.MaxZ, b1.MaxZ, b2.MaxZ, b3.MaxZ);

        var x = Avx.Min(Avx.Max((minX * vQuarter + maxX * vQuarter - vOrigX) * vScaleX, vZero), vMax);
        var y = Avx.Min(Avx.Max((minY * vQuarter + maxY * vQuarter - vOrigY) * vScaleY, vZero), vMax);
        var z = Avx.Min(Avx.Max((minZ * vQuarter + maxZ * vQuarter - vOrigZ) * vScaleZ, vZero), vMax);

        ix = Avx.ConvertToVector128Int32WithTruncation(x).AsUInt32();
        iy = Avx.ConvertToVector128Int32WithTruncation(y).AsUInt32();
        iz = Avx.ConvertToVector128Int32WithTruncation(z).AsUInt32();
    }

    private static void FillKeys3DScalar<TCoordinate, T>(
        ReadOnlySpan<SpatialEntry3D<TCoordinate, T>> items, Span<uint> keys, in Box<TCoordinate> extent)
        where TCoordinate : struct, INumber<TCoordinate>
    {
        var axisX = new SpatialKeyAxis<TCoordinate>(extent.MinX, extent.MaxX, 1023);
        var axisY = new SpatialKeyAxis<TCoordinate>(extent.MinY, extent.MaxY, 1023);
        var axisZ = new SpatialKeyAxis<TCoordinate>(extent.MinZ, extent.MaxZ, 1023);
        ref SpatialEntry3D<TCoordinate, T> src = ref MemoryMarshal.GetReference(items);
        ref uint kr = ref MemoryMarshal.GetReference(keys);
        for (nuint i = 0; i < (nuint)items.Length; i++)
        {
            Box<TCoordinate> b = Unsafe.Add(ref src, i).Bounds;
            Unsafe.Add(ref kr, i) = SpatialOrder3D.Hilbert(
                axisX.Center(b.MinX, b.MaxX), axisY.Center(b.MinY, b.MaxY), axisZ.Center(b.MinZ, b.MaxZ));
        }
    }

    private static void FillKeys2DIntAvx2<TCoordinate, T>(
        ReadOnlySpan<SpatialEntry2D<TCoordinate, T>> items, Span<uint> keys, in Rectangle2D<TCoordinate> extent)
        where TCoordinate : struct, INumber<TCoordinate>
    {
        Rectangle2D<int> ext = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<int>>(ref Unsafe.AsRef(in extent));
        double origX = (double)((long)ext.MinX * 2L);
        double origY = (double)((long)ext.MinY * 2L);
        double widthX = (double)(((long)ext.MaxX - ext.MinX) * 2L);
        double widthY = (double)(((long)ext.MaxY - ext.MinY) * 2L);
        double scaleX = widthX > 0 ? 65535.0 / widthX : 0.0;
        double scaleY = widthY > 0 ? 65535.0 / widthY : 0.0;

        var vOrigX = Vector256.Create(origX);
        var vOrigY = Vector256.Create(origY);
        var vScaleX = Vector256.Create(scaleX);
        var vScaleY = Vector256.Create(scaleY);
        var vZero = Vector256<double>.Zero;
        var vMax = Vector256.Create(65535.0);

        ref SpatialEntry2D<TCoordinate, T> src = ref MemoryMarshal.GetReference(items);
        ref uint kr = ref MemoryMarshal.GetReference(keys);
        int len = items.Length, end = len & ~7, i = 0;
        for (; i < end; i += 8)
        {
            nuint u = (nuint)i;
            Quantize4Rect2DInt(ref src, u, vOrigX, vOrigY, vScaleX, vScaleY, vZero, vMax, out Vector128<uint> ix0, out Vector128<uint> iy0);
            Quantize4Rect2DInt(ref src, u + 4, vOrigX, vOrigY, vScaleX, vScaleY, vZero, vMax, out Vector128<uint> ix1, out Vector128<uint> iy1);
            PackedHilbertOrder.Encode(Vector256.Create(ix0, ix1), Vector256.Create(iy0, iy1)).StoreUnsafe(ref kr, u);
        }
        for (; i < len; i++)
        {
            Rectangle2D<TCoordinate> rc = Unsafe.Add(ref src, (nuint)i).Bounds;
            Rectangle2D<int> b = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<int>>(ref rc);
            uint ix = (uint)Math.Clamp(((double)b.MinX + b.MaxX - origX) * scaleX, 0.0, 65535.0);
            uint iy = (uint)Math.Clamp(((double)b.MinY + b.MaxY - origY) * scaleY, 0.0, 65535.0);
            Unsafe.Add(ref kr, (nuint)i) = HilbertOrder.Encode(ix, iy);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Quantize4Rect2DInt<TCoordinate, T>(
        ref SpatialEntry2D<TCoordinate, T> src, nuint u,
        Vector256<double> vOrigX, Vector256<double> vOrigY,
        Vector256<double> vScaleX, Vector256<double> vScaleY,
        Vector256<double> vZero, Vector256<double> vMax,
        out Vector128<uint> ix, out Vector128<uint> iy)
        where TCoordinate : struct, INumber<TCoordinate>
    {
        Rectangle2D<TCoordinate> c0 = Unsafe.Add(ref src, u).Bounds;
        Rectangle2D<TCoordinate> c1 = Unsafe.Add(ref src, u + 1).Bounds;
        Rectangle2D<TCoordinate> c2 = Unsafe.Add(ref src, u + 2).Bounds;
        Rectangle2D<TCoordinate> c3 = Unsafe.Add(ref src, u + 3).Bounds;
        Rectangle2D<int> b0 = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<int>>(ref c0);
        Rectangle2D<int> b1 = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<int>>(ref c1);
        Rectangle2D<int> b2 = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<int>>(ref c2);
        Rectangle2D<int> b3 = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<int>>(ref c3);

        var minX = Avx.ConvertToVector256Double(Vector128.Create(b0.MinX, b1.MinX, b2.MinX, b3.MinX));
        var maxX = Avx.ConvertToVector256Double(Vector128.Create(b0.MaxX, b1.MaxX, b2.MaxX, b3.MaxX));
        var minY = Avx.ConvertToVector256Double(Vector128.Create(b0.MinY, b1.MinY, b2.MinY, b3.MinY));
        var maxY = Avx.ConvertToVector256Double(Vector128.Create(b0.MaxY, b1.MaxY, b2.MaxY, b3.MaxY));

        var x = Avx.Min(Avx.Max(((minX + maxX) - vOrigX) * vScaleX, vZero), vMax);
        var y = Avx.Min(Avx.Max(((minY + maxY) - vOrigY) * vScaleY, vZero), vMax);
        ix = Avx.ConvertToVector128Int32WithTruncation(x).AsUInt32();
        iy = Avx.ConvertToVector128Int32WithTruncation(y).AsUInt32();
    }

    private static void FillKeys2DFloatAvx2<TCoordinate, T>(
        ReadOnlySpan<SpatialEntry2D<TCoordinate, T>> items, Span<uint> keys, in Rectangle2D<TCoordinate> extent)
        where TCoordinate : struct, INumber<TCoordinate>
    {
        Rectangle2D<float> ext = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<float>>(ref Unsafe.AsRef(in extent));
        double origX = ext.MinX * 0.5, origY = ext.MinY * 0.5;
        double widthX = ext.MaxX * 0.5 - origX, widthY = ext.MaxY * 0.5 - origY;
        double scaleX = widthX > 0 ? 65535.0 / widthX : 0.0;
        double scaleY = widthY > 0 ? 65535.0 / widthY : 0.0;
        if (!double.IsFinite(scaleX) || !double.IsFinite(scaleY))
        {
            FillKeys2DScalar(items, keys, in extent);
            return;
        }

        var vQuarter = Vector256.Create(0.25);
        var vOrigX = Vector256.Create(origX);
        var vOrigY = Vector256.Create(origY);
        var vScaleX = Vector256.Create(scaleX);
        var vScaleY = Vector256.Create(scaleY);
        var vZero = Vector256<double>.Zero;
        var vMax = Vector256.Create(65535.0);

        ref SpatialEntry2D<TCoordinate, T> src = ref MemoryMarshal.GetReference(items);
        ref uint kr = ref MemoryMarshal.GetReference(keys);
        int len = items.Length, end = len & ~7, i = 0;
        for (; i < end; i += 8)
        {
            nuint u = (nuint)i;
            Quantize4Rect2DFloat(ref src, u, vQuarter, vOrigX, vOrigY, vScaleX, vScaleY, vZero, vMax, out Vector128<uint> ix0, out Vector128<uint> iy0);
            Quantize4Rect2DFloat(ref src, u + 4, vQuarter, vOrigX, vOrigY, vScaleX, vScaleY, vZero, vMax, out Vector128<uint> ix1, out Vector128<uint> iy1);
            PackedHilbertOrder.Encode(Vector256.Create(ix0, ix1), Vector256.Create(iy0, iy1)).StoreUnsafe(ref kr, u);
        }
        for (; i < len; i++)
        {
            Rectangle2D<TCoordinate> rc = Unsafe.Add(ref src, (nuint)i).Bounds;
            Rectangle2D<float> b = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<float>>(ref rc);
            uint ix = (uint)Math.Clamp((b.MinX * 0.25 + b.MaxX * 0.25 - origX) * scaleX, 0.0, 65535.0);
            uint iy = (uint)Math.Clamp((b.MinY * 0.25 + b.MaxY * 0.25 - origY) * scaleY, 0.0, 65535.0);
            Unsafe.Add(ref kr, (nuint)i) = HilbertOrder.Encode(ix, iy);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Quantize4Rect2DFloat<TCoordinate, T>(
        ref SpatialEntry2D<TCoordinate, T> src, nuint u,
        Vector256<double> vQuarter,
        Vector256<double> vOrigX, Vector256<double> vOrigY,
        Vector256<double> vScaleX, Vector256<double> vScaleY,
        Vector256<double> vZero, Vector256<double> vMax,
        out Vector128<uint> ix, out Vector128<uint> iy)
        where TCoordinate : struct, INumber<TCoordinate>
    {
        Rectangle2D<TCoordinate> c0 = Unsafe.Add(ref src, u).Bounds;
        Rectangle2D<TCoordinate> c1 = Unsafe.Add(ref src, u + 1).Bounds;
        Rectangle2D<TCoordinate> c2 = Unsafe.Add(ref src, u + 2).Bounds;
        Rectangle2D<TCoordinate> c3 = Unsafe.Add(ref src, u + 3).Bounds;
        Rectangle2D<float> b0 = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<float>>(ref c0);
        Rectangle2D<float> b1 = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<float>>(ref c1);
        Rectangle2D<float> b2 = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<float>>(ref c2);
        Rectangle2D<float> b3 = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<float>>(ref c3);

        var minX = Avx.ConvertToVector256Double(Vector128.Create(b0.MinX, b1.MinX, b2.MinX, b3.MinX));
        var maxX = Avx.ConvertToVector256Double(Vector128.Create(b0.MaxX, b1.MaxX, b2.MaxX, b3.MaxX));
        var minY = Avx.ConvertToVector256Double(Vector128.Create(b0.MinY, b1.MinY, b2.MinY, b3.MinY));
        var maxY = Avx.ConvertToVector256Double(Vector128.Create(b0.MaxY, b1.MaxY, b2.MaxY, b3.MaxY));

        var x = Avx.Min(Avx.Max((minX * vQuarter + maxX * vQuarter - vOrigX) * vScaleX, vZero), vMax);
        var y = Avx.Min(Avx.Max((minY * vQuarter + maxY * vQuarter - vOrigY) * vScaleY, vZero), vMax);
        ix = Avx.ConvertToVector128Int32WithTruncation(x).AsUInt32();
        iy = Avx.ConvertToVector128Int32WithTruncation(y).AsUInt32();
    }

    private static void FillKeys2DDoubleAvx2<TCoordinate, T>(
        ReadOnlySpan<SpatialEntry2D<TCoordinate, T>> items, Span<uint> keys, in Rectangle2D<TCoordinate> extent)
        where TCoordinate : struct, INumber<TCoordinate>
    {
        Rectangle2D<double> ext = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<double>>(ref Unsafe.AsRef(in extent));
        double origX = ext.MinX * 0.5, origY = ext.MinY * 0.5;
        double widthX = ext.MaxX * 0.5 - origX, widthY = ext.MaxY * 0.5 - origY;
        double scaleX = widthX > 0 ? 65535.0 / widthX : 0.0;
        double scaleY = widthY > 0 ? 65535.0 / widthY : 0.0;
        if (!double.IsFinite(scaleX) || !double.IsFinite(scaleY))
        {
            FillKeys2DScalar(items, keys, in extent);
            return;
        }

        var vQuarter = Vector256.Create(0.25);
        var vOrigX = Vector256.Create(origX);
        var vOrigY = Vector256.Create(origY);
        var vScaleX = Vector256.Create(scaleX);
        var vScaleY = Vector256.Create(scaleY);
        var vZero = Vector256<double>.Zero;
        var vMax = Vector256.Create(65535.0);

        ref SpatialEntry2D<TCoordinate, T> src = ref MemoryMarshal.GetReference(items);
        ref uint kr = ref MemoryMarshal.GetReference(keys);
        int len = items.Length, end = len & ~7, i = 0;
        for (; i < end; i += 8)
        {
            nuint u = (nuint)i;
            Quantize4Rect2DDouble(ref src, u, vQuarter, vOrigX, vOrigY, vScaleX, vScaleY, vZero, vMax, out Vector128<uint> ix0, out Vector128<uint> iy0);
            Quantize4Rect2DDouble(ref src, u + 4, vQuarter, vOrigX, vOrigY, vScaleX, vScaleY, vZero, vMax, out Vector128<uint> ix1, out Vector128<uint> iy1);
            PackedHilbertOrder.Encode(Vector256.Create(ix0, ix1), Vector256.Create(iy0, iy1)).StoreUnsafe(ref kr, u);
        }
        for (; i < len; i++)
        {
            Rectangle2D<TCoordinate> rc = Unsafe.Add(ref src, (nuint)i).Bounds;
            Rectangle2D<double> b = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<double>>(ref rc);
            uint ix = (uint)Math.Clamp((b.MinX * 0.25 + b.MaxX * 0.25 - origX) * scaleX, 0.0, 65535.0);
            uint iy = (uint)Math.Clamp((b.MinY * 0.25 + b.MaxY * 0.25 - origY) * scaleY, 0.0, 65535.0);
            Unsafe.Add(ref kr, (nuint)i) = HilbertOrder.Encode(ix, iy);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Quantize4Rect2DDouble<TCoordinate, T>(
        ref SpatialEntry2D<TCoordinate, T> src, nuint u,
        Vector256<double> vQuarter,
        Vector256<double> vOrigX, Vector256<double> vOrigY,
        Vector256<double> vScaleX, Vector256<double> vScaleY,
        Vector256<double> vZero, Vector256<double> vMax,
        out Vector128<uint> ix, out Vector128<uint> iy)
        where TCoordinate : struct, INumber<TCoordinate>
    {
        Rectangle2D<TCoordinate> c0 = Unsafe.Add(ref src, u).Bounds;
        Rectangle2D<TCoordinate> c1 = Unsafe.Add(ref src, u + 1).Bounds;
        Rectangle2D<TCoordinate> c2 = Unsafe.Add(ref src, u + 2).Bounds;
        Rectangle2D<TCoordinate> c3 = Unsafe.Add(ref src, u + 3).Bounds;
        Rectangle2D<double> b0 = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<double>>(ref c0);
        Rectangle2D<double> b1 = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<double>>(ref c1);
        Rectangle2D<double> b2 = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<double>>(ref c2);
        Rectangle2D<double> b3 = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<double>>(ref c3);

        var minX = Vector256.Create(b0.MinX, b1.MinX, b2.MinX, b3.MinX);
        var maxX = Vector256.Create(b0.MaxX, b1.MaxX, b2.MaxX, b3.MaxX);
        var minY = Vector256.Create(b0.MinY, b1.MinY, b2.MinY, b3.MinY);
        var maxY = Vector256.Create(b0.MaxY, b1.MaxY, b2.MaxY, b3.MaxY);

        var x = Avx.Min(Avx.Max((minX * vQuarter + maxX * vQuarter - vOrigX) * vScaleX, vZero), vMax);
        var y = Avx.Min(Avx.Max((minY * vQuarter + maxY * vQuarter - vOrigY) * vScaleY, vZero), vMax);
        ix = Avx.ConvertToVector128Int32WithTruncation(x).AsUInt32();
        iy = Avx.ConvertToVector128Int32WithTruncation(y).AsUInt32();
    }

    private const ulong MaxFastLongWidth = (1UL << 51) - 1UL;
    private const long DoubleBiasBits = 0x4330_0000_0000_0000L; // 2^52
    private const double DoubleBiasValue = 4503599627370496.0;

    private static bool TryFillKeys3DLongAvx2<TCoordinate, T>(
        ReadOnlySpan<SpatialEntry3D<TCoordinate, T>> items, Span<uint> keys, in Box<TCoordinate> extent)
        where TCoordinate : struct, INumber<TCoordinate>
    {
        Box<long> ext = Unsafe.As<Box<TCoordinate>, Box<long>>(ref Unsafe.AsRef(in extent));
        ulong widthX = unchecked((ulong)(ext.MaxX - ext.MinX));
        ulong widthY = unchecked((ulong)(ext.MaxY - ext.MinY));
        ulong widthZ = unchecked((ulong)(ext.MaxZ - ext.MinZ));
        if ((widthX | widthY | widthZ) > MaxFastLongWidth)
            return false;

        double scaleX = widthX > 0 ? 1023.0 / (2.0 * widthX) : 0.0;
        double scaleY = widthY > 0 ? 1023.0 / (2.0 * widthY) : 0.0;
        double scaleZ = widthZ > 0 ? 1023.0 / (2.0 * widthZ) : 0.0;

        var vExtMinX = Vector256.Create(ext.MinX);
        var vExtMinY = Vector256.Create(ext.MinY);
        var vExtMinZ = Vector256.Create(ext.MinZ);
        var vBias = Vector256.Create(DoubleBiasBits);
        var vBiasD = Vector256.Create(DoubleBiasValue);
        var vScaleX = Vector256.Create(scaleX);
        var vScaleY = Vector256.Create(scaleY);
        var vScaleZ = Vector256.Create(scaleZ);
        var vZero = Vector256<double>.Zero;
        var vMax = Vector256.Create(1023.0);

        ref SpatialEntry3D<TCoordinate, T> src = ref MemoryMarshal.GetReference(items);
        ref uint kr = ref MemoryMarshal.GetReference(keys);
        int len = items.Length, end = len & ~7, i = 0;
        for (; i < end; i += 8)
        {
            nuint u = (nuint)i;
            Quantize4Box3DLong(ref src, u, vExtMinX, vExtMinY, vExtMinZ, vBias, vBiasD, vScaleX, vScaleY, vScaleZ, vZero, vMax,
                out Vector128<uint> ix0, out Vector128<uint> iy0, out Vector128<uint> iz0);
            Quantize4Box3DLong(ref src, u + 4, vExtMinX, vExtMinY, vExtMinZ, vBias, vBiasD, vScaleX, vScaleY, vScaleZ, vZero, vMax,
                out Vector128<uint> ix1, out Vector128<uint> iy1, out Vector128<uint> iz1);
            SpatialOrder3D.Hilbert(Vector256.Create(ix0, ix1), Vector256.Create(iy0, iy1), Vector256.Create(iz0, iz1))
                .StoreUnsafe(ref kr, u);
        }
        for (; i < len; i++)
        {
            Box<TCoordinate> bc = Unsafe.Add(ref src, (nuint)i).Bounds;
            Box<long> b = Unsafe.As<Box<TCoordinate>, Box<long>>(ref bc);
            uint ix = (uint)Math.Clamp((double)(unchecked((ulong)(b.MinX - ext.MinX)) + unchecked((ulong)(b.MaxX - ext.MinX))) * scaleX, 0.0, 1023.0);
            uint iy = (uint)Math.Clamp((double)(unchecked((ulong)(b.MinY - ext.MinY)) + unchecked((ulong)(b.MaxY - ext.MinY))) * scaleY, 0.0, 1023.0);
            uint iz = (uint)Math.Clamp((double)(unchecked((ulong)(b.MinZ - ext.MinZ)) + unchecked((ulong)(b.MaxZ - ext.MinZ))) * scaleZ, 0.0, 1023.0);
            Unsafe.Add(ref kr, (nuint)i) = SpatialOrder3D.Hilbert(ix, iy, iz);
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Quantize4Box3DLong<TCoordinate, T>(
        ref SpatialEntry3D<TCoordinate, T> src, nuint u,
        Vector256<long> vExtMinX, Vector256<long> vExtMinY, Vector256<long> vExtMinZ,
        Vector256<long> vBias, Vector256<double> vBiasD,
        Vector256<double> vScaleX, Vector256<double> vScaleY, Vector256<double> vScaleZ,
        Vector256<double> vZero, Vector256<double> vMax,
        out Vector128<uint> ix, out Vector128<uint> iy, out Vector128<uint> iz)
        where TCoordinate : struct, INumber<TCoordinate>
    {
        Box<TCoordinate> c0 = Unsafe.Add(ref src, u).Bounds;
        Box<TCoordinate> c1 = Unsafe.Add(ref src, u + 1).Bounds;
        Box<TCoordinate> c2 = Unsafe.Add(ref src, u + 2).Bounds;
        Box<TCoordinate> c3 = Unsafe.Add(ref src, u + 3).Bounds;
        Box<long> b0 = Unsafe.As<Box<TCoordinate>, Box<long>>(ref c0);
        Box<long> b1 = Unsafe.As<Box<TCoordinate>, Box<long>>(ref c1);
        Box<long> b2 = Unsafe.As<Box<TCoordinate>, Box<long>>(ref c2);
        Box<long> b3 = Unsafe.As<Box<TCoordinate>, Box<long>>(ref c3);

        var sumX = Avx2.Add(Avx2.Subtract(Vector256.Create(b0.MinX, b1.MinX, b2.MinX, b3.MinX), vExtMinX),
                            Avx2.Subtract(Vector256.Create(b0.MaxX, b1.MaxX, b2.MaxX, b3.MaxX), vExtMinX));
        var sumY = Avx2.Add(Avx2.Subtract(Vector256.Create(b0.MinY, b1.MinY, b2.MinY, b3.MinY), vExtMinY),
                            Avx2.Subtract(Vector256.Create(b0.MaxY, b1.MaxY, b2.MaxY, b3.MaxY), vExtMinY));
        var sumZ = Avx2.Add(Avx2.Subtract(Vector256.Create(b0.MinZ, b1.MinZ, b2.MinZ, b3.MinZ), vExtMinZ),
                            Avx2.Subtract(Vector256.Create(b0.MaxZ, b1.MaxZ, b2.MaxZ, b3.MaxZ), vExtMinZ));

        var x = Avx.Min(Avx.Max(Avx.Subtract(Avx2.Or(sumX, vBias).AsDouble(), vBiasD) * vScaleX, vZero), vMax);
        var y = Avx.Min(Avx.Max(Avx.Subtract(Avx2.Or(sumY, vBias).AsDouble(), vBiasD) * vScaleY, vZero), vMax);
        var z = Avx.Min(Avx.Max(Avx.Subtract(Avx2.Or(sumZ, vBias).AsDouble(), vBiasD) * vScaleZ, vZero), vMax);

        ix = Avx.ConvertToVector128Int32WithTruncation(x).AsUInt32();
        iy = Avx.ConvertToVector128Int32WithTruncation(y).AsUInt32();
        iz = Avx.ConvertToVector128Int32WithTruncation(z).AsUInt32();
    }

    private static bool TryFillKeys2DLongAvx2<TCoordinate, T>(
        ReadOnlySpan<SpatialEntry2D<TCoordinate, T>> items, Span<uint> keys, in Rectangle2D<TCoordinate> extent)
        where TCoordinate : struct, INumber<TCoordinate>
    {
        Rectangle2D<long> ext = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<long>>(ref Unsafe.AsRef(in extent));
        ulong widthX = unchecked((ulong)(ext.MaxX - ext.MinX));
        ulong widthY = unchecked((ulong)(ext.MaxY - ext.MinY));
        if ((widthX | widthY) > MaxFastLongWidth)
            return false;

        double scaleX = widthX > 0 ? 65535.0 / (2.0 * widthX) : 0.0;
        double scaleY = widthY > 0 ? 65535.0 / (2.0 * widthY) : 0.0;

        var vExtMinX = Vector256.Create(ext.MinX);
        var vExtMinY = Vector256.Create(ext.MinY);
        var vBias = Vector256.Create(DoubleBiasBits);
        var vBiasD = Vector256.Create(DoubleBiasValue);
        var vScaleX = Vector256.Create(scaleX);
        var vScaleY = Vector256.Create(scaleY);
        var vZero = Vector256<double>.Zero;
        var vMax = Vector256.Create(65535.0);

        ref SpatialEntry2D<TCoordinate, T> src = ref MemoryMarshal.GetReference(items);
        ref uint kr = ref MemoryMarshal.GetReference(keys);
        int len = items.Length, end = len & ~7, i = 0;
        for (; i < end; i += 8)
        {
            nuint u = (nuint)i;
            Quantize4Rect2DLong(ref src, u, vExtMinX, vExtMinY, vBias, vBiasD, vScaleX, vScaleY, vZero, vMax, out Vector128<uint> ix0, out Vector128<uint> iy0);
            Quantize4Rect2DLong(ref src, u + 4, vExtMinX, vExtMinY, vBias, vBiasD, vScaleX, vScaleY, vZero, vMax, out Vector128<uint> ix1, out Vector128<uint> iy1);
            PackedHilbertOrder.Encode(Vector256.Create(ix0, ix1), Vector256.Create(iy0, iy1)).StoreUnsafe(ref kr, u);
        }
        for (; i < len; i++)
        {
            Rectangle2D<TCoordinate> rc = Unsafe.Add(ref src, (nuint)i).Bounds;
            Rectangle2D<long> b = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<long>>(ref rc);
            uint ix = (uint)Math.Clamp((double)(unchecked((ulong)(b.MinX - ext.MinX)) + unchecked((ulong)(b.MaxX - ext.MinX))) * scaleX, 0.0, 65535.0);
            uint iy = (uint)Math.Clamp((double)(unchecked((ulong)(b.MinY - ext.MinY)) + unchecked((ulong)(b.MaxY - ext.MinY))) * scaleY, 0.0, 65535.0);
            Unsafe.Add(ref kr, (nuint)i) = HilbertOrder.Encode(ix, iy);
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Quantize4Rect2DLong<TCoordinate, T>(
        ref SpatialEntry2D<TCoordinate, T> src, nuint u,
        Vector256<long> vExtMinX, Vector256<long> vExtMinY,
        Vector256<long> vBias, Vector256<double> vBiasD,
        Vector256<double> vScaleX, Vector256<double> vScaleY,
        Vector256<double> vZero, Vector256<double> vMax,
        out Vector128<uint> ix, out Vector128<uint> iy)
        where TCoordinate : struct, INumber<TCoordinate>
    {
        Rectangle2D<TCoordinate> c0 = Unsafe.Add(ref src, u).Bounds;
        Rectangle2D<TCoordinate> c1 = Unsafe.Add(ref src, u + 1).Bounds;
        Rectangle2D<TCoordinate> c2 = Unsafe.Add(ref src, u + 2).Bounds;
        Rectangle2D<TCoordinate> c3 = Unsafe.Add(ref src, u + 3).Bounds;
        Rectangle2D<long> b0 = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<long>>(ref c0);
        Rectangle2D<long> b1 = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<long>>(ref c1);
        Rectangle2D<long> b2 = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<long>>(ref c2);
        Rectangle2D<long> b3 = Unsafe.As<Rectangle2D<TCoordinate>, Rectangle2D<long>>(ref c3);

        var sumX = Avx2.Add(Avx2.Subtract(Vector256.Create(b0.MinX, b1.MinX, b2.MinX, b3.MinX), vExtMinX),
                            Avx2.Subtract(Vector256.Create(b0.MaxX, b1.MaxX, b2.MaxX, b3.MaxX), vExtMinX));
        var sumY = Avx2.Add(Avx2.Subtract(Vector256.Create(b0.MinY, b1.MinY, b2.MinY, b3.MinY), vExtMinY),
                            Avx2.Subtract(Vector256.Create(b0.MaxY, b1.MaxY, b2.MaxY, b3.MaxY), vExtMinY));

        var x = Avx.Min(Avx.Max(Avx.Subtract(Avx2.Or(sumX, vBias).AsDouble(), vBiasD) * vScaleX, vZero), vMax);
        var y = Avx.Min(Avx.Max(Avx.Subtract(Avx2.Or(sumY, vBias).AsDouble(), vBiasD) * vScaleY, vZero), vMax);

        ix = Avx.ConvertToVector128Int32WithTruncation(x).AsUInt32();
        iy = Avx.ConvertToVector128Int32WithTruncation(y).AsUInt32();
    }

    private static void FillKeys2DScalar<TCoordinate, T>(
        ReadOnlySpan<SpatialEntry2D<TCoordinate, T>> items, Span<uint> keys, in Rectangle2D<TCoordinate> extent)
        where TCoordinate : struct, INumber<TCoordinate>
    {
        var axisX = new SpatialKeyAxis<TCoordinate>(extent.MinX, extent.MaxX, 65535);
        var axisY = new SpatialKeyAxis<TCoordinate>(extent.MinY, extent.MaxY, 65535);
        ref SpatialEntry2D<TCoordinate, T> src = ref MemoryMarshal.GetReference(items);
        ref uint kr = ref MemoryMarshal.GetReference(keys);
        for (nuint i = 0; i < (nuint)items.Length; i++)
        {
            Rectangle2D<TCoordinate> b = Unsafe.Add(ref src, i).Bounds;
            Unsafe.Add(ref kr, i) = HilbertOrder.Encode(axisX.Center(b.MinX, b.MaxX), axisY.Center(b.MinY, b.MaxY));
        }
    }
}
