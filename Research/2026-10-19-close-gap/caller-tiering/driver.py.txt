"""Caller-only factorial: optimize query-group/Prepared scaffolding, not the index."""
import sys
sys.dont_write_bytecode=True
import csv,ctypes,json,random,shutil
import study as r

MODES=['unchanged','group','prepared','both']

def build():
    source=(r.ROOT/'Confirm-normalized.cs').read_text()
    # Independent timed-group oracle is common to all four optimization arms.
    source=source.replace('long expectedSink = 0;','long expectedSink = 0;\nlong[] expectedGroups = new long[4];',1)
    source=source.replace('    expectedSink += sum;','    expectedSink += sum; expectedGroups[q % 4] += sum;',1)
    old='if (args.Length > 2 && args[2] == "validate") { Console.Error.WriteLine($"validated={queries.Length};expected={expectedSink}"); return; }'
    assert source.count(old)==1
    source=source.replace(old,'bool validateOnly = args.Length > 2 && args[2] == "validate";',1)
    marker='void Measure(string name, Func<long> action)\n{'
    assert source.count(marker)==1
    source=source.replace(marker,marker+'''
    if (name.StartsWith("query", StringComparison.Ordinal) && action() != expectedGroups[int.Parse(name.AsSpan(5))])
        throw new Exception("Timed query-group checksum differs.");
    if (validateOnly) return;
''',1)
    source=source.replace('GC.KeepAlive(buildSink); GC.KeepAlive(index);','GC.KeepAlive(buildSink); GC.KeepAlive(index);\nConsole.Error.WriteLine("validated-groups=4");',1)
    group='    Measure($"query{g}", () => { long sum = 0; for (int q = group; q < queries.Length; q += 4) sum += index.Query(q); return sum; });'
    query='    public long Query(int q) => consume(tree, queries[q]);'
    assert source.count(group)==1 and source.count(query)==1
    records={}
    attribute='[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]'
    for mode in MODES:
        text=source
        if mode in ('group','both'):
            text=text.replace(group,f'''    {attribute}
    long QueryGroup() {{ long sum = 0; for (int q = group; q < queries.Length; q += 4) sum += index.Query(q); return sum; }}
    Measure($"query{{g}}", QueryGroup);''',1)
        if mode in ('prepared','both'):text=text.replace(query,'    '+attribute+'\n'+query,1)
        worker=r.ROOT/f'CallerTiering-{mode}.cs';worker.write_text(text,encoding='utf8')
        (r.REPORT/f'CallerTiering-{mode}.cs').write_text(text,encoding='utf8')
        refs=''.join(f'<Reference Include="{p.stem}"><HintPath>{p}</HintPath></Reference>' for p in (r.ROOT/'comparison-caller').glob('*.dll')
            if p.name not in ('Bench.dll','Tedd.RTree.dll'))
        refs+=f'<Reference Include="Tedd.RTree"><HintPath>{r.ROOT}/library-confirm-proposal/Tedd.RTree.dll</HintPath></Reference>'
        project=r.ROOT/f'CallerTiering-{mode}.csproj';out=r.ROOT/f'caller-tiering-{mode}'
        r.project(project,[worker,r.ROOT/'Checksum-old.cs',r.REPO/'benchmarks/mutable-packed/NativeBench.cs'],refs)
        r.run([r.DOTNET,'build',project,'-c','Release','--artifacts-path',r.ROOT/f'artifacts-caller-tiering-{mode}',
            '-o',out,'-p:UseSharedCompilation=false'],f'build-caller-tiering-{mode}.txt')
        assert r.sha(out/'Tedd.RTree.dll')==r.sha(r.ROOT/'library-confirm-proposal/Tedd.RTree.dll')
        for hw in ('1','0'):
            for n in (1000,10000,100000):
                for d in ('uniform','clustered'):
                    log=f'caller-tiering-validation/{mode}-{n}-{d}-hw{hw}.txt'
                    r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',r.ROOT/f'retained/fixture-{n}-{d}.txt','packed','validate'],
                        log,dict(r.ENV,DOTNET_TieredCompilation='1',DOTNET_TieredPGO='1',DOTNET_EnableHWIntrinsic=hw))
                    assert 'validated=64' in (r.REPORT/log).read_text() and 'validated-groups=4' in (r.REPORT/log).read_text()
        r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',r.ROOT/'retained/fixture-1000-uniform.txt','packed','warm'],
            f'jit-caller-tiering-{mode}.txt',dict(r.ENV,DOTNET_TieredCompilation='1',DOTNET_TieredPGO='1',DOTNET_EnableHWIntrinsic='1',
                DOTNET_JitDisasm='*Query* *b__6* *Run*',DOTNET_JitDisasmAssemblies='Bench'))
        records[mode]=dict(caller=r.sha(out/'Bench.dll'),library=r.sha(out/'Tedd.RTree.dll'),source=r.sha(worker))
        r.save('caller-tiering-builds.json',records)
        print('Caller-only variant built and validated:',mode,flush=True)

def measure():
    phase='caller-tiering';dest=r.REPORT/phase;dest.mkdir(exist_ok=False)
    modes=MODES+['rust'];jobs=[(b,n,d,m) for b in range(3) for n in (1000,10000,100000) for d in ('uniform','clustered') for m in modes]
    random.Random(191093).shuffle(jobs);native=r.ROOT/'retained/native/target/release/packed-worker.exe'
    r.save(f'{phase}/protocol.json',dict(jobs=jobs,seed=191093,driver=r.sha(__file__),builds=json.loads((r.REPORT/'caller-tiering-builds.json').read_text()),
        native=r.sha(native),runtime='10.0.13',tiering=True,pgo=True,affinity=4,observer='none',warmup_seconds=3,
        calibration_us=dict(managed_build=1000000,managed_queries=100000,native_all=100000),
        fixtures={p.name:r.sha(p) for p in (r.ROOT/'retained').glob('fixture-*.txt')},
        purpose='caller-only factorial; no index algorithm gain claim',
        common_change='one independent timed-group checksum validation before calibration, including validate-only runs'))
    shutil.copyfile(__file__,dest/'driver.py.txt');samples=[]
    env=dict(r.ENV,DOTNET_TieredCompilation='1',DOTNET_TieredPGO='1',DOTNET_EnableHWIntrinsic='1')
    for i,(b,n,d,m) in enumerate(jobs):
        fixture=r.ROOT/f'retained/fixture-{n}-{d}.txt'
        cmd=[native,fixture,'static'] if m=='rust' else [r.DOTNET,'exec','--fx-version','10.0.13',r.ROOT/f'caller-tiering-{m}/Bench.dll',fixture,'packed','warm']
        out=r.run(cmd,f'{phase}/{i:03d}.txt',env)
        log=(dest/f'{i:03d}.txt').read_text();assert 'validated=64' in log
        if m!='rust':assert 'validated-groups=4' in log
        for op,us,reps,alloc in csv.reader(out.splitlines()):
            samples.append(dict(block=b,size=n,distribution=d,mode=m,operation=op,us=float(us),repetitions=int(reps),allocated=None if alloc=='NA' else float(alloc)))
        r.save(f'{phase}/samples.json',samples);print(f'{phase} {i+1}/{len(jobs)} {m} {n} {d}',flush=True)
    r.summarize(phase,samples,modes,3)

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
