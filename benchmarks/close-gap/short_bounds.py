"""Exact signed-short coordinate specialization; arbitrary double queries remain exact."""
import sys
sys.dont_write_bytecode=True
import csv,ctypes,json,random,shutil
import study as r

def build():
    name='blocked-short';source=r.ROOT/f'source-{name}';shutil.copytree(r.ROOT/'source-blocked-single',source)
    text=(source/'PackedRTree.cs').read_text().replace('_singleBounds','_shortBounds').replace('float[]?','short[]?')
    text=text.replace('!Avx.IsSupported','!Avx2.IsSupported',1)
    text=text.replace('IsExactlySingle','IsExactlyInt32')
    text=text.replace('        _extent = extent;','''        single &= extent.MinX >= short.MinValue && extent.MinY >= short.MinValue &&
            extent.MaxX <= short.MaxValue && extent.MaxY <= short.MaxValue;
        _extent = extent;''',1)
    text=text.replace('new float[total * 64]','new short[total * 64]',1)
    old='''            singles[p] = (float)b.MinX; singles[p + 16] = (float)b.MinY;
            singles[p + 32] = (float)b.MaxX; singles[p + 48] = (float)b.MaxY;'''
    new='''            Rectangle box = b;
            var integers = Avx.ConvertToVector128Int32WithTruncation(Vector256.LoadUnsafe(ref Unsafe.As<Rectangle, double>(ref box)));
            var narrow = Sse2.PackSignedSaturate(integers, integers);
            singles[p] = narrow.GetElement(0); singles[p + 16] = narrow.GetElement(1);
            singles[p + 32] = narrow.GetElement(2); singles[p + 48] = narrow.GetElement(3);'''
    assert text.count(old)==1;text=text.replace(old,new,1)
    text=text.replace('Avx.ConvertToVector128Single(original)','Avx.ConvertToVector128Int32WithTruncation(original)',1)
    start=text.index('    [MethodImpl(MethodImplOptions.AggressiveInlining)]\n    private static float FloorSingle(')
    end=text.index('    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]\n    private int FindSingleMatches(',start)
    helpers='''    // Called only after the exact double extent intersects the query.
    // Thus query minima cannot exceed short.MaxValue, or maxima be below short.MinValue.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static short CeilingShort(double value) =>
        value <= short.MinValue ? short.MinValue : (short)(int)Math.Ceiling(value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static short FloorShort(double value) =>
        value >= short.MaxValue ? short.MaxValue : (short)(int)Math.Floor(value);

'''
    text=text[:start]+helpers+text[end:]
    text=text.replace('FindSingleMatches','FindShortMatches')
    begin=text.index('    private int FindShortMatches(');end=text.index('    /// <inheritdoc/>\n    public List<T> Search',begin)
    method=text[begin:end].replace('ref float data','ref short data').replace('float minX = CeilingSingle','short minX = CeilingShort')
    method=method.replace('minY = CeilingSingle','minY = CeilingShort').replace('float maxX = FloorSingle','short maxX = FloorShort').replace('maxY = FloorSingle','maxY = FloorShort')
    old='''            uint mask = 0;
            for (int lane = 0; lane < node.ChildCount; lane += 8)
            {
                var a = Avx.CompareLessThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane)), qMaxX);
                var b = Avx.CompareLessThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane + 16)), qMaxY);
                var c = Avx.CompareGreaterThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane + 32)), qMinX);
                var d = Avx.CompareGreaterThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane + 48)), qMinY);
                mask |= (uint)Avx.MoveMask((a & b) & (c & d)) << lane;
            }
            mask &= (1u << node.ChildCount) - 1;'''
    new='''            var misses = Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref data, (nuint)baseIndex), qMaxX);
            misses |= Avx2.CompareGreaterThan(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + 16)), qMaxY);
            misses |= Avx2.CompareGreaterThan(qMinX, Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + 32)));
            misses |= Avx2.CompareGreaterThan(qMinY, Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + 48)));
            // Comparison words are only 0 or -1; signed saturation preserves
            // each sign and packs the sixteen lane flags in their original order.
            var packed = Sse2.PackSignedSaturate(misses.GetLower(), misses.GetUpper());
            uint mask = ~(uint)Sse2.MoveMask(packed) & ((1u << node.ChildCount) - 1);'''
    assert method.count(old)==1;method=method.replace(old,new,1)
    text=text[:begin]+method+text[end:]
    text=text.replace('// Stored endpoints are exact floats. Inward-rounded query thresholds','// Stored endpoints are exact integers. Inward-rounded query thresholds')
    (source/'PackedRTree.cs').write_text(text,encoding='utf8');(r.REPORT/'BlockedShortPackedRTree.cs').write_text(text,encoding='utf8')
    r.run([r.DOTNET,'build',source/'Tedd.RTree.csproj','-c','Release','--artifacts-path',r.ROOT/f'artifacts-lib-{name}',
        '-o',r.ROOT/f'library-{name}','-p:UseSharedCompilation=false'],f'build-{name}.txt')
    r.check_library(name)
    project=r.ROOT/'ShortPrecisionChecks.csproj';out=r.ROOT/'short-precision-checks'
    r.project(project,[r.REPO/'benchmarks/close-gap/ShortPrecisionChecks.cs'],
        f'<Reference Include="Tedd.RTree"><HintPath>{r.ROOT}/library-{name}/Tedd.RTree.dll</HintPath></Reference>','ShortPrecisionChecks')
    r.run([r.DOTNET,'build',project,'-c','Release','--artifacts-path',r.ROOT/'artifacts-short-precision-checks','-o',out,
        '-p:UseSharedCompilation=false'],'short-precision-build.txt')
    for hw in ('1','0'):
        r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'ShortPrecisionChecks.dll'],f'short-precision-hw{hw}.txt',dict(r.ENV,DOTNET_EnableHWIntrinsic=hw))
    out=r.ROOT/'short-caller';shutil.copytree(r.ROOT/'caller-tiering-unchanged',out)
    shutil.copyfile(r.ROOT/f'library-{name}/Tedd.RTree.dll',out/'Tedd.RTree.dll')
    for hw in ('1','0'):
        for n in (1000,10000,100000):
            for d in ('uniform','clustered'):
                log=f'short-validation/{n}-{d}-hw{hw}.txt'
                r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',r.ROOT/f'retained/fixture-{n}-{d}.txt','packed','validate'],
                    log,dict(r.ENV,DOTNET_EnableHWIntrinsic=hw))
                assert 'validated=64' in (r.REPORT/log).read_text() and 'validated-groups=4' in (r.REPORT/log).read_text()
    r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',r.ROOT/'retained/fixture-1000-uniform.txt','packed','warm'],
        'jit-short-bounds.txt',dict(r.ENV,DOTNET_TieredCompilation='1',DOTNET_TieredPGO='1',DOTNET_EnableHWIntrinsic='1',
            DOTNET_JitDisasm='*FindShortMatches* *CeilingShort* *FloorShort* *SearchCore*',DOTNET_JitDisasmAssemblies='Tedd.RTree'))
    r.save('short-build.json',dict(source={p.name:r.sha(p) for p in source.iterdir() if p.suffix in ('.cs','.csproj')},library=r.sha(out/'Tedd.RTree.dll'),caller=r.sha(out/'Bench.dll')))
    print('Exact-short source built; full and focused hardware/fallback checks pass.',flush=True)

def measure():
    phase='short-screen';dest=r.REPORT/phase;dest.mkdir(exist_ok=False)
    modes=['original','control','short','rust'];jobs=[(b,1000,d,m) for b in range(3) for d in ('uniform','clustered') for m in modes]
    random.Random(191096).shuffle(jobs);native=r.ROOT/'retained/native/target/release/packed-worker.exe'
    paths={'original':r.ROOT/'single-caller-original','control':r.ROOT/'single-caller-control','short':r.ROOT/'short-caller'}
    r.save(f'{phase}/protocol.json',dict(jobs=jobs,seed=191096,driver=r.sha(__file__),build=json.loads((r.REPORT/'short-build.json').read_text()),
        binaries={m:dict(caller=r.sha(p/'Bench.dll'),library=r.sha(p/'Tedd.RTree.dll')) for m,p in paths.items()},native=r.sha(native),
        runtime='10.0.13',tiering=True,pgo=True,affinity=4,observer='none',warmup_seconds=3,
        calibration_us=dict(managed_build=1000000,managed_queries=100000,native_all=100000),purpose='small-fixture screen; full matrix still required'))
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

def constructor_code():
    r.run([r.DOTNET,'exec','--fx-version','10.0.13',r.ROOT/'short-caller/Bench.dll',r.ROOT/'retained/fixture-1000-uniform.txt','packed','warm'],
        'jit-short-constructor.txt',dict(r.ENV,DOTNET_TieredCompilation='1',DOTNET_TieredPGO='1',DOTNET_EnableHWIntrinsic='1',
            DOTNET_JitDisasm='*PackedRTree*:.ctor *Store* *IsExactlyInt32*',DOTNET_JitDisasmAssemblies='Tedd.RTree'))
    print('Exact-short constructor diagnostic retained.',flush=True)

def main():
    k=ctypes.WinDLL('kernel32',use_last_error=True);k.CreateMutexW.restype=ctypes.c_void_p
    k.WaitForSingleObject.argtypes=[ctypes.c_void_p,ctypes.c_uint];k.ReleaseMutex.argtypes=[ctypes.c_void_p];k.CloseHandle.argtypes=[ctypes.c_void_p]
    k.GetCurrentProcess.restype=ctypes.c_void_p;k.SetProcessAffinityMask.argtypes=[ctypes.c_void_p,ctypes.c_size_t]
    m=k.CreateMutexW(None,False,'Global\\Tedd.RTree.PerformanceHost')
    if k.WaitForSingleObject(m,1000) not in (0,0x80):raise RuntimeError('Performance host busy')
    try:
        if not k.SetProcessAffinityMask(k.GetCurrentProcess(),4):raise ctypes.WinError(ctypes.get_last_error())
        if sys.argv[1]=='build':build()
        elif sys.argv[1]=='code':constructor_code()
        elif sys.argv[1]=='measure':measure()
        else:raise ValueError(sys.argv[1])
    finally:k.ReleaseMutex(m);k.CloseHandle(m)

if __name__=='__main__':main()
