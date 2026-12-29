using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Tedd.RTree;

/// <summary>
/// 128-byte AoSoA block storing 4 two-dimensional double rectangles across 2 cache lines:
/// MinX[0..3], MaxX[0..3] on line 0 and MinY[0..3], MaxY[0..3] on line 1.
/// Unused tail lanes are filled with (+Inf, -Inf, +Inf, -Inf), which never intersects any finite
/// query and acts as the exact identity element for Min/Max bounding-box union.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct BoxBlock4
{
    public double MinX0, MinX1, MinX2, MinX3;
    public double MaxX0, MaxX1, MaxX2, MaxX3;
    public double MinY0, MinY1, MinY2, MinY3;
    public double MaxY0, MaxY1, MaxY2, MaxY3;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void FillEmpty(ref BoxBlock4 blk)
    {
        if (Avx.IsSupported)
        {
            var posInf = Vector256.Create(double.PositiveInfinity);
            var negInf = Vector256.Create(double.NegativeInfinity);
            ref double p = ref blk.MinX0;
            posInf.StoreUnsafe(ref p, 0);
            negInf.StoreUnsafe(ref p, 4);
            posInf.StoreUnsafe(ref p, 8);
            negInf.StoreUnsafe(ref p, 12);
        }
        else
        {
            blk.MinX0 = blk.MinX1 = blk.MinX2 = blk.MinX3 = double.PositiveInfinity;
            blk.MaxX0 = blk.MaxX1 = blk.MaxX2 = blk.MaxX3 = double.NegativeInfinity;
            blk.MinY0 = blk.MinY1 = blk.MinY2 = blk.MinY3 = double.PositiveInfinity;
            blk.MaxY0 = blk.MaxY1 = blk.MaxY2 = blk.MaxY3 = double.NegativeInfinity;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void SetLane(ref BoxBlock4 b0, nuint slot, in Rectangle r)
    {
        ref double p = ref Unsafe.Add(ref b0, slot >> 2).MinX0;
        nuint lane = slot & 3;
        Unsafe.Add(ref p, lane) = r.MinX;
        Unsafe.Add(ref p, lane + 4) = r.MaxX;
        Unsafe.Add(ref p, lane + 8) = r.MinY;
        Unsafe.Add(ref p, lane + 12) = r.MaxY;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void ClearLane(ref BoxBlock4 b0, nuint slot)
    {
        ref double p = ref Unsafe.Add(ref b0, slot >> 2).MinX0;
        nuint lane = slot & 3;
        Unsafe.Add(ref p, lane) = double.PositiveInfinity;
        Unsafe.Add(ref p, lane + 4) = double.NegativeInfinity;
        Unsafe.Add(ref p, lane + 8) = double.PositiveInfinity;
        Unsafe.Add(ref p, lane + 12) = double.NegativeInfinity;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void CopyLane(ref BoxBlock4 dstBase, nuint dstSlot, ref BoxBlock4 srcBase, nuint srcSlot)
    {
        ref double dst = ref Unsafe.Add(ref dstBase, dstSlot >> 2).MinX0;
        ref double src = ref Unsafe.Add(ref srcBase, srcSlot >> 2).MinX0;
        nuint dl = dstSlot & 3;
        nuint sl = srcSlot & 3;
        Unsafe.Add(ref dst, dl) = Unsafe.Add(ref src, sl);
        Unsafe.Add(ref dst, dl + 4) = Unsafe.Add(ref src, sl + 4);
        Unsafe.Add(ref dst, dl + 8) = Unsafe.Add(ref src, sl + 8);
        Unsafe.Add(ref dst, dl + 12) = Unsafe.Add(ref src, sl + 12);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Rectangle ReadLane(ref BoxBlock4 b0, nuint slot)
    {
        ref double p = ref Unsafe.Add(ref b0, slot >> 2).MinX0;
        nuint lane = slot & 3;
        return Rectangle.CreateUnchecked(
            Unsafe.Add(ref p, lane),
            Unsafe.Add(ref p, lane + 8),
            Unsafe.Add(ref p, lane + 4),
            Unsafe.Add(ref p, lane + 12));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void StoreTransposed(
        ref BoxBlock4 blk, in Rectangle r0, in Rectangle r1, in Rectangle r2, in Rectangle r3)
    {
        if (Avx.IsSupported)
        {
            var v0 = Vector256.LoadUnsafe(ref Unsafe.As<Rectangle, double>(ref Unsafe.AsRef(in r0)));
            var v1 = Vector256.LoadUnsafe(ref Unsafe.As<Rectangle, double>(ref Unsafe.AsRef(in r1)));
            var v2 = Vector256.LoadUnsafe(ref Unsafe.As<Rectangle, double>(ref Unsafe.AsRef(in r2)));
            var v3 = Vector256.LoadUnsafe(ref Unsafe.As<Rectangle, double>(ref Unsafe.AsRef(in r3)));
            var x01 = Avx.UnpackLow(v0, v1);
            var x23 = Avx.UnpackLow(v2, v3);
            var y01 = Avx.UnpackHigh(v0, v1);
            var y23 = Avx.UnpackHigh(v2, v3);
            ref double p = ref blk.MinX0;
            Avx.Permute2x128(x01, x23, 0x20).StoreUnsafe(ref p, 0);
            Avx.Permute2x128(x01, x23, 0x31).StoreUnsafe(ref p, 4);
            Avx.Permute2x128(y01, y23, 0x20).StoreUnsafe(ref p, 8);
            Avx.Permute2x128(y01, y23, 0x31).StoreUnsafe(ref p, 12);
            return;
        }

        blk.MinX0 = r0.MinX; blk.MinX1 = r1.MinX; blk.MinX2 = r2.MinX; blk.MinX3 = r3.MinX;
        blk.MaxX0 = r0.MaxX; blk.MaxX1 = r1.MaxX; blk.MaxX2 = r2.MaxX; blk.MaxX3 = r3.MaxX;
        blk.MinY0 = r0.MinY; blk.MinY1 = r1.MinY; blk.MinY2 = r2.MinY; blk.MinY3 = r3.MinY;
        blk.MaxY0 = r0.MaxY; blk.MaxY1 = r1.MaxY; blk.MaxY2 = r2.MaxY; blk.MaxY3 = r3.MaxY;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void UnionBlocks(
        ref BoxBlock4 blocksRef, int startBlock, int blockCount,
        out double minX, out double maxX, out double minY, out double maxY)
    {
        if (Avx.IsSupported)
        {
            ref double p0 = ref Unsafe.Add(ref blocksRef, (nuint)startBlock).MinX0;
            Vector256<double> vMinX = Vector256.LoadUnsafe(ref p0, 0);
            Vector256<double> vMaxX = Vector256.LoadUnsafe(ref p0, 4);
            Vector256<double> vMinY = Vector256.LoadUnsafe(ref p0, 8);
            Vector256<double> vMaxY = Vector256.LoadUnsafe(ref p0, 12);

            for (int b = 1; b < blockCount; b++)
            {
                ref double pb = ref Unsafe.Add(ref blocksRef, (nuint)(startBlock + b)).MinX0;
                vMinX = Avx.Min(vMinX, Vector256.LoadUnsafe(ref pb, 0));
                vMaxX = Avx.Max(vMaxX, Vector256.LoadUnsafe(ref pb, 4));
                vMinY = Avx.Min(vMinY, Vector256.LoadUnsafe(ref pb, 8));
                vMaxY = Avx.Max(vMaxY, Vector256.LoadUnsafe(ref pb, 12));
            }

            Vector128<double> loMinX = Sse2.Min(vMinX.GetLower(), vMinX.GetUpper());
            minX = Sse2.MinScalar(loMinX, Sse2.UnpackHigh(loMinX, loMinX)).ToScalar();
            Vector128<double> loMaxX = Sse2.Max(vMaxX.GetLower(), vMaxX.GetUpper());
            maxX = Sse2.MaxScalar(loMaxX, Sse2.UnpackHigh(loMaxX, loMaxX)).ToScalar();
            Vector128<double> loMinY = Sse2.Min(vMinY.GetLower(), vMinY.GetUpper());
            minY = Sse2.MinScalar(loMinY, Sse2.UnpackHigh(loMinY, loMinY)).ToScalar();
            Vector128<double> loMaxY = Sse2.Max(vMaxY.GetLower(), vMaxY.GetUpper());
            maxY = Sse2.MaxScalar(loMaxY, Sse2.UnpackHigh(loMaxY, loMaxY)).ToScalar();
            return;
        }

        double x0 = double.PositiveInfinity, x1 = double.NegativeInfinity;
        double y0 = double.PositiveInfinity, y1 = double.NegativeInfinity;
        for (int b = 0; b < blockCount; b++)
        {
            ref double pb = ref Unsafe.Add(ref blocksRef, (nuint)(startBlock + b)).MinX0;
            for (int lane = 0; lane < 4; lane++)
            {
                double lx0 = Unsafe.Add(ref pb, (nuint)lane);
                double lx1 = Unsafe.Add(ref pb, (nuint)(lane + 4));
                double ly0 = Unsafe.Add(ref pb, (nuint)(lane + 8));
                double ly1 = Unsafe.Add(ref pb, (nuint)(lane + 12));
                if (lx0 < x0) x0 = lx0;
                if (lx1 > x1) x1 = lx1;
                if (ly0 < y0) y0 = ly0;
                if (ly1 > y1) y1 = ly1;
            }
        }
        minX = x0; maxX = x1; minY = y0; maxY = y1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Rectangle UnionBlocksRect(ref BoxBlock4 blocksRef, int startBlock, int blockCount)
    {
        UnionBlocks(ref blocksRef, startBlock, blockCount, out double minX, out double maxX, out double minY, out double maxY);
        return Rectangle.CreateUnchecked(minX, minY, maxX, maxY);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint TestBlock4Avx(
        ref BoxBlock4 block,
        Vector256<double> vqMinX, Vector256<double> vqMaxX,
        Vector256<double> vqMinY, Vector256<double> vqMaxY)
    {
        // Placing the query register first folds all four 32-byte memory loads into vcmppd.
        ref double p = ref block.MinX0;
        Vector256<double> hitX = Avx.And(
            Avx.CompareGreaterThanOrEqual(vqMaxX, Vector256.LoadUnsafe(ref p, 0)),
            Avx.CompareLessThanOrEqual(vqMinX, Vector256.LoadUnsafe(ref p, 4)));
        Vector256<double> hitY = Avx.And(
            Avx.CompareGreaterThanOrEqual(vqMaxY, Vector256.LoadUnsafe(ref p, 8)),
            Avx.CompareLessThanOrEqual(vqMinY, Vector256.LoadUnsafe(ref p, 12)));
        return (uint)Avx.MoveMask(Avx.And(hitX, hitY));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint TestBlock4Scalar(ref BoxBlock4 block, double qMinX, double qMaxX, double qMinY, double qMaxY)
    {
        ref double p = ref block.MinX0;
        uint m = 0;
        for (nuint lane = 0; lane < 4; lane++)
        {
            if (Unsafe.Add(ref p, lane) <= qMaxX &&
                Unsafe.Add(ref p, lane + 4) >= qMinX &&
                Unsafe.Add(ref p, lane + 8) <= qMaxY &&
                Unsafe.Add(ref p, lane + 12) >= qMinY)
            {
                m |= 1u << (int)lane;
            }
        }
        return m;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint Test4Blocks(
        ref BoxBlock4 b0,
        Vector256<double> vqMinX, Vector256<double> vqMaxX,
        Vector256<double> vqMinY, Vector256<double> vqMaxY)
    {
        if (Avx.IsSupported)
        {
            uint mask = TestBlock4Avx(ref b0, vqMinX, vqMaxX, vqMinY, vqMaxY);
            mask |= TestBlock4Avx(ref Unsafe.Add(ref b0, 1), vqMinX, vqMaxX, vqMinY, vqMaxY) << 4;
            mask |= TestBlock4Avx(ref Unsafe.Add(ref b0, 2), vqMinX, vqMaxX, vqMinY, vqMaxY) << 8;
            mask |= TestBlock4Avx(ref Unsafe.Add(ref b0, 3), vqMinX, vqMaxX, vqMinY, vqMaxY) << 12;
            return mask;
        }
        double qMinX = vqMinX.ToScalar(), qMaxX = vqMaxX.ToScalar(), qMinY = vqMinY.ToScalar(), qMaxY = vqMaxY.ToScalar();
        uint sm = TestBlock4Scalar(ref b0, qMinX, qMaxX, qMinY, qMaxY);
        sm |= TestBlock4Scalar(ref Unsafe.Add(ref b0, 1), qMinX, qMaxX, qMinY, qMaxY) << 4;
        sm |= TestBlock4Scalar(ref Unsafe.Add(ref b0, 2), qMinX, qMaxX, qMinY, qMaxY) << 8;
        sm |= TestBlock4Scalar(ref Unsafe.Add(ref b0, 3), qMinX, qMaxX, qMinY, qMaxY) << 12;
        return sm;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint TestBlocksUpTo16(ref BoxBlock4 b0, int blockCount, in Rectangle query)
    {
        if (Avx.IsSupported)
        {
            Vector256<double> vqMinX = Vector256.Create(query.MinX);
            Vector256<double> vqMaxX = Vector256.Create(query.MaxX);
            Vector256<double> vqMinY = Vector256.Create(query.MinY);
            Vector256<double> vqMaxY = Vector256.Create(query.MaxY);
            if (blockCount == 4)
                return Test4Blocks(ref b0, vqMinX, vqMaxX, vqMinY, vqMaxY);
            uint m = 0;
            for (int b = 0; b < blockCount; b++)
                m |= TestBlock4Avx(ref Unsafe.Add(ref b0, (nuint)b), vqMinX, vqMaxX, vqMinY, vqMaxY) << (b << 2);
            return m;
        }
        uint sm = 0;
        for (int b = 0; b < blockCount; b++)
            sm |= TestBlock4Scalar(ref Unsafe.Add(ref b0, (nuint)b), query.MinX, query.MaxX, query.MinY, query.MaxY) << (b << 2);
        return sm;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void TestGenericBlocks(
        ref BoxBlock4 b0, int blockCount,
        Vector256<double> vqMinX, Vector256<double> vqMaxX,
        Vector256<double> vqMinY, Vector256<double> vqMaxY,
        out ulong maskLo, out ulong maskHi)
    {
        ulong lo = 0, hi = 0;
        int loBlocks = Math.Min(blockCount, 16);
        if (Avx.IsSupported)
        {
            for (int b = 0; b < loBlocks; b++)
                lo |= (ulong)TestBlock4Avx(ref Unsafe.Add(ref b0, (nuint)b), vqMinX, vqMaxX, vqMinY, vqMaxY) << (b << 2);
            for (int b = 16; b < blockCount; b++)
                hi |= (ulong)TestBlock4Avx(ref Unsafe.Add(ref b0, (nuint)b), vqMinX, vqMaxX, vqMinY, vqMaxY) << ((b - 16) << 2);
        }
        else
        {
            double qMinX = vqMinX.ToScalar(), qMaxX = vqMaxX.ToScalar(), qMinY = vqMinY.ToScalar(), qMaxY = vqMaxY.ToScalar();
            for (int b = 0; b < loBlocks; b++)
                lo |= (ulong)TestBlock4Scalar(ref Unsafe.Add(ref b0, (nuint)b), qMinX, qMaxX, qMinY, qMaxY) << (b << 2);
            for (int b = 16; b < blockCount; b++)
                hi |= (ulong)TestBlock4Scalar(ref Unsafe.Add(ref b0, (nuint)b), qMinX, qMaxX, qMinY, qMaxY) << ((b - 16) << 2);
        }
        maskLo = lo;
        maskHi = hi;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool BoxContained(ref BoxBlock4 b0, nuint bit, double qMinX, double qMaxX, double qMinY, double qMaxY)
    {
        ref double p = ref Unsafe.Add(ref b0, bit >> 2).MinX0;
        nuint lane = bit & 3;
        return qMinX <= Unsafe.Add(ref p, lane) &&
               qMaxX >= Unsafe.Add(ref p, lane + 4) &&
               qMinY <= Unsafe.Add(ref p, lane + 8) &&
               qMaxY >= Unsafe.Add(ref p, lane + 12);
    }

    // Returns 4-bit mask of boxes in block that ARE CONTAINED BY query
    // (qMinX <= box.MinX && qMaxX >= box.MaxX && qMinY <= box.MinY && qMaxY >= box.MaxY).
    // Caller MUST AND with the intersection mask so empty sentinel lanes (+Inf,-Inf) are excluded.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint TestBlock4ContainedByAvx(
        ref BoxBlock4 block,
        Vector256<double> vqMinX, Vector256<double> vqMaxX,
        Vector256<double> vqMinY, Vector256<double> vqMaxY)
    {
        ref double p = ref block.MinX0;
        Vector256<double> cX = Avx.And(
            Avx.CompareLessThanOrEqual(vqMinX, Vector256.LoadUnsafe(ref p, 0)),
            Avx.CompareGreaterThanOrEqual(vqMaxX, Vector256.LoadUnsafe(ref p, 4)));
        Vector256<double> cY = Avx.And(
            Avx.CompareLessThanOrEqual(vqMinY, Vector256.LoadUnsafe(ref p, 8)),
            Avx.CompareGreaterThanOrEqual(vqMaxY, Vector256.LoadUnsafe(ref p, 12)));
        return (uint)Avx.MoveMask(Avx.And(cX, cY));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint Test4BlocksContainedBy(
        ref BoxBlock4 b0,
        Vector256<double> vqMinX, Vector256<double> vqMaxX,
        Vector256<double> vqMinY, Vector256<double> vqMaxY)
    {
        if (Avx.IsSupported)
        {
            uint mask = TestBlock4ContainedByAvx(ref b0, vqMinX, vqMaxX, vqMinY, vqMaxY);
            mask |= TestBlock4ContainedByAvx(ref Unsafe.Add(ref b0, 1), vqMinX, vqMaxX, vqMinY, vqMaxY) << 4;
            mask |= TestBlock4ContainedByAvx(ref Unsafe.Add(ref b0, 2), vqMinX, vqMaxX, vqMinY, vqMaxY) << 8;
            mask |= TestBlock4ContainedByAvx(ref Unsafe.Add(ref b0, 3), vqMinX, vqMaxX, vqMinY, vqMaxY) << 12;
            return mask;
        }
        double qMinX = vqMinX.ToScalar(), qMaxX = vqMaxX.ToScalar(), qMinY = vqMinY.ToScalar(), qMaxY = vqMaxY.ToScalar();
        uint sm = 0;
        for (nuint bit = 0; bit < 16; bit++)
        {
            if (BoxContained(ref b0, bit, qMinX, qMaxX, qMinY, qMaxY))
                sm |= 1u << (int)bit;
        }
        return sm;
    }

    // Returns 4-bit mask of boxes in block that CONTAIN query (box.MinX <= qMinX && box.MaxX >= qMaxX && ...).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint TestContainsBlock4Avx(
        ref BoxBlock4 block,
        Vector256<double> vqMinX, Vector256<double> vqMaxX,
        Vector256<double> vqMinY, Vector256<double> vqMaxY)
    {
        ref double p = ref block.MinX0;
        Vector256<double> cX = Avx.And(
            Avx.CompareGreaterThanOrEqual(vqMinX, Vector256.LoadUnsafe(ref p, 0)),
            Avx.CompareLessThanOrEqual(vqMaxX, Vector256.LoadUnsafe(ref p, 4)));
        Vector256<double> cY = Avx.And(
            Avx.CompareGreaterThanOrEqual(vqMinY, Vector256.LoadUnsafe(ref p, 8)),
            Avx.CompareLessThanOrEqual(vqMaxY, Vector256.LoadUnsafe(ref p, 12)));
        return (uint)Avx.MoveMask(Avx.And(cX, cY));
    }

    // Returns 4-bit mask of boxes in block that EQUAL query exactly.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint TestEqualsBlock4Avx(
        ref BoxBlock4 block,
        Vector256<double> vqMinX, Vector256<double> vqMaxX,
        Vector256<double> vqMinY, Vector256<double> vqMaxY)
    {
        ref double p = ref block.MinX0;
        Vector256<double> eqX = Avx.And(
            Avx.CompareEqual(vqMinX, Vector256.LoadUnsafe(ref p, 0)),
            Avx.CompareEqual(vqMaxX, Vector256.LoadUnsafe(ref p, 4)));
        Vector256<double> eqY = Avx.And(
            Avx.CompareEqual(vqMinY, Vector256.LoadUnsafe(ref p, 8)),
            Avx.CompareEqual(vqMaxY, Vector256.LoadUnsafe(ref p, 12)));
        return (uint)Avx.MoveMask(Avx.And(eqX, eqY));
    }
}

/// <summary>
/// 128-byte AoSoA block storing 8 conservative outward-rounded float branch envelopes across 2 cache lines:
/// MinX[0..7], MaxX[0..7] on line 0 and MinY[0..7], MaxY[0..7] on line 1.
/// Unused tail lanes are filled with float.NaN so IEEE-754 ordered comparisons never match any query
/// (including +/-Infinity) and VMINPS/VMAXPS with loaded lane first ignore NaN lanes during union.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct BranchBlock8
{
    public float MinX0, MinX1, MinX2, MinX3, MinX4, MinX5, MinX6, MinX7;
    public float MaxX0, MaxX1, MaxX2, MaxX3, MaxX4, MaxX5, MaxX6, MaxX7;
    public float MinY0, MinY1, MinY2, MinY3, MinY4, MinY5, MinY6, MinY7;
    public float MaxY0, MaxY1, MaxY2, MaxY3, MaxY4, MaxY5, MaxY6, MaxY7;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float RoundDown(double v)
    {
        float f = (float)v;
        if ((double)f > v) f = MathF.BitDecrement(f);
        return f;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float RoundUp(double v)
    {
        float f = (float)v;
        if ((double)f < v) f = MathF.BitIncrement(f);
        return f;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void FillEmpty(ref BranchBlock8 blk)
    {
        if (Avx.IsSupported)
        {
            var nan = Vector256.Create(float.NaN);
            ref float p = ref blk.MinX0;
            nan.StoreUnsafe(ref p, 0);
            nan.StoreUnsafe(ref p, 8);
            nan.StoreUnsafe(ref p, 16);
            nan.StoreUnsafe(ref p, 24);
        }
        else
        {
            ref float p = ref blk.MinX0;
            for (nuint i = 0; i < 32; i++) Unsafe.Add(ref p, i) = float.NaN;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Union2Blocks(
        ref BranchBlock8 b0,
        out float minX, out float maxX, out float minY, out float maxY)
    {
        if (Avx.IsSupported)
        {
            var posInf = Vector256.Create(float.PositiveInfinity);
            var negInf = Vector256.Create(float.NegativeInfinity);
            ref float p0 = ref b0.MinX0;
            ref float p1 = ref Unsafe.Add(ref b0, 1).MinX0;

            // Loaded vector FIRST so VMINPS/VMAXPS ignores NaN sentinel lanes (SIMD-11).
            var vMinX = Avx.Min(Vector256.LoadUnsafe(ref p1, 0), Avx.Min(Vector256.LoadUnsafe(ref p0, 0), posInf));
            var vMaxX = Avx.Max(Vector256.LoadUnsafe(ref p1, 8), Avx.Max(Vector256.LoadUnsafe(ref p0, 8), negInf));
            var vMinY = Avx.Min(Vector256.LoadUnsafe(ref p1, 16), Avx.Min(Vector256.LoadUnsafe(ref p0, 16), posInf));
            var vMaxY = Avx.Max(Vector256.LoadUnsafe(ref p1, 24), Avx.Max(Vector256.LoadUnsafe(ref p0, 24), negInf));

            minX = HorizontalMinFloat(vMinX);
            maxX = HorizontalMaxFloat(vMaxX);
            minY = HorizontalMinFloat(vMinY);
            maxY = HorizontalMaxFloat(vMaxY);
            return;
        }

        float x0 = float.PositiveInfinity, x1 = float.NegativeInfinity;
        float y0 = float.PositiveInfinity, y1 = float.NegativeInfinity;
        for (nuint b = 0; b < 2; b++)
        {
            ref float p = ref Unsafe.Add(ref b0, b).MinX0;
            for (nuint lane = 0; lane < 8; lane++)
            {
                float lx0 = Unsafe.Add(ref p, lane);
                float lx1 = Unsafe.Add(ref p, lane + 8);
                float ly0 = Unsafe.Add(ref p, lane + 16);
                float ly1 = Unsafe.Add(ref p, lane + 24);
                if (lx0 < x0) x0 = lx0;
                if (lx1 > x1) x1 = lx1;
                if (ly0 < y0) y0 = ly0;
                if (ly1 > y1) y1 = ly1;
            }
        }
        minX = x0; maxX = x1; minY = y0; maxY = y1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float HorizontalMinFloat(Vector256<float> v)
    {
        Vector128<float> lo = Sse.Min(v.GetLower(), v.GetUpper());
        lo = Sse.Min(lo, Sse.MoveHighToLow(lo, lo));
        lo = Sse.MinScalar(lo, Sse.Shuffle(lo, lo, 0x55));
        return lo.ToScalar();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float HorizontalMaxFloat(Vector256<float> v)
    {
        Vector128<float> lo = Sse.Max(v.GetLower(), v.GetUpper());
        lo = Sse.Max(lo, Sse.MoveHighToLow(lo, lo));
        lo = Sse.MaxScalar(lo, Sse.Shuffle(lo, lo, 0x55));
        return lo.ToScalar();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint Test2Blocks(
        ref BranchBlock8 b0,
        Vector256<float> vqMinXDn, Vector256<float> vqMaxXUp,
        Vector256<float> vqMinYDn, Vector256<float> vqMaxYUp)
    {
        if (Avx.IsSupported)
        {
            ref float p0 = ref b0.MinX0;
            Vector256<float> hitX0 = Avx.And(
                Avx.CompareGreaterThanOrEqual(vqMaxXUp, Vector256.LoadUnsafe(ref p0, 0)),
                Avx.CompareLessThanOrEqual(vqMinXDn, Vector256.LoadUnsafe(ref p0, 8)));
            Vector256<float> hitY0 = Avx.And(
                Avx.CompareGreaterThanOrEqual(vqMaxYUp, Vector256.LoadUnsafe(ref p0, 16)),
                Avx.CompareLessThanOrEqual(vqMinYDn, Vector256.LoadUnsafe(ref p0, 24)));
            uint m = (uint)Avx.MoveMask(Avx.And(hitX0, hitY0));

            ref float p1 = ref Unsafe.Add(ref b0, 1).MinX0;
            Vector256<float> hitX1 = Avx.And(
                Avx.CompareGreaterThanOrEqual(vqMaxXUp, Vector256.LoadUnsafe(ref p1, 0)),
                Avx.CompareLessThanOrEqual(vqMinXDn, Vector256.LoadUnsafe(ref p1, 8)));
            Vector256<float> hitY1 = Avx.And(
                Avx.CompareGreaterThanOrEqual(vqMaxYUp, Vector256.LoadUnsafe(ref p1, 16)),
                Avx.CompareLessThanOrEqual(vqMinYDn, Vector256.LoadUnsafe(ref p1, 24)));
            return m | ((uint)Avx.MoveMask(Avx.And(hitX1, hitY1)) << 8);
        }

        float qMinX = vqMinXDn.ToScalar(), qMaxX = vqMaxXUp.ToScalar(), qMinY = vqMinYDn.ToScalar(), qMaxY = vqMaxYUp.ToScalar();
        uint sm = 0;
        for (nuint b = 0; b < 2; b++)
        {
            ref float p = ref Unsafe.Add(ref b0, b).MinX0;
            int shift = (int)(b << 3);
            for (nuint lane = 0; lane < 8; lane++)
            {
                if (Unsafe.Add(ref p, lane) <= qMaxX &&
                    Unsafe.Add(ref p, lane + 8) >= qMinX &&
                    Unsafe.Add(ref p, lane + 16) <= qMaxY &&
                    Unsafe.Add(ref p, lane + 24) >= qMinY)
                    sm |= 1u << (shift + (int)lane);
            }
        }
        return sm;
    }

    // Returns 16-bit mask of widened branch boxes STRICTLY CONTAINED BY the shrunk float query box
    // (qMinXUp <= b.MinX && qMaxXDn >= b.MaxX && qMinYUp <= b.MinY && qMaxYDn >= b.MaxY).
    // Guarantees zero false positives for exact double containment; NaN sentinel lanes return 0.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint Test2BlocksContainedBy(
        ref BranchBlock8 b0,
        float qMinXUp, float qMaxXDn, float qMinYUp, float qMaxYDn)
    {
        if (Avx.IsSupported)
        {
            var vqMinX = Vector256.Create(qMinXUp);
            var vqMaxX = Vector256.Create(qMaxXDn);
            var vqMinY = Vector256.Create(qMinYUp);
            var vqMaxY = Vector256.Create(qMaxYDn);

            ref float p0 = ref b0.MinX0;
            Vector256<float> cX0 = Avx.And(
                Avx.CompareLessThanOrEqual(vqMinX, Vector256.LoadUnsafe(ref p0, 0)),
                Avx.CompareGreaterThanOrEqual(vqMaxX, Vector256.LoadUnsafe(ref p0, 8)));
            Vector256<float> cY0 = Avx.And(
                Avx.CompareLessThanOrEqual(vqMinY, Vector256.LoadUnsafe(ref p0, 16)),
                Avx.CompareGreaterThanOrEqual(vqMaxY, Vector256.LoadUnsafe(ref p0, 24)));
            uint m = (uint)Avx.MoveMask(Avx.And(cX0, cY0));

            ref float p1 = ref Unsafe.Add(ref b0, 1).MinX0;
            Vector256<float> cX1 = Avx.And(
                Avx.CompareLessThanOrEqual(vqMinX, Vector256.LoadUnsafe(ref p1, 0)),
                Avx.CompareGreaterThanOrEqual(vqMaxX, Vector256.LoadUnsafe(ref p1, 8)));
            Vector256<float> cY1 = Avx.And(
                Avx.CompareLessThanOrEqual(vqMinY, Vector256.LoadUnsafe(ref p1, 16)),
                Avx.CompareGreaterThanOrEqual(vqMaxY, Vector256.LoadUnsafe(ref p1, 24)));
            return m | ((uint)Avx.MoveMask(Avx.And(cX1, cY1)) << 8);
        }

        uint sm = 0;
        for (nuint b = 0; b < 2; b++)
        {
            ref float p = ref Unsafe.Add(ref b0, b).MinX0;
            int shift = (int)(b << 3);
            for (nuint lane = 0; lane < 8; lane++)
            {
                if (qMinXUp <= Unsafe.Add(ref p, lane) &&
                    qMaxXDn >= Unsafe.Add(ref p, lane + 8) &&
                    qMinYUp <= Unsafe.Add(ref p, lane + 16) &&
                    qMaxYDn >= Unsafe.Add(ref p, lane + 24))
                    sm |= 1u << (shift + (int)lane);
            }
        }
        return sm;
    }
}
