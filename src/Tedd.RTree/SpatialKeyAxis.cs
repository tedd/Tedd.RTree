using System.Numerics;
using System.Runtime.CompilerServices;

namespace Tedd.RTree;

// Quantization controls packing only. All stored bounds and predicates remain TCoordinate.
internal readonly struct SpatialKeyAxis<TCoordinate> where TCoordinate : struct, INumber<TCoordinate>
{
    private static readonly bool IsInt32 = typeof(TCoordinate) == typeof(int);
    private static readonly bool IsSingle = typeof(TCoordinate) == typeof(float);
    private static readonly bool IsDouble = typeof(TCoordinate) == typeof(double);

    private readonly Int128 _integerOrigin;
    private readonly long _longOrigin;
    private readonly double _minimum, _width, _scale, _maximumKeyDouble;
    private readonly uint _maximumKey;
    private readonly bool _valid, _finiteScale;

    internal SpatialKeyAxis(TCoordinate min, TCoordinate max, uint maximumKey)
    {
        _maximumKey = maximumKey;
        _maximumKeyDouble = maximumKey;
        if (IsInt32)
        {
            long low = Unsafe.As<TCoordinate, int>(ref min);
            long high = Unsafe.As<TCoordinate, int>(ref max);
            _longOrigin = low * 2;
            _integerOrigin = 0;
            _minimum = 0;
            _width = (double)((high - low) * 2);
        }
        else if (SpatialMeasure<TCoordinate>.ExactInteger)
        {
            // Int128 accommodates doubled long endpoints and their full signed-range difference.
            Int128 low = Int128.CreateChecked(min), high = Int128.CreateChecked(max);
            _integerOrigin = low * 2;
            _longOrigin = 0;
            _minimum = 0;
            _width = double.CreateChecked((high - low) * 2);
        }
        else
        {
            _integerOrigin = 0;
            _longOrigin = 0;
            double dMin = IsDouble ? Unsafe.As<TCoordinate, double>(ref min)
                : IsSingle ? Unsafe.As<TCoordinate, float>(ref min)
                : double.CreateSaturating(min);
            double dMax = IsDouble ? Unsafe.As<TCoordinate, double>(ref max)
                : IsSingle ? Unsafe.As<TCoordinate, float>(ref max)
                : double.CreateSaturating(max);
            _minimum = dMin * 0.5;
            _width = dMax * 0.5 - _minimum;
        }
        _valid = _width > 0 && double.IsFinite(_width);
        _scale = _valid ? maximumKey / _width : 0;
        _finiteScale = _valid && double.IsFinite(_scale);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal uint Center(TCoordinate min, TCoordinate max)
    {
        if (!_valid) return 0;
        double offset;
        if (IsInt32)
        {
            offset = (double)((long)Unsafe.As<TCoordinate, int>(ref min) + Unsafe.As<TCoordinate, int>(ref max) - _longOrigin);
        }
        else if (SpatialMeasure<TCoordinate>.ExactInteger)
        {
            offset = double.CreateChecked(Int128.CreateChecked(min) + Int128.CreateChecked(max) - _integerOrigin);
        }
        else if (IsDouble)
        {
            offset = Unsafe.As<TCoordinate, double>(ref min) * 0.25 + Unsafe.As<TCoordinate, double>(ref max) * 0.25 - _minimum;
        }
        else if (IsSingle)
        {
            offset = Unsafe.As<TCoordinate, float>(ref min) * 0.25 + Unsafe.As<TCoordinate, float>(ref max) * 0.25 - _minimum;
        }
        else
        {
            offset = double.CreateSaturating(min) * 0.25 + double.CreateSaturating(max) * 0.25 - _minimum;
        }

        double key = _finiteScale ? offset * _scale : offset / _width * _maximumKeyDouble;
        if (key <= 0) return 0;
        if (key >= _maximumKeyDouble) return _maximumKey;
        return double.IsNaN(key) ? 0 : (uint)key;
    }
}
