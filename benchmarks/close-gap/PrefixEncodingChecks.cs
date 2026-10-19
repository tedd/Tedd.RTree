using System.Runtime.Intrinsics;
using Tedd.RTree;

uint seed=0x20314567;
uint Next() { seed^=seed<<13;seed^=seed>>17;seed^=seed<<5;return seed; }
int checkedPairs=0;
foreach(uint lowX in new uint[]{0,1,1023,2046,2047})
foreach(uint lowY in new uint[]{0,1,1023,2046,2047})
for(uint x=0;x<32;x++)
for(uint y=0;y<32;y++)
{
    uint expected=HilbertOrder.Encode((x<<11)|lowX,(y<<11)|lowY)>>22;
    if(SmallHilbertPrefix.Encode(x,y)!=expected)throw new Exception("Scalar cell prefix differs.");
    checkedPairs++;
}
for(int i=0;i<1_000_000;i++)
{
    uint x=Next()&65535,y=Next()&65535;
    if(SmallHilbertPrefix.Encode(x>>11,y>>11)!=(HilbertOrder.Encode(x,y)>>22))
        throw new Exception("Random scalar prefix differs.");
    checkedPairs++;
}
Span<uint> vx=stackalloc uint[8], vy=stackalloc uint[8];
for(int cell=0;cell<1024;cell+=8)
{
    for(int j=0;j<8;j++){vx[j]=(uint)(cell+j)&31;vy[j]=(uint)(cell+j)>>5;}
    var result=SmallHilbertPrefix.Encode(Vector256.LoadUnsafe(ref vx[0]),Vector256.LoadUnsafe(ref vy[0]));
    for(int j=0;j<8;j++)
        if(result.GetElement(j)!=(HilbertOrder.Encode(vx[j]<<11,vy[j]<<11)>>22))
            throw new Exception("SIMD prefix differs.");
}
int fillCases=0;
foreach(int n in new[]{0,1,3,4,7,8,9,15,16,17,1000,2047})
foreach(int kind in Enumerable.Range(0,6))
{
    var source=new SpatialEntry<int>[n];
    for(int i=0;i<n;i++)
    {
        double x=(int)Next()/1000.0,y=(int)Next()/1000.0;
        source[i]=new(kind switch {
            0=>new Rectangle(x,y,x+3,y+5),
            1=>new Rectangle(4,y,4,y+1),
            2=>new Rectangle(0,0,0,0),
            3=>new Rectangle(i*double.Epsilon,0,(i+1)*double.Epsilon,double.Epsilon),
            4=>new Rectangle(-1e308,-1e308,1e308,1e308),
            _=>new Rectangle(x*1e-200,y*1e-200,(x+3)*1e-200,(y+5)*1e-200)
        },i);
    }
    double minX=n==0?0:source.Min(x=>x.Bounds.MinX)*.5;
    double minY=n==0?0:source.Min(x=>x.Bounds.MinY)*.5;
    double width=(n==0?0:source.Max(x=>x.Bounds.MaxX)*.5)-minX;
    double height=(n==0?0:source.Max(x=>x.Bounds.MaxY)*.5)-minY;
    var old=new uint[n];var prefix=new uint[n];var orderA=new int[n];var orderB=new int[n];
    PackedKeyEncoding.Fill<int>(source,old,orderA,minX,minY,width,height,width>0?65535/width:0,height>0?65535/height:0);
    SmallKeyEncoding.Fill<int>(source,prefix,orderB,minX,minY,width,height,width>0?65535/width:0,height>0?65535/height:0);
    if(!old.Select(x=>x>>22).SequenceEqual(prefix.Select(x=>x>>22))||!orderA.SequenceEqual(orderB))
        throw new Exception("Quantized key prefix differs.");
    SmallBucketOrder.Sort(old,orderA);SmallBucketOrder.Sort(prefix,orderB);
    if(!orderA.SequenceEqual(orderB))throw new Exception("Stable entry order differs.");
    fillCases++;
}
Console.WriteLine($"Prefix scalar oracle {checkedPairs}, all1024 SIMD cells, {fillCases} quantization/tail/extent/order cases pass.");
