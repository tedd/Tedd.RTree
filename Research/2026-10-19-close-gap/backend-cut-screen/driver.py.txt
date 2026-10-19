"""R22 library-only backend boundary cut for the retained legacy counterexample."""
import sys
sys.dont_write_bytecode = True
import csv
import ctypes
import json
import random
import shutil
import statistics
import study as r


def build():
    source = r.ROOT / 'source-backend-cut'
    source.mkdir(exist_ok=False)
    for p in (r.ROOT / 'source-goal-candidate').iterdir():
        if p.suffix in ('.cs', '.csproj'):
            shutil.copyfile(p, source / p.name)
    file = source / 'PackedRTree.cs'
    text = file.read_text()
    old = '''        if (_fallback is not null) return _fallback.Search(bounds, results);
        if (Count == 0 || !_extent.Intersects(bounds)) return 0;'''
    new = '''        if (_fallback is not null) return _fallback.Search(bounds, results);
        return SearchSmall(bounds, results);
    }

    // Keep small-backend code outside callers using the original backend.
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private int SearchSmall(Rectangle bounds, List<T> results)
    {
        if (Count == 0 || !_extent.Intersects(bounds)) return 0;'''
    assert text.count(old) == 1
    text = text.replace(old, new, 1)
    file.write_text(text, encoding='utf8')
    (r.REPORT / 'BackendCutPackedRTree.cs').write_text(text, encoding='utf8')
    r.run([r.DOTNET, 'build', source / 'Tedd.RTree.csproj', '-c', 'Release',
           '--artifacts-path', r.ROOT / 'artifacts-lib-backend-cut', '-o',
           r.ROOT / 'library-backend-cut', '-p:UseSharedCompilation=false'], 'build-backend-cut.txt')
    r.check_library('backend-cut')
    focused = r.ROOT / 'backend-cut-precision-checks'
    shutil.copytree(r.ROOT / 'short-precision-checks', focused)
    shutil.copyfile(r.ROOT/'library-backend-cut/Tedd.RTree.dll', focused/'Tedd.RTree.dll')
    for hw in ('1','0'):
        r.run([r.DOTNET,'exec','--fx-version','10.0.13',focused/'ShortPrecisionChecks.dll'],
              f'backend-cut-precision-hw{hw}.txt',dict(r.ENV,DOTNET_EnableHWIntrinsic=hw))
    records = {}
    for consumer in ('normalized','legacy'):
        out = r.ROOT / f'backend-cut-{consumer}'
        shutil.copytree(r.ROOT/f'goal-{consumer}-original',out)
        shutil.copyfile(r.ROOT/'library-backend-cut/Tedd.RTree.dll',out/'Tedd.RTree.dll')
        records[consumer] = dict(caller=r.sha(out/'Bench.dll'),library=r.sha(out/'Tedd.RTree.dll'))
        for hw in ('1','0'):
            for n in (1000,10000,100000):
                for d in ('uniform','clustered'):
                    log=f'backend-cut-validation/{consumer}-{n}-{d}-hw{hw}.txt'
                    r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',
                           r.ROOT/f'retained/fixture-{n}-{d}.txt','packed','validate'],
                          log,dict(r.ENV,DOTNET_EnableHWIntrinsic=hw))
                    check=(r.REPORT/log).read_text()
                    assert 'validated=64' in check and 'validated-groups=4' in check
        r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',
               r.ROOT/'retained/fixture-10000-uniform.txt','packed','warm'],
              f'backend-cut-code-{consumer}.txt',dict(r.ENV,DOTNET_TieredCompilation='1',DOTNET_TieredPGO='1',
              DOTNET_EnableHWIntrinsic='1',DOTNET_JitDisasm='*b__2* *Search*',DOTNET_JitDisasmAssemblies='Tedd.RTree Bench'))
    r.save('backend-cut-builds.json',dict(callers=records,source={p.name:r.sha(p) for p in source.iterdir() if p.suffix in ('.cs','.csproj')}))
    print('Backend cut built; full/focused/fallback and all consumer checks pass; inspect code before screening.',flush=True)


def measure():
    phase='backend-cut-screen';dest=r.REPORT/phase;dest.mkdir(exist_ok=False)
    jobs=[(b,consumer,d,m) for b in range(3) for consumer in ('normalized','legacy')
          for d in ('uniform','clustered') for m in ('original','r21','cut')]
    random.Random(191103).shuffle(jobs)
    paths={(c,m):r.ROOT/(f'backend-cut-{c}' if m=='cut' else f'goal-{c}-'+('candidate' if m=='r21' else 'original'))
           for c in ('normalized','legacy') for m in ('original','r21','cut')}
    r.save(f'{phase}/protocol.json',dict(jobs=jobs,seed=191103,driver=r.sha(__file__),
        builds=json.loads((r.REPORT/'backend-cut-builds.json').read_text()),
        binaries={f'{c}-{m}':dict(caller=r.sha(p/'Bench.dll'),library=r.sha(p/'Tedd.RTree.dll')) for (c,m),p in paths.items()},
        runtime='10.0.13',affinity=4,tiering=True,pgo=True,hardware_intrinsics='1',observer='none',warmup_seconds=3,
        calibration_us=dict(build=1000000,queries=100000),
        primary='Legacy uniform 10k complete-query median <=.95x R21; every cut/original whole-operation guard <=1.10; normalized cut/R21 guards <=1.05.',
        limitations='Only 10k failing domain, no Rust/new full-ranking claim. Old failed observations remain. A pass still needs all six fixtures/runtime/fallback/legacy confirmation.',
        fixtures={d:r.sha(r.ROOT/f'retained/fixture-10000-{d}.txt') for d in ('uniform','clustered')}))
    shutil.copyfile(__file__,dest/'driver.py.txt')
    env=dict(r.ENV,DOTNET_TieredCompilation='1',DOTNET_TieredPGO='1',DOTNET_EnableHWIntrinsic='1')
    samples=[]
    for i,(b,c,d,m) in enumerate(jobs):
        log=f'{phase}/{i:03d}.txt'
        out=r.run([r.DOTNET,'exec','--fx-version','10.0.13',paths[c,m]/'Bench.dll',
                   r.ROOT/f'retained/fixture-10000-{d}.txt','packed','warm'],log,env)
        check=(r.REPORT/log).read_text();assert 'validated=64' in check and 'validated-groups=4' in check
        for op,us,reps,alloc in csv.reader(out.splitlines()):
            samples.append(dict(block=b,consumer=c,distribution=d,mode=m,operation=op,us=float(us),repetitions=int(reps),allocated=float(alloc)))
        r.save(f'{phase}/samples.json',samples)
        print(f'Backend cut {i+1}/{len(jobs)} {c} {m} {d}',flush=True)
    rows=[]
    for c in ('normalized','legacy'):
        for d in ('uniform','clustered'):
            for m in ('original','r21','cut'):
                for op in ('build','queries','query0','query1','query2','query3'):
                    values=[sum(x['us'] for x in samples if x['consumer']==c and x['distribution']==d and x['mode']==m and x['block']==b
                                and (x['operation'].startswith('query') if op=='queries' else x['operation']==op)) for b in range(3)]
                    rows.append(dict(consumer=c,distribution=d,mode=m,operation=op,median_us=statistics.median(values),min_us=min(values),max_us=max(values),count=3))
    r.save(f'{phase}/summary.json',rows)


def main():
    k=ctypes.WinDLL('kernel32',use_last_error=True);k.CreateMutexW.restype=ctypes.c_void_p
    k.WaitForSingleObject.argtypes=[ctypes.c_void_p,ctypes.c_uint];k.ReleaseMutex.argtypes=[ctypes.c_void_p];k.CloseHandle.argtypes=[ctypes.c_void_p]
    k.GetCurrentProcess.restype=ctypes.c_void_p;k.SetProcessAffinityMask.argtypes=[ctypes.c_void_p,ctypes.c_size_t]
    lock=k.CreateMutexW(None,False,'Global\\Tedd.RTree.PerformanceHost')
    if k.WaitForSingleObject(lock,1000) not in (0,0x80):raise RuntimeError('Performance host busy')
    try:
        if not k.SetProcessAffinityMask(k.GetCurrentProcess(),4):raise ctypes.WinError(ctypes.get_last_error())
        if sys.argv[1]=='build':build()
        elif sys.argv[1]=='measure':measure()
        else:raise ValueError(sys.argv[1])
    finally:k.ReleaseMutex(lock);k.CloseHandle(lock)


if __name__=='__main__':main()
