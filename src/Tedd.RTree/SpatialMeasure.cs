using System.Numerics;
using System.Runtime.CompilerServices;

namespace Tedd.RTree;

// Node-selection metrics are exact for int/long coordinates. Search predicates always use
// the original coordinate type; this metric affects tree shape, never match correctness.
internal readonly struct SpatialMeasure<TCoordinate> : IComparable<SpatialMeasure<TCoordinate>>
    where TCoordinate : struct, INumber<TCoordinate>
{
    internal static readonly bool ExactInteger = typeof(TCoordinate) == typeof(int) || typeof(TCoordinate) == typeof(long);
    private static readonly bool IsInt32 = typeof(TCoordinate) == typeof(int);

    // 2^124 gives headroom for unionArea - areaA - areaB without Int128 overflow.
    private static readonly UInt128 MaxSafeInt128Area = UInt128.One << 124;

    private const sbyte KindNegativeInfinity = -1;
    private const sbyte KindNumeric = 0;
    private const sbyte KindPositiveInfinity = 1;
    private const sbyte KindBigInteger = 2;

    private readonly ulong _lo;
    private readonly ulong _hi;
    private readonly object? _bigInteger;
    private readonly sbyte _kind;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private SpatialMeasure(Int128 value)
    {
        _lo = (ulong)value;
        _hi = (ulong)(value >>> 64);
        _bigInteger = null;
        _kind = KindNumeric;
    }

    private SpatialMeasure(BigInteger value)
    {
        _lo = 0;
        _hi = 0;
        _bigInteger = value;
        _kind = KindBigInteger;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private SpatialMeasure(double value)
    {
        _lo = Unsafe.BitCast<double, ulong>(value);
        _hi = 0;
        _bigInteger = null;
        _kind = KindNumeric;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private SpatialMeasure(sbyte kind)
    {
        _lo = 0;
        _hi = 0;
        _bigInteger = null;
        _kind = kind;
    }

    private Int128 AsInt128
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => new(_hi, _lo);
    }

    private double AsDouble
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Unsafe.BitCast<ulong, double>(_lo);
    }

    internal static SpatialMeasure<TCoordinate> Zero => ExactInteger ? new(Int128.Zero) : new(0.0);
    internal static SpatialMeasure<TCoordinate> PositiveInfinity => ExactInteger ? new(KindPositiveInfinity) : new(double.PositiveInfinity);
    internal static SpatialMeasure<TCoordinate> NegativeInfinity => ExactInteger ? new(KindNegativeInfinity) : new(double.NegativeInfinity);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static SpatialMeasure<TCoordinate> Area(
        TCoordinate minX, TCoordinate maxX, TCoordinate minY, TCoordinate maxY)
    {
        if (IsInt32)
        {
            ulong x = (ulong)((long)Unsafe.As<TCoordinate, int>(ref maxX) - Unsafe.As<TCoordinate, int>(ref minX));
            ulong y = (ulong)((long)Unsafe.As<TCoordinate, int>(ref maxY) - Unsafe.As<TCoordinate, int>(ref minY));
            return new((Int128)((UInt128)x * y));
        }
        if (ExactInteger)
        {
            ulong x = IntegerExtent(minX, maxX), y = IntegerExtent(minY, maxY);
            UInt128 product = (UInt128)x * y;
            if (product <= MaxSafeInt128Area) return new((Int128)product);
            return new((BigInteger.CreateChecked(maxX) - BigInteger.CreateChecked(minX)) *
                (BigInteger.CreateChecked(maxY) - BigInteger.CreateChecked(minY)));
        }
        double area = (double.CreateSaturating(maxX) - double.CreateSaturating(minX)) *
            (double.CreateSaturating(maxY) - double.CreateSaturating(minY));
        return new(double.IsFinite(area) ? area : double.MaxValue);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static SpatialMeasure<TCoordinate> Volume(
        TCoordinate minX, TCoordinate maxX, TCoordinate minY, TCoordinate maxY,
        TCoordinate minZ, TCoordinate maxZ)
    {
        if (IsInt32)
        {
            ulong x = (ulong)((long)Unsafe.As<TCoordinate, int>(ref maxX) - Unsafe.As<TCoordinate, int>(ref minX));
            ulong y = (ulong)((long)Unsafe.As<TCoordinate, int>(ref maxY) - Unsafe.As<TCoordinate, int>(ref minY));
            ulong z = (ulong)((long)Unsafe.As<TCoordinate, int>(ref maxZ) - Unsafe.As<TCoordinate, int>(ref minZ));
            // Max product is (2^32 - 1)^3 < 2^96, always fits in Int128 with headroom.
            return new((Int128)((UInt128)x * y * z));
        }
        if (ExactInteger)
        {
            ulong x = IntegerExtent(minX, maxX), y = IntegerExtent(minY, maxY), z = IntegerExtent(minZ, maxZ);
            // Three 41-bit extents have an exact product below 2^123 < MaxSafeInt128Area.
            if ((x | y | z) <= 0x1FF_FFFF_FFFFUL)
                return new((Int128)((UInt128)x * y * z));
            return new((BigInteger.CreateChecked(maxX) - BigInteger.CreateChecked(minX)) *
                (BigInteger.CreateChecked(maxY) - BigInteger.CreateChecked(minY)) *
                (BigInteger.CreateChecked(maxZ) - BigInteger.CreateChecked(minZ)));
        }
        double volume = (double.CreateSaturating(maxX) - double.CreateSaturating(minX)) *
            (double.CreateSaturating(maxY) - double.CreateSaturating(minY)) *
            (double.CreateSaturating(maxZ) - double.CreateSaturating(minZ));
        return new(double.IsFinite(volume) ? volume : double.MaxValue);
    }

    private static ulong IntegerExtent(TCoordinate min, TCoordinate max) =>
        (ulong)((Int128)long.CreateChecked(max) - long.CreateChecked(min));

    internal static BigInteger IntegerCenter(TCoordinate min, TCoordinate max) =>
        BigInteger.CreateChecked(min) + BigInteger.CreateChecked(max);

    internal static double FloatingCenter(TCoordinate min, TCoordinate max) =>
        double.CreateSaturating(min) * 0.5 + double.CreateSaturating(max) * 0.5;

    internal BigInteger ToBigInteger() => _kind == KindBigInteger ? (BigInteger)_bigInteger! : (BigInteger)AsInt128;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int CompareBigInteger(in SpatialMeasure<TCoordinate> left, in SpatialMeasure<TCoordinate> right)
    {
        BigInteger a = left._kind == KindBigInteger ? (BigInteger)left._bigInteger! : (BigInteger)left.AsInt128;
        BigInteger b = right._kind == KindBigInteger ? (BigInteger)right._bigInteger! : (BigInteger)right.AsInt128;
        return a.CompareTo(b);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int CompareTo(SpatialMeasure<TCoordinate> other)
    {
        if (!ExactInteger) return AsDouble.CompareTo(other.AsDouble);
        if ((_kind | other._kind) != 0)
        {
            if (_kind is KindNegativeInfinity or KindPositiveInfinity ||
                other._kind is KindNegativeInfinity or KindPositiveInfinity)
            {
                sbyte li = _kind is KindNegativeInfinity or KindPositiveInfinity ? _kind : (sbyte)0;
                sbyte ri = other._kind is KindNegativeInfinity or KindPositiveInfinity ? other._kind : (sbyte)0;
                return li.CompareTo(ri);
            }
            return CompareBigInteger(this, other);
        }
        return AsInt128.CompareTo(other.AsInt128);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static SpatialMeasure<TCoordinate> Abs(SpatialMeasure<TCoordinate> value)
    {
        if (!ExactInteger) return new(Math.Abs(value.AsDouble));
        if (value._kind == KindBigInteger) return new(BigInteger.Abs((BigInteger)value._bigInteger!));
        return new(Int128.Abs(value.AsInt128));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static SpatialMeasure<TCoordinate> SubtractBigInteger(in SpatialMeasure<TCoordinate> left, in SpatialMeasure<TCoordinate> right)
    {
        BigInteger a = left._kind == KindBigInteger ? (BigInteger)left._bigInteger! : (BigInteger)left.AsInt128;
        BigInteger b = right._kind == KindBigInteger ? (BigInteger)right._bigInteger! : (BigInteger)right.AsInt128;
        return new(a - b);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static SpatialMeasure<TCoordinate> operator -(SpatialMeasure<TCoordinate> left, SpatialMeasure<TCoordinate> right)
    {
        if (!ExactInteger) return new(left.AsDouble - right.AsDouble);
        if ((left._kind | right._kind) != 0) return SubtractBigInteger(left, right);
        return new(left.AsInt128 - right.AsInt128);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator <(SpatialMeasure<TCoordinate> left, SpatialMeasure<TCoordinate> right) =>
        !ExactInteger ? left.AsDouble < right.AsDouble : left.CompareTo(right) < 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator >(SpatialMeasure<TCoordinate> left, SpatialMeasure<TCoordinate> right) =>
        !ExactInteger ? left.AsDouble > right.AsDouble : left.CompareTo(right) > 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(SpatialMeasure<TCoordinate> left, SpatialMeasure<TCoordinate> right) =>
        !ExactInteger ? left.AsDouble == right.AsDouble : left.CompareTo(right) == 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(SpatialMeasure<TCoordinate> left, SpatialMeasure<TCoordinate> right) =>
        !ExactInteger ? left.AsDouble != right.AsDouble : left.CompareTo(right) != 0;

    public override bool Equals(object? obj) => obj is SpatialMeasure<TCoordinate> other && this == other;
    public override int GetHashCode() => ExactInteger
        ? (_kind == KindBigInteger ? _bigInteger!.GetHashCode() : AsInt128.GetHashCode())
        : AsDouble.GetHashCode();
}
