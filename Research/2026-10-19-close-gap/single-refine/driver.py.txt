"""Factor constructor conversion reuse against reduced float-query live state."""
import sys
sys.dont_write_bytecode=True
import csv,ctypes,json,random,shutil
import study as r

ATTR='    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]\n'
STORE_HELPER='''    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryStoreSingle(float[] target, int node, int lane, Rectangle box)
    {
        var original = Vector256.LoadUnsafe(ref Unsafe.As<Rectangle, double>(ref box));
        var narrow = Avx.ConvertToVector128Single(original);
        if (Avx.MoveMask(Avx.CompareEqual(original, Avx.ConvertToVector256Double(narrow))) != 15) return false;
        int p = node * 64 + lane;
        target[p] = narrow.GetElement(0); target[p + 16] = narrow.GetElement(1);
        target[p + 32] = narrow.GetElement(2); target[p + 48] = narrow.GetElement(3);
        return true;
    }

'''

def constructor(text):
    old='''        bool single = IsExactlySingle(extent);
        for (int i = 1; i < source.Length; i++)
        {
            Rectangle box = source[i].Bounds;
            extent = Rectangle.Union(extent, box);
            if (single) single = IsExactlySingle(box);
        }'''
    new='''        bool single = IsExactlySingle(extent);
        for (int i = 1; i < source.Length; i++) extent = Rectangle.Union(extent, source[i].Bounds);'''
    assert text.count(old)==1;text=text.replace(old,new,1)
    old='                Store(node, lane, entry.Bounds);'
    new='''                if (_singleBounds is { } singles)
                {
                    if (!TryStoreSingle(singles, node, lane, entry.Bounds))
                    {
                        // Every previously stored float endpoint was proved exact.
                        // Initialized padding and unfilled slots migrate as zero.
                        var migrated = new double[singles.Length];
                        for (int p = 0; p < migrated.Length; p++) migrated[p] = singles[p];
                        _bounds = migrated;
                        _singleBounds = null;
                        Store(node, lane, entry.Bounds);
                    }
                }
                else Store(node, lane, entry.Bounds);'''
    assert text.count(old)==1;text=text.replace(old,new,1)
    marker='    [MethodImpl(MethodImplOptions.AggressiveInlining)]\n    private static bool IsExactlySingle('
    assert text.count(marker)==1;text=text.replace(marker,STORE_HELPER+marker,1)
    return text

def query(text):
    old='''        return (double)rounded > value ? MathF.BitDecrement(rounded) : rounded;'''
    new='''        if ((double)rounded > value)
        {
            int bits = BitConverter.SingleToInt32Bits(rounded);
            if ((bits & int.MaxValue) == 0) return -float.Epsilon;
            rounded = BitConverter.Int32BitsToSingle(bits < 0 ? bits + 1 : bits - 1);
        }
        return rounded;'''
    assert text.count(old)==1;text=text.replace(old,new,1)
    old='''        return (double)rounded < value ? MathF.BitIncrement(rounded) : rounded;'''
    new='''        if ((double)rounded < value)
        {
            int bits = BitConverter.SingleToInt32Bits(rounded);
            if ((bits & int.MaxValue) == 0) return float.Epsilon;
            rounded = BitConverter.Int32BitsToSingle(bits < 0 ? bits - 1 : bits + 1);
        }
        return rounded;'''
    assert text.count(old)==1;text=text.replace(old,new,1)
    begin=text.index(ATTR+'    private int FindSingleMatches(')
    end=text.index('    /// <inheritdoc/>\n    public List<T> Search',begin)
    method=text[begin:end]
    old='''                var a = Avx.CompareLessThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane)), qMaxX);
                var b = Avx.CompareLessThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane + 16)), qMaxY);
                var c = Avx.CompareGreaterThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane + 32)), qMinX);
                var d = Avx.CompareGreaterThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane + 48)), qMinY);
                mask |= (uint)Avx.MoveMask((a & b) & (c & d)) << lane;'''
    new='''                var match = Avx.CompareLessThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane)), qMaxX);
                match &= Avx.CompareLessThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane + 16)), qMaxY);
                match &= Avx.CompareGreaterThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane + 32)), qMinX);
                match &= Avx.CompareGreaterThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane + 48)), qMinY);
                mask |= (uint)Avx.MoveMask(match) << lane;'''
    assert method.count(old)==1;method=method.replace(old,new,1)
    for name in ('minX','minY','maxX','maxY'):
        method=method.replace(f'{name} <= Unsafe.Add',f'q{name[0].upper()+name[1:]}.GetElement(0) <= Unsafe.Add')
        method=method.replace(f'{name} >= Unsafe.Add',f'q{name[0].upper()+name[1:]}.GetElement(0) >= Unsafe.Add')
    return text[:begin]+method+text[end:]

def build():
    base=(r.ROOT/'source-blocked-single/PackedRTree.cs').read_text();records={}
    for mode,fn in (('store',constructor),('live',query),('combined',lambda s:query(constructor(s)))):
        name=f'single-{mode}';source=r.ROOT/f'source-{name}';shutil.copytree(r.ROOT/'source-blocked-single',source)
        text=fn(base);(source/'PackedRTree.cs').write_text(text,encoding='utf8');(r.REPORT/f'Single-{mode}-PackedRTree.cs').write_text(text,encoding='utf8')
        r.run([r.DOTNET,'build',source/'Tedd.RTree.csproj','-c','Release','--artifacts-path',r.ROOT/f'artifacts-lib-{name}',
            '-o',r.ROOT/f'library-{name}','-p:UseSharedCompilation=false'],f'build-{name}.txt')
        r.check_library(name)
        for helper,assembly in (('single-precision-checks','SinglePrecisionChecks'),('single-migration-checks','SingleMigrationChecks')):
            out=r.ROOT/f'{helper}-{mode}';shutil.copytree(r.ROOT/helper,out)
            shutil.copyfile(r.ROOT/f'library-{name}/Tedd.RTree.dll',out/'Tedd.RTree.dll')
            for hw in ('1','0'):
                r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/f'{assembly}.dll'],f'{name}-{helper}-hw{hw}.txt',dict(r.ENV,DOTNET_EnableHWIntrinsic=hw))
        out=r.ROOT/f'single-refine-{mode}';shutil.copytree(r.ROOT/'caller-tiering-unchanged',out)
        shutil.copyfile(r.ROOT/f'library-{name}/Tedd.RTree.dll',out/'Tedd.RTree.dll')
        for hw in ('1','0'):
            for d in ('uniform','clustered'):
                r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',r.ROOT/f'retained/fixture-1000-{d}.txt','packed','validate'],
                    f'single-refine-validation/{mode}-{d}-hw{hw}.txt',dict(r.ENV,DOTNET_EnableHWIntrinsic=hw))
        r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',r.ROOT/'retained/fixture-1000-uniform.txt','packed','warm'],
            f'jit-single-refine-{mode}.txt',dict(r.ENV,DOTNET_TieredCompilation='1',DOTNET_TieredPGO='1',DOTNET_EnableHWIntrinsic='1',
                DOTNET_JitDisasm='*FindSingleMatches* *TryStoreSingle*',DOTNET_JitDisasmAssemblies='Tedd.RTree'))
        records[mode]=dict(source=r.sha(source/'PackedRTree.cs'),library=r.sha(out/'Tedd.RTree.dll'),caller=r.sha(out/'Bench.dll'))
        r.save('single-refine-builds.json',records);print('Refined single source built and validated:',mode,flush=True)

def prepare_tests():
    project=r.ROOT/'SingleMigrationChecks.csproj'
    r.project(project,[r.REPO/'benchmarks/close-gap/SingleMigrationChecks.cs'],
        f'<Reference Include="Tedd.RTree"><HintPath>{r.ROOT}/library-blocked-single/Tedd.RTree.dll</HintPath></Reference>','SingleMigrationChecks')
    r.run([r.DOTNET,'build',project,'-c','Release','--artifacts-path',r.ROOT/'artifacts-single-migration-checks',
        '-o',r.ROOT/'single-migration-checks','-p:UseSharedCompilation=false'],'single-migration-build.txt')
    for hw in ('1','0'):
        r.run([r.DOTNET,'exec','--fx-version','10.0.13',r.ROOT/'single-migration-checks/SingleMigrationChecks.dll'],
            f'single-migration-control-hw{hw}.txt',dict(r.ENV,DOTNET_EnableHWIntrinsic=hw))

def measure():
    phase='single-refine';dest=r.REPORT/phase;dest.mkdir(exist_ok=False)
    modes=['control','base','store','live','combined','rust'];jobs=[(b,1000,d,m) for b in range(3) for d in ('uniform','clustered') for m in modes]
    random.Random(191095).shuffle(jobs);native=r.ROOT/'retained/native/target/release/packed-worker.exe'
    paths={m:r.ROOT/(f'single-caller-{"single" if m=="base" else "control"}' if m in ('control','base') else f'single-refine-{m}') for m in modes if m!='rust'}
    r.save(f'{phase}/protocol.json',dict(jobs=jobs,seed=191095,driver=r.sha(__file__),builds=json.loads((r.REPORT/'single-refine-builds.json').read_text()),
        binaries={m:dict(caller=r.sha(p/'Bench.dll'),library=r.sha(p/'Tedd.RTree.dll')) for m,p in paths.items()},native=r.sha(native),
        runtime='10.0.13',tiering=True,pgo=True,affinity=4,observer='none',warmup_seconds=3,
        calibration_us=dict(managed_build=1000000,managed_queries=100000,native_all=100000),
        purpose='prespecified small-fixture screen; no full-matrix/adoption claim'))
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
    # Only the declared small fixtures exist in this screen.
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
    for mode,path in (('base',r.ROOT/'single-caller-single'),('store',r.ROOT/'single-refine-store')):
        r.run([r.DOTNET,'exec','--fx-version','10.0.13',path/'Bench.dll',r.ROOT/'retained/fixture-1000-uniform.txt','packed','warm'],
            f'jit-single-constructor-{mode}.txt',dict(r.ENV,DOTNET_TieredCompilation='1',DOTNET_TieredPGO='1',DOTNET_EnableHWIntrinsic='1',
                DOTNET_JitDisasm='*PackedRTree*:.ctor',DOTNET_JitDisasmAssemblies='Tedd.RTree'))
        print('Constructor diagnostic retained:',mode,flush=True)

def main():
    k=ctypes.WinDLL('kernel32',use_last_error=True);k.CreateMutexW.restype=ctypes.c_void_p
    k.WaitForSingleObject.argtypes=[ctypes.c_void_p,ctypes.c_uint];k.ReleaseMutex.argtypes=[ctypes.c_void_p];k.CloseHandle.argtypes=[ctypes.c_void_p]
    k.GetCurrentProcess.restype=ctypes.c_void_p;k.SetProcessAffinityMask.argtypes=[ctypes.c_void_p,ctypes.c_size_t]
    m=k.CreateMutexW(None,False,'Global\\Tedd.RTree.PerformanceHost')
    if k.WaitForSingleObject(m,1000) not in (0,0x80):raise RuntimeError('Performance host busy')
    try:
        if not k.SetProcessAffinityMask(k.GetCurrentProcess(),4):raise ctypes.WinError(ctypes.get_last_error())
        if sys.argv[1]=='build':prepare_tests();build()
        elif sys.argv[1]=='code':constructor_code()
        elif sys.argv[1]=='measure':measure()
        else:raise ValueError(sys.argv[1])
    finally:k.ReleaseMutex(m);k.CloseHandle(m)

if __name__=='__main__':main()
