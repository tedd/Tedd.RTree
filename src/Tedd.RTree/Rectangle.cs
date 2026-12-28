using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Tedd.RTree;

/// <summary>An immutable, axis-aligned two-dimensional rectangle. Edges are inclusive.</summary>
public readonly struct Rectangle : IEquatable<Rectangle>
{
    /// <summary>Minimum horizontal coordinate.</summary>
    public double MinX { get; }
    /// <summary>Minimum vertical coordinate.</summary>
    public double MinY { get; }
    /// <summary>Maximum horizontal coordinate.</summary>
    public double MaxX { get; }
    /// <summary>Maximum vertical coordinate.</summary>
    public double MaxY { get; }

    /// <summary>Creates a rectangle from finite, ordered coordinates.</summary>
    public Rectangle(double minX, double minY, double maxX, double maxY)
    {
        if (!double.IsFinite(minX) || !double.IsFinite(minY) ||
            !double.IsFinite(maxX) || !double.IsFinite(maxY) ||
            minX > maxX || minY > maxY)
            throw new ArgumentOutOfRangeException(nameof(minX), "Coordinates must be finite and ordered.");

        MinX = minX;
        MinY = minY;
        MaxX = maxX;
        MaxY = maxY;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Rectangle(double minX, double minY, double maxX, double maxY, bool _)
    {
        MinX = minX;
        MinY = minY;
        MaxX = maxX;
        MaxY = maxY;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Rectangle CreateUnchecked(double minX, double minY, double maxX, double maxY) =>
        new(minX, minY, maxX, maxY, false);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Rectangle(in Rectangle a, in Rectangle b)
    {
        // Both operands already have finite, ordered coordinates. Min/Max preserve that invariant.
        MinX = Math.Min(a.MinX, b.MinX);
        MinY = Math.Min(a.MinY, b.MinY);
        MaxX = Math.Max(a.MaxX, b.MaxX);
        MaxY = Math.Max(a.MaxY, b.MaxY);
    }

    /// <summary>Whether this rectangle intersects or touches another.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Intersects(in Rectangle other) =>
        MinX <= other.MaxX && MaxX >= other.MinX &&
        MinY <= other.MaxY && MaxY >= other.MinY;

    /// <summary>Whether this rectangle contains another, including its boundary.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Contains(in Rectangle other) =>
        MinX <= other.MinX && MinY <= other.MinY &&
        MaxX >= other.MaxX && MaxY >= other.MaxY;

    internal double Area
    {
        get
        {
            double area = (MaxX - MinX) * (MaxY - MinY);
            return double.IsFinite(area) ? area : double.MaxValue;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Rectangle Union(in Rectangle a, in Rectangle b)
    {
        if (Sse2.IsSupported)
        {
            ref double ra = ref Unsafe.As<Rectangle, double>(ref Unsafe.AsRef(in a));
            ref double rb = ref Unsafe.As<Rectangle, double>(ref Unsafe.AsRef(in b));
            Vector128<double> min = Sse2.Min(Vector128.LoadUnsafe(ref ra), Vector128.LoadUnsafe(ref rb));
            Vector128<double> max = Sse2.Max(Vector128.LoadUnsafe(ref ra, 2), Vector128.LoadUnsafe(ref rb, 2));
            return Unsafe.BitCast<Vector256<double>, Rectangle>(Vector256.Create(min, max));
        }
        return new(a, b);
    }

    internal static Rectangle UnionAll<T>(ReadOnlySpan<SpatialEntry<T>> items)
    {
        int len = items.Length;
        if (Sse2.IsSupported && len >= 4)
        {
            ref SpatialEntry<T> r0 = ref MemoryMarshal.GetReference(items);
            Rectangle b0 = r0.Bounds, b1 = Unsafe.Add(ref r0, 1).Bounds;
            ref double d0 = ref Unsafe.As<Rectangle, double>(ref b0);
            ref double d1 = ref Unsafe.As<Rectangle, double>(ref b1);
            Vector128<double> min0 = Vector128.LoadUnsafe(ref d0);
            Vector128<double> max0 = Vector128.LoadUnsafe(ref d0, 2);
            Vector128<double> min1 = Vector128.LoadUnsafe(ref d1);
            Vector128<double> max1 = Vector128.LoadUnsafe(ref d1, 2);
            nuint i = 2, end = (nuint)(len & ~1);
            for (; i < end; i += 2)
            {
                Rectangle ba = Unsafe.Add(ref r0, i).Bounds;
                Rectangle bb = Unsafe.Add(ref r0, i + 1).Bounds;
                ref double da = ref Unsafe.As<Rectangle, double>(ref ba);
                ref double db = ref Unsafe.As<Rectangle, double>(ref bb);
                min0 = Sse2.Min(min0, Vector128.LoadUnsafe(ref da));
                max0 = Sse2.Max(max0, Vector128.LoadUnsafe(ref da, 2));
                min1 = Sse2.Min(min1, Vector128.LoadUnsafe(ref db));
                max1 = Sse2.Max(max1, Vector128.LoadUnsafe(ref db, 2));
            }
            min0 = Sse2.Min(min0, min1);
            max0 = Sse2.Max(max0, max1);
            if (i < (nuint)len)
            {
                Rectangle bl = Unsafe.Add(ref r0, i).Bounds;
                ref double dl = ref Unsafe.As<Rectangle, double>(ref bl);
                min0 = Sse2.Min(min0, Vector128.LoadUnsafe(ref dl));
                max0 = Sse2.Max(max0, Vector128.LoadUnsafe(ref dl, 2));
            }
            return Unsafe.BitCast<Vector256<double>, Rectangle>(Vector256.Create(min0, max0));
        }
        Rectangle extent = items[0].Bounds;
        for (int i = 1; i < len; i++) extent = Union(extent, items[i].Bounds);
        return extent;
    }

    internal static Rectangle UnionAll(ReadOnlySpan<Rectangle> boxes)
    {
        int len = boxes.Length;
        if (Sse2.IsSupported && len >= 4)
        {
            ref double r = ref Unsafe.As<Rectangle, double>(ref MemoryMarshal.GetReference(boxes));
            Vector128<double> min0 = Vector128.LoadUnsafe(ref r);
            Vector128<double> max0 = Vector128.LoadUnsafe(ref r, 2);
            Vector128<double> min1 = Vector128.LoadUnsafe(ref r, 4);
            Vector128<double> max1 = Vector128.LoadUnsafe(ref r, 6);
            nuint offset = 8, end = (nuint)((len & ~1) * 4);
            for (; offset < end; offset += 8)
            {
                min0 = Sse2.Min(min0, Vector128.LoadUnsafe(ref r, offset));
                max0 = Sse2.Max(max0, Vector128.LoadUnsafe(ref r, offset + 2));
                min1 = Sse2.Min(min1, Vector128.LoadUnsafe(ref r, offset + 4));
                max1 = Sse2.Max(max1, Vector128.LoadUnsafe(ref r, offset + 6));
            }
            min0 = Sse2.Min(min0, min1);
            max0 = Sse2.Max(max0, max1);
            if ((len & 1) != 0)
            {
                min0 = Sse2.Min(min0, Vector128.LoadUnsafe(ref r, offset));
                max0 = Sse2.Max(max0, Vector128.LoadUnsafe(ref r, offset + 2));
            }
            return Unsafe.BitCast<Vector256<double>, Rectangle>(Vector256.Create(min0, max0));
        }
        Rectangle bounds = boxes[0];
        for (int i = 1; i < len; i++) bounds = Union(bounds, boxes[i]);
        return bounds;
    }

    /// <inheritdoc />
    public bool Equals(Rectangle other) => MinX == other.MinX && MinY == other.MinY &&
        MaxX == other.MaxX && MaxY == other.MaxY;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is Rectangle other && Equals(other);
    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(MinX, MinY, MaxX, MaxY);
    /// <summary>Compares rectangle coordinates.</summary>
    public static bool operator ==(Rectangle left, Rectangle right) => left.Equals(right);
    /// <summary>Compares rectangle coordinates.</summary>
    public static bool operator !=(Rectangle left, Rectangle right) => !left.Equals(right);
}
