using System.Runtime.Intrinsics;

namespace Tedd.RTree;

// The sort consumes only the top ten Hilbert bits. Before interleaving, the
// full transform uses only bitwise operations/right shifts: those output bits
// depend only on the top five coordinate bits. Lower-bit prefix stages vanish.
internal static class SmallHilbertPrefix
{
    internal static uint Encode(uint x, uint y)
    {
        uint a=x^y, b=31u^a, c=31u^(x|y), d=x&(y^31u);
        uint A=a|(b>>1), B=(a>>1)^a;
        uint C=((c>>1)^(b&(d>>1)))^c, D=((a&(c>>1))^(d>>1))^d;
        a=A;b=B;c=C;d=D;
        A=(a&(a>>2))^(b&(b>>2)); B=(a&(b>>2))^(b&((a^b)>>2));
        C^=(a&(c>>2))^(b&(d>>2)); D^=(b&(c>>2))^((a^b)&(d>>2));
        a=A;b=B;c=C;d=D;
        C^=(a&(c>>4))^(b&(d>>4)); D^=(b&(c>>4))^((a^b)&(d>>4));
        a=C^(C>>1);b=D^(D>>1);
        uint i0=x^y, i1=b|(31u^(i0|a));
        return (Spread(i1)<<1)|Spread(i0);
    }

    internal static Vector256<uint> Encode(Vector256<uint> x, Vector256<uint> y)
    {
        var mask=Vector256.Create(31u);
        Vector256<uint> a=x^y, b=mask^a, c=mask^(x|y), d=x&(y^mask);
        Vector256<uint> A=a|(b>>1), B=(a>>1)^a;
        Vector256<uint> C=((c>>1)^(b&(d>>1)))^c, D=((a&(c>>1))^(d>>1))^d;
        a=A;b=B;c=C;d=D;
        A=(a&(a>>2))^(b&(b>>2)); B=(a&(b>>2))^(b&((a^b)>>2));
        C^=(a&(c>>2))^(b&(d>>2)); D^=(b&(c>>2))^((a^b)&(d>>2));
        a=A;b=B;c=C;d=D;
        C^=(a&(c>>4))^(b&(d>>4)); D^=(b&(c>>4))^((a^b)&(d>>4));
        a=C^(C>>1);b=D^(D>>1);
        Vector256<uint> i0=x^y, i1=b|(mask^(i0|a));
        return (Spread(i1)<<1)|Spread(i0);
    }

    private static uint Spread(uint x)
    {
        x=(x|(x<<4))&0x0F0F0F0Fu;
        x=(x|(x<<2))&0x33333333u;
        return (x|(x<<1))&0x55555555u;
    }

    private static Vector256<uint> Spread(Vector256<uint> x)
    {
        x=(x|(x<<4))&Vector256.Create(0x0F0F0F0Fu);
        x=(x|(x<<2))&Vector256.Create(0x33333333u);
        return (x|(x<<1))&Vector256.Create(0x55555555u);
    }
}
