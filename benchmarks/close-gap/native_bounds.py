"""Finite-coordinate native vector unions, distinct from the rejected general Min/Max reduction."""
import sys
sys.dont_write_bytecode=True
import csv,ctypes,json,random,shutil
import study as r

HELPER='''    // Every input is a validated finite rectangle. These private unions need
    // numerical extrema; the sign selected for equal zeros is unobservable.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<double> FoldBounds(Rectangle box) =>
        Avx.Xor(Vector256.Create(box.MinX, box.MinY, box.MaxX, box.MaxY),
            Vector256.Create(0L, 0L, long.MinValue, long.MinValue).AsDouble());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Rectangle UnfoldBounds(Vector256<double> folded)
    {
        var box = Avx.Xor(folded, Vector256.Create(0L, 0L, long.MinValue, long.MinValue).AsDouble());
        return new Rectangle(box.GetElement(0), box.GetElement(1), box.GetElement(2), box.GetElement(3));
    }

'''

def build():
    name='short-native-bounds';source=r.ROOT/f'source-{name}';shutil.copytree(r.ROOT/'source-shortreg',source)
    text=(source/'PackedRTree.cs').read_text()
    old='''        Rectangle extent = source[0].Bounds;
        bool single = IsExactlyInt32(extent);
        for (int i = 1; i < source.Length; i++)
        {
            Rectangle box = source[i].Bounds;
            extent = Rectangle.Union(extent, box);
            if (single) single = IsExactlyInt32(box);
        }'''
    new='''        Rectangle firstBox = source[0].Bounds;
        var extentVector = FoldBounds(firstBox);
        bool single = IsExactlyInt32(firstBox);
        for (int i = 1; i < source.Length; i++)
        {
            Rectangle box = source[i].Bounds;
            extentVector = Avx.Min(extentVector, FoldBounds(box));
            if (single) single = IsExactlyInt32(box);
        }
        Rectangle extent = UnfoldBounds(extentVector);'''
    assert text.count(old)==1;text=text.replace(old,new,1)
    old='            Rectangle aggregate = source[order[first]].Bounds;'
    assert text.count(old)==1;text=text.replace(old,'            var aggregate = FoldBounds(source[order[first]].Bounds);',1)
    old='                if (lane != 0) aggregate = Rectangle.Union(aggregate, entry.Bounds);'
    assert text.count(old)==1;text=text.replace(old,'                if (lane != 0) aggregate = Avx.Min(aggregate, FoldBounds(entry.Bounds));',1)
    old='                Rectangle aggregate = extents[first];'
    assert text.count(old)==1;text=text.replace(old,'                var aggregate = FoldBounds(extents[first]);',1)
    old='                    if (lane != 0) aggregate = Rectangle.Union(aggregate, extents[first + lane]);'
    assert text.count(old)==1;text=text.replace(old,'                    if (lane != 0) aggregate = Avx.Min(aggregate, FoldBounds(extents[first + lane]));',1)
    assert text.count('extents[node] = aggregate;')==2;text=text.replace('extents[node] = aggregate;','extents[node] = UnfoldBounds(aggregate);')
    marker='    [MethodImpl(MethodImplOptions.AggressiveInlining)]\n    private void Store('
    assert text.count(marker)==1;text=text.replace(marker,HELPER+marker,1)
    (source/'PackedRTree.cs').write_text(text,encoding='utf8');(r.REPORT/'ShortNativeBoundsPackedRTree.cs').write_text(text,encoding='utf8')
    r.run([r.DOTNET,'build',source/'Tedd.RTree.csproj','-c','Release','--artifacts-path',r.ROOT/f'artifacts-lib-{name}',
        '-o',r.ROOT/f'library-{name}','-p:UseSharedCompilation=false'],f'build-{name}.txt')
    r.check_library(name)
    out=r.ROOT/'short-precision-native-bounds';shutil.copytree(r.ROOT/'short-precision-checks',out)
    shutil.copyfile(r.ROOT/f'library-{name}/Tedd.RTree.dll',out/'Tedd.RTree.dll')
    for hw in ('1','0'):
        r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'ShortPrecisionChecks.dll'],f'native-bounds-precision-hw{hw}.txt',dict(r.ENV,DOTNET_EnableHWIntrinsic=hw))
    out=r.ROOT/'native-bounds-caller';shutil.copytree(r.ROOT/'caller-tiering-unchanged',out)
    shutil.copyfile(r.ROOT/f'library-{name}/Tedd.RTree.dll',out/'Tedd.RTree.dll')
    for hw in ('1','0'):
        for n in (1000,10000,100000):
            for d in ('uniform','clustered'):
                log=f'native-bounds-validation/{n}-{d}-hw{hw}.txt'
                r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',r.ROOT/f'retained/fixture-{n}-{d}.txt','packed','validate'],
                    log,dict(r.ENV,DOTNET_EnableHWIntrinsic=hw))
                assert 'validated=64' in (r.REPORT/log).read_text() and 'validated-groups=4' in (r.REPORT/log).read_text()
    r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',r.ROOT/'retained/fixture-1000-uniform.txt','packed','warm'],
        'jit-native-bounds-constructor.txt',dict(r.ENV,DOTNET_TieredCompilation='1',DOTNET_TieredPGO='1',DOTNET_EnableHWIntrinsic='1',
            DOTNET_JitDisasm='*PackedRTree*:.ctor *FoldBounds* *UnfoldBounds*',DOTNET_JitDisasmAssemblies='Tedd.RTree'))
    r.save('native-bounds-build.json',dict(source={p.name:r.sha(p) for p in source.iterdir() if p.suffix in ('.cs','.csproj')},library=r.sha(out/'Tedd.RTree.dll'),caller=r.sha(out/'Bench.dll')))
    print('Native finite-bound reductions built; full and precision/fallback/concurrency checks pass.',flush=True)

def measure():
    phase='native-bounds-screen';dest=r.REPORT/phase;dest.mkdir(exist_ok=False)
    modes=['control','shortreg','native','rust'];jobs=[(b,1000,d,m) for b in range(3) for d in ('uniform','clustered') for m in modes]
    random.Random(191098).shuffle(jobs);native=r.ROOT/'retained/native/target/release/packed-worker.exe'
    paths={'control':r.ROOT/'single-caller-control','shortreg':r.ROOT/'register-caller-shortreg','native':r.ROOT/'native-bounds-caller'}
    r.save(f'{phase}/protocol.json',dict(jobs=jobs,seed=191098,driver=r.sha(__file__),build=json.loads((r.REPORT/'native-bounds-build.json').read_text()),
        binaries={m:dict(caller=r.sha(p/'Bench.dll'),library=r.sha(p/'Tedd.RTree.dll')) for m,p in paths.items()},native=r.sha(native),
        runtime='10.0.13',tiering=True,pgo=True,affinity=4,observer='none',warmup_seconds=3,
        calibration_us=dict(managed_build=1000000,managed_queries=100000,native_all=100000),purpose='finite-union source screen; no complete-matrix claim'))
    shutil.copyfile(__file__,dest/'driver.py.txt');samples=[]
    env=dict(r.ENV,DOTNET_TieredCompilation='1',DOTNET_TieredPGO='1',DOTNET_EnableHWIntrinsic='1')
    for i,(b,n,d,m) in enumerate(jobs):
        fixture=r.ROOT/f'retained/fixture-{n}-{d}.txt'
        cmd=[native,fixture,'static'] if m=='rust' else [r.DOTNET,'exec','--fx-version','10.0.13',paths[m]/'Bench.dll',fixture,'packed','warm']
        out=r.run(cmd,f'{phase}/{i:03d}.txt',env);log=(dest/f'{i:03d}.txt').read_text();assert 'validated=64' in log
        if m!='rust':assert 'validated-groups=4' in log
        for op,us,reps,alloc in csv.reader(out.splitlines()):
            samples.append(dict(block=b,size=n,distribution=d,mode=m,operation=op,us=float(us),repetitions=int(reps),allocated=None if alloc=='NA' else float(alloc)))
        r.save(f'{phase}/samples.json',samples);print(f'{phase} {i+1}/{len(jobs)} {m} {d}',flush=True)
    import statistics
    rows=[]
    for d in ('uniform','clustered'):
        for m in modes:
            for op in ('build','queries'):
                values=[sum(s['us'] for s in samples if s['block']==b and s['distribution']==d and s['mode']==m and
                    (s['operation'].startswith('query') if op=='queries' else s['operation']==op)) for b in range(3)]
                rows.append(dict(size=1000,distribution=d,mode=m,operation=op,median_us=statistics.median(values),min_us=min(values),max_us=max(values),count=3))
    r.save(f'{phase}/summary.json',rows)

def main():
    k=ctypes.WinDLL('kernel32',use_last_error=True);k.CreateMutexW.restype=ctypes.c_void_p
    k.WaitForSingleObject.argtypes=[ctypes.c_void_p,ctypes.c_uint];k.ReleaseMutex.argtypes=[ctypes.c_void_p];k.CloseHandle.argtypes=[ctypes.c_void_p]
    k.GetCurrentProcess.restype=ctypes.c_void_p;k.SetProcessAffinityMask.argtypes=[ctypes.c_void_p,ctypes.c_size_t]
    m=k.CreateMutexW(None,False,'Global\\Tedd.RTree.PerformanceHost')
    if k.WaitForSingleObject(m,1000) not in (0,0x80):raise RuntimeError('Performance host busy')
    try:
        if not k.SetProcessAffinityMask(k.GetCurrentProcess(),4):raise ctypes.WinError(ctypes.get_last_error())
        if sys.argv[1]=='build':build()
        elif sys.argv[1]=='measure':measure()
        else:raise ValueError(sys.argv[1])
    finally:k.ReleaseMutex(m);k.CloseHandle(m)

if __name__=='__main__':main()
