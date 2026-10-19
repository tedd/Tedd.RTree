"""Lossless float-coordinate storage when every input endpoint is exactly representable."""
import sys
sys.dont_write_bytecode=True
import csv,ctypes,json,random,shutil
import study as r

HELPERS='''    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsExactlySingle(Rectangle box)
    {
        var original = Vector256.LoadUnsafe(ref Unsafe.As<Rectangle, double>(ref box));
        var restored = Avx.ConvertToVector256Double(Avx.ConvertToVector128Single(original));
        return Avx.MoveMask(Avx.CompareEqual(original, restored)) == 15;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float FloorSingle(double value)
    {
        float rounded = (float)value;
        return (double)rounded > value ? MathF.BitDecrement(rounded) : rounded;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float CeilingSingle(double value)
    {
        float rounded = (float)value;
        return (double)rounded < value ? MathF.BitIncrement(rounded) : rounded;
    }

'''

def build():
    name='blocked-single';source=r.ROOT/f'source-{name}';shutil.copytree(r.ROOT/'source-confirm-proposal',source)
    text=(source/'PackedRTree.cs').read_text()
    text=text.replace('    private readonly double[] _bounds = [];','    private readonly double[] _bounds = [];\n    private readonly float[]? _singleBounds;',1)
    old='''        Rectangle extent = source[0].Bounds;
        for (int i = 1; i < source.Length; i++) extent = Rectangle.Union(extent, source[i].Bounds);'''
    new='''        Rectangle extent = source[0].Bounds;
        bool single = IsExactlySingle(extent);
        for (int i = 1; i < source.Length; i++)
        {
            Rectangle box = source[i].Bounds;
            extent = Rectangle.Union(extent, box);
            if (single) single = IsExactlySingle(box);
        }'''
    assert text.count(old)==1;text=text.replace(old,new,1)
    text=text.replace('        _bounds = new double[total * 64];','        if (single) _singleBounds = new float[total * 64];\n        else _bounds = new double[total * 64];',1)
    old='''        _bounds[p] = b.MinX; _bounds[p + 16] = b.MinY;
        _bounds[p + 32] = b.MaxX; _bounds[p + 48] = b.MaxY;'''
    new='''        if (_singleBounds is { } singles)
        {
            singles[p] = (float)b.MinX; singles[p + 16] = (float)b.MinY;
            singles[p + 32] = (float)b.MaxX; singles[p + 48] = (float)b.MaxY;
        }
        else
        {
            _bounds[p] = b.MinX; _bounds[p + 16] = b.MinY;
            _bounds[p + 32] = b.MaxX; _bounds[p + 48] = b.MaxY;
        }'''
    assert text.count(old)==1;text=text.replace(old,new,1)
    text=text.replace('        int length = FindMatches(query, matches, out int found);',
        '''        int found;
        int length = _singleBounds is not null
            ? FindSingleMatches(query, matches, out found)
            : FindMatches(query, matches, out found);''',1)
    begin=text.index('    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]\n    private int FindMatches(')
    end=text.index('    /// <inheritdoc/>\n    public List<T> Search',begin)
    method=text[begin:end].replace('FindMatches(','FindSingleMatches(',1)
    method=method.replace('ref double data = ref MemoryMarshal.GetArrayDataReference(_bounds);','ref float data = ref MemoryMarshal.GetArrayDataReference(_singleBounds!);',1)
    old='''        var qMinX = Vector256.Create(query.MinX); var qMinY = Vector256.Create(query.MinY);
        var qMaxX = Vector256.Create(query.MaxX); var qMaxY = Vector256.Create(query.MaxY);'''
    new='''        // Stored endpoints are exact floats. Inward-rounded query thresholds
        // preserve each inclusive double predicate, even for thin query ranges.
        float minX = CeilingSingle(query.MinX), minY = CeilingSingle(query.MinY);
        float maxX = FloorSingle(query.MaxX), maxY = FloorSingle(query.MaxY);
        var qMinX = Vector256.Create(minX); var qMinY = Vector256.Create(minY);
        var qMaxX = Vector256.Create(maxX); var qMaxY = Vector256.Create(maxY);'''
    assert method.count(old)==1;method=method.replace(old,new,1).replace('lane += 4','lane += 8')
    method=method.replace('query.MinX <= Unsafe.Add(ref data, p)','minX <= Unsafe.Add(ref data, p)')
    method=method.replace('query.MinY <= Unsafe.Add(ref data, p + 16)','minY <= Unsafe.Add(ref data, p + 16)')
    method=method.replace('query.MaxX >= Unsafe.Add(ref data, p + 32)','maxX >= Unsafe.Add(ref data, p + 32)')
    method=method.replace('query.MaxY >= Unsafe.Add(ref data, p + 48)','maxY >= Unsafe.Add(ref data, p + 48)')
    text=text[:end]+HELPERS+method+text[end:]
    (source/'PackedRTree.cs').write_text(text,encoding='utf8');(r.REPORT/'BlockedSinglePackedRTree.cs').write_text(text,encoding='utf8')
    r.run([r.DOTNET,'build',source/'Tedd.RTree.csproj','-c','Release','--artifacts-path',r.ROOT/f'artifacts-lib-{name}',
        '-o',r.ROOT/f'library-{name}','-p:UseSharedCompilation=false'],f'build-{name}.txt')
    r.check_library(name)
    for mode,library in (('original','confirm-original'),('control','confirm-proposal'),('single',name)):
        out=r.ROOT/f'single-caller-{mode}';shutil.copytree(r.ROOT/'caller-tiering-unchanged',out)
        shutil.copyfile(r.ROOT/f'library-{library}/Tedd.RTree.dll',out/'Tedd.RTree.dll')
        for hw in ('1','0'):
            for n in (1000,10000,100000):
                for d in ('uniform','clustered'):
                    log=f'single-validation/{mode}-{n}-{d}-hw{hw}.txt'
                    r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',r.ROOT/f'retained/fixture-{n}-{d}.txt','packed','validate'],
                        log,dict(r.ENV,DOTNET_TieredCompilation='1',DOTNET_TieredPGO='1',DOTNET_EnableHWIntrinsic=hw))
                    assert 'validated=64' in (r.REPORT/log).read_text() and 'validated-groups=4' in (r.REPORT/log).read_text()
    project=r.ROOT/'SinglePrecisionChecks.csproj';out=r.ROOT/'single-precision-checks'
    r.project(project,[r.REPO/'benchmarks/close-gap/SinglePrecisionChecks.cs'],
        f'<Reference Include="Tedd.RTree"><HintPath>{r.ROOT}/library-{name}/Tedd.RTree.dll</HintPath></Reference>','SinglePrecisionChecks')
    r.run([r.DOTNET,'build',project,'-c','Release','--artifacts-path',r.ROOT/'artifacts-single-precision-checks','-o',out,
        '-p:UseSharedCompilation=false'],'single-precision-build.txt')
    for hw in ('1','0'):
        r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'SinglePrecisionChecks.dll'],f'single-precision-hw{hw}.txt',
            dict(r.ENV,DOTNET_EnableHWIntrinsic=hw))
    r.run([r.DOTNET,'exec','--fx-version','10.0.13',r.ROOT/'single-caller-single/Bench.dll',r.ROOT/'retained/fixture-1000-uniform.txt','packed','warm'],
        'jit-single-bounds.txt',dict(r.ENV,DOTNET_TieredCompilation='1',DOTNET_TieredPGO='1',DOTNET_EnableHWIntrinsic='1',
            DOTNET_JitDisasm='*FindSingleMatches* *SearchCore* *IsExactlySingle*',DOTNET_JitDisasmAssemblies='Tedd.RTree'))
    r.save('single-build.json',dict(source={p.name:r.sha(p) for p in source.iterdir() if p.suffix in ('.cs','.csproj')},
        library=r.sha(r.ROOT/'single-caller-single/Tedd.RTree.dll'),caller=r.sha(r.ROOT/'single-caller-single/Bench.dll')))
    print('Lossless single storage built; complete hardware/fallback and precision-boundary checks pass.',flush=True)

def measure():
    phase='single-bounds';dest=r.REPORT/phase;dest.mkdir(exist_ok=False)
    modes=['original','control','single','rust'];jobs=[(b,n,d,m) for b in range(3) for n in (1000,10000,100000) for d in ('uniform','clustered') for m in modes]
    random.Random(191094).shuffle(jobs);native=r.ROOT/'retained/native/target/release/packed-worker.exe'
    r.save(f'{phase}/protocol.json',dict(jobs=jobs,seed=191094,driver=r.sha(__file__),build=json.loads((r.REPORT/'single-build.json').read_text()),
        binaries={m:dict(caller=r.sha(r.ROOT/f'single-caller-{m}/Bench.dll'),library=r.sha(r.ROOT/f'single-caller-{m}/Tedd.RTree.dll')) for m in modes if m!='rust'},
        native=r.sha(native),runtime='10.0.13',tiering=True,pgo=True,affinity=4,observer='none',warmup_seconds=3,
        calibration_us=dict(managed_build=1000000,managed_queries=100000,native_all=100000),
        fixtures={p.name:r.sha(p) for p in (r.ROOT/'retained').glob('fixture-*.txt')}))
    shutil.copyfile(__file__,dest/'driver.py.txt');samples=[]
    env=dict(r.ENV,DOTNET_TieredCompilation='1',DOTNET_TieredPGO='1',DOTNET_EnableHWIntrinsic='1')
    for i,(b,n,d,m) in enumerate(jobs):
        fixture=r.ROOT/f'retained/fixture-{n}-{d}.txt'
        cmd=[native,fixture,'static'] if m=='rust' else [r.DOTNET,'exec','--fx-version','10.0.13',r.ROOT/f'single-caller-{m}/Bench.dll',fixture,'packed','warm']
        out=r.run(cmd,f'{phase}/{i:03d}.txt',env)
        log=(dest/f'{i:03d}.txt').read_text();assert 'validated=64' in log
        if m!='rust':assert 'validated-groups=4' in log
        for op,us,reps,alloc in csv.reader(out.splitlines()):
            samples.append(dict(block=b,size=n,distribution=d,mode=m,operation=op,us=float(us),repetitions=int(reps),allocated=None if alloc=='NA' else float(alloc)))
        r.save(f'{phase}/samples.json',samples);print(f'{phase} {i+1}/{len(jobs)} {m} {n} {d}',flush=True)
    r.summarize(phase,samples,modes,3)

def focused_checks():
    # Additional explicit non-full-extent concurrent compact traversal coverage.
    out=r.ROOT/'single-precision-checks'
    r.run([r.DOTNET,'build',r.ROOT/'SinglePrecisionChecks.csproj','-c','Release','--artifacts-path',r.ROOT/'artifacts-single-precision-checks',
        '-o',out,'-p:UseSharedCompilation=false'],'single-precision-focused-build.txt')
    for hw in ('1','0'):
        r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'SinglePrecisionChecks.dll'],f'single-precision-focused-hw{hw}.txt',
            dict(r.ENV,DOTNET_EnableHWIntrinsic=hw))
    r.save('single-focused-build.json',dict(source=r.sha(r.REPO/'benchmarks/close-gap/SinglePrecisionChecks.cs'),
        caller=r.sha(out/'SinglePrecisionChecks.dll'),library=r.sha(out/'Tedd.RTree.dll')))
    print('Focused non-full-extent concurrent/reference traversal checks pass on/off.',flush=True)

def dispatch():
    out=r.ROOT/'single-dispatch';project=r.ROOT/'SingleFixtureDispatch.csproj'
    r.project(project,[r.REPO/'benchmarks/close-gap/SingleFixtureDispatch.cs'],
        f'<Reference Include="Tedd.RTree"><HintPath>{r.ROOT}/library-blocked-single/Tedd.RTree.dll</HintPath></Reference>','SingleFixtureDispatch')
    r.run([r.DOTNET,'build',project,'-c','Release','--artifacts-path',r.ROOT/'artifacts-single-dispatch','-o',out,
        '-p:UseSharedCompilation=false'],'single-dispatch-build.txt')
    rows=[]
    for hw in ('1','0'):
        text=r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'SingleFixtureDispatch.dll',
            *[r.ROOT/f'retained/fixture-{n}-{d}.txt' for n in (1000,10000,100000) for d in ('uniform','clustered')]],
            f'single-dispatch-hw{hw}.txt',dict(r.ENV,DOTNET_EnableHWIntrinsic=hw))
        rows.extend(dict(hardware=hw,**json.loads(line)) for line in text.splitlines())
    r.save('single-dispatch.json',dict(rows=rows,library=r.sha(out/'Tedd.RTree.dll'),
        caller=r.sha(out/'SingleFixtureDispatch.dll'),source=r.sha(r.REPO/'benchmarks/close-gap/SingleFixtureDispatch.cs')))
    print(json.dumps(rows,indent=2),flush=True)

def main():
    k=ctypes.WinDLL('kernel32',use_last_error=True);k.CreateMutexW.restype=ctypes.c_void_p
    k.WaitForSingleObject.argtypes=[ctypes.c_void_p,ctypes.c_uint];k.ReleaseMutex.argtypes=[ctypes.c_void_p];k.CloseHandle.argtypes=[ctypes.c_void_p]
    k.GetCurrentProcess.restype=ctypes.c_void_p;k.SetProcessAffinityMask.argtypes=[ctypes.c_void_p,ctypes.c_size_t]
    m=k.CreateMutexW(None,False,'Global\\Tedd.RTree.PerformanceHost')
    if k.WaitForSingleObject(m,1000) not in (0,0x80):raise RuntimeError('Performance host busy')
    try:
        if not k.SetProcessAffinityMask(k.GetCurrentProcess(),4):raise ctypes.WinError(ctypes.get_last_error())
        if sys.argv[1]=='build':build()
        elif sys.argv[1]=='checks':focused_checks()
        elif sys.argv[1]=='dispatch':dispatch()
        elif sys.argv[1]=='measure':measure()
        else:raise ValueError(sys.argv[1])
    finally:k.ReleaseMutex(m);k.CloseHandle(m)

if __name__=='__main__':main()
