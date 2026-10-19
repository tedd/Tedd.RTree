"""D24 factorial diagnostic: observation bundle versus block duration."""
import sys
sys.dont_write_bytecode=True
import csv,ctypes,json,random,shutil
import study as r

ARMS=('quiet100','quiet300','observed100','observed300')
PHASE='duration-observer-cut'


def paths():
    return {(a,m):r.ROOT/(f'goal-legacy-'+('candidate' if m=='r21' else 'original') if a=='quiet100'
        else f'consumer-clock-list-{m}' if a=='observed300' else f'duration-{a}-{m}')
        for a in ARMS for m in ('original','r21')}


def build():
    refs=''.join(f'<Reference Include="{p.stem}"><HintPath>{p}</HintPath></Reference>'
        for p in (r.ROOT/'comparison-caller').glob('*.dll') if p.name not in ('Bench.dll','Tedd.RTree.dll'))
    refs+=f'<Reference Include="Tedd.RTree"><HintPath>{r.ROOT}/library-goal-original/Tedd.RTree.dll</HintPath></Reference>'
    for arm,donor,old,new in [('quiet300','Goal-legacy.cs','(name == "build" ? 1000 : 100)','(name == "build" ? 1000 : 300)'),
                              ('observed100','ConsumerClock-list.cs','(name == "build" ? 1000 : 300)','(name == "build" ? 1000 : 100)')]:
        text=(r.ROOT/donor).read_text();assert text.count(old)==1
        text=text.replace(old,new,1)
        file=r.ROOT/f'Duration-{arm}.cs';file.write_text(text,encoding='utf8')
        (r.REPORT/f'Duration-{arm}.cs').write_text(text,encoding='utf8')
        items=[file,r.REPO/'benchmarks/mutable-packed/NativeBench.cs']
        if arm=='observed100':items.append(r.REPO/'benchmarks/close-gap/BlockClocks.cs')
        project=r.ROOT/f'Duration-{arm}.csproj';r.project(project,items,refs)
        original=paths()[arm,'original']
        r.run([r.DOTNET,'build',project,'-c','Release','--artifacts-path',r.ROOT/f'artifacts-duration-{arm}',
               '-o',original,'-p:UseSharedCompilation=false'],f'build-duration-{arm}.txt')
        candidate=paths()[arm,'r21'];shutil.copytree(original,candidate)
        shutil.copyfile(r.ROOT/'library-goal-candidate/Tedd.RTree.dll',candidate/'Tedd.RTree.dll')
        for m,out in [('original',original),('r21',candidate)]:
            for hw in ('1','0'):
                for d in ('uniform','clustered'):
                    log=f'duration-validation/{arm}-{m}-{d}-hw{hw}.txt'
                    r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',
                           r.ROOT/f'retained/fixture-10000-{d}.txt','packed','validate'],
                          log,dict(r.ENV,DOTNET_TieredCompilation='1',DOTNET_TieredPGO='1',DOTNET_EnableHWIntrinsic=hw))
                    check=(r.REPORT/log).read_text();assert 'validated=64' in check and 'validated-groups=4' in check
        print('Duration arm built and validated:',arm,flush=True)
    identities={a:{m:dict(caller=r.sha(p/'Bench.dll'),library=r.sha(p/'Tedd.RTree.dll')) for (x,m),p in paths().items() if x==a} for a in ARMS}
    assert identities['quiet100']['original']['caller']==json.loads((r.REPORT/'goal-builds.json').read_text())['identities']['legacy']['original']['caller']
    assert identities['observed300']['original']['caller']==json.loads((r.REPORT/'consumer-clock-builds.json').read_text())['identities']['list']['original']['caller']
    r.save('duration-builds.json',dict(identities=identities,driver=r.sha(__file__)))


def measure():
    dest=r.REPORT/PHASE;dest.mkdir(exist_ok=False)
    jobs=[(b,a,d,m) for b in range(3) for a in ARMS for d in ('uniform','clustered') for m in ('original','r21')]
    random.Random(191105).shuffle(jobs)
    r.save(f'{PHASE}/protocol.json',dict(jobs=jobs,seed=191105,driver=r.sha(__file__),builds=json.loads((r.REPORT/'duration-builds.json').read_text()),
        runtime='10.0.13',affinity=4,tiering=True,pgo=True,hardware_intrinsics='1',warmup_seconds=3,build_calibration_us=1000000,
        observer='Explicit four-arm factor: unchanged old caller versus D23 clock/metadata/warmup-count bundle; no profiler/JitDisasm.',
        query_calibration_us={a:100000 if a.endswith('100') else 300000 for a in ARMS},
        descriptive_slow_batch_us=dict(uniform=150,clustered=100),
        interpretation='Diagnostic factorial only, fixed budget. Duration effects require consistent100/300 contrasts across observer states; observer effects require consistent off/on contrasts across durations. Interactions/nonreproduction prevent unique attribution. No previous failures replaced, no library gain/adoption claim.',
        fixtures={d:r.sha(r.ROOT/f'retained/fixture-10000-{d}.txt') for d in ('uniform','clustered')}))
    shutil.copyfile(__file__,dest/'driver.py.txt');samples=[];observations=[]
    env=dict(r.ENV,DOTNET_TieredCompilation='1',DOTNET_TieredPGO='1',DOTNET_EnableHWIntrinsic='1')
    for i,(b,a,d,m) in enumerate(jobs):
        log=f'{PHASE}/{i:03d}.txt'
        out=r.run([r.DOTNET,'exec','--fx-version','10.0.13',paths()[a,m]/'Bench.dll',
                   r.ROOT/f'retained/fixture-10000-{d}.txt','packed','warm'],log,env)
        check=(r.REPORT/log).read_text();assert 'validated=64' in check and 'validated-groups=4' in check
        labels=dict(block=b,arm=a,distribution=d,mode=m,log=log)
        for op,us,reps,alloc in csv.reader(out.splitlines()):
            samples.append(dict(**labels,operation=op,us=float(us),repetitions=int(reps),allocated_observer_inclusive=float(alloc)))
        if a.startswith('observed'):
            identity=json.loads(next(x.removeprefix('clock-identity:') for x in check.splitlines() if x.startswith('clock-identity:')))
            blocks=json.loads(next(x.removeprefix('clock-blocks:') for x in check.splitlines() if x.startswith('clock-blocks:')))
            assert identity['affinity']==4 and identity['avx2'] and len(blocks)==5
            observations.append(dict(**labels,identity=identity,blocks=blocks))
        r.save(f'{PHASE}/samples.json',samples);r.save(f'{PHASE}/observations.json',observations)
        print(f'Duration/observer {i+1}/{len(jobs)} {a} {m} {d}',flush=True)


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
