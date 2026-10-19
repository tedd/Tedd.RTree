"""D23: caller/runtime localization, with fixed libraries and block CPU clocks."""
import sys
sys.dont_write_bytecode = True
import csv
import ctypes
import json
import random
import shutil
import study as r

POLICIES = ('list', 'span', 'optimized')
PHASE = 'consumer-clock-cut'


def build():
    base = (r.ROOT/'Goal-legacy.cs').read_text()
    loop = 'long sum=0;foreach(int id in result)sum+=id+1;return sum;'
    consume = '(tree,query)=>{result.Clear();tree.Search(query,result);' + loop + '}'
    assert base.count(consume) == 1
    run = '    double Run() { var sw = Stopwatch.StartNew(); for (int i = 0; i < repetitions; i++) sink ^= action(); return sw.Elapsed.TotalMilliseconds; }'
    assert base.count(run) == 1
    base = base.replace(run, '''    List<BlockClocks.Observation> observations = [];
    double Run()
    {
        var start = BlockClocks.Start();
        for (int i = 0; i < repetitions; i++) sink ^= action();
        var observation = BlockClocks.Stop(start, repetitions);
        observations.Add(observation);
        return observation.WallMs;
    }''', 1)
    base = base.replace('(name == "build" ? 1000 : 100)', '(name == "build" ? 1000 : 300)', 1)
    marker = '    Console.WriteLine($"{name},{ms * 1000 / repetitions:R},{repetitions},{(double)allocation / repetitions:R}");'
    assert base.count(marker) == 1
    base = base.replace(marker, marker + '\n    BlockClocks.Buffer(name, observations);', 1)
    base = base.replace('GC.KeepAlive(buildSink); GC.KeepAlive(index);',
                        'GC.KeepAlive(buildSink); GC.KeepAlive(index);\nBlockClocks.Dump(typeof(Indexes));', 1)
    marker = '    var warmup = Stopwatch.StartNew();'
    base = base.replace(marker, '    int warmupIterations = 0;\n' + marker, 1)
    marker = '        for (int q = 0; q < queries.Length; q++) sink ^= index.Query(q);'
    base = base.replace(marker, marker + '\n        warmupIterations++;', 1)
    marker = '\n}\n\nvoid Measure('
    assert base.count(marker) == 1
    base = base.replace(marker, '\n    Console.Error.WriteLine($"warmup-iterations={warmupIterations}");' + marker, 1)
    refs = ''.join(f'<Reference Include="{p.stem}"><HintPath>{p}</HintPath></Reference>'
                   for p in (r.ROOT/'comparison-caller').glob('*.dll') if p.name not in ('Bench.dll','Tedd.RTree.dll'))
    refs += f'<Reference Include="Tedd.RTree"><HintPath>{r.ROOT}/library-goal-original/Tedd.RTree.dll</HintPath></Reference>'
    identities = {}
    for policy in POLICIES:
        text = base
        if policy == 'span':
            text = text.replace(loop, loop.replace('in result)', 'in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(result))'), 1)
        if policy == 'optimized':
            text = text.replace(consume,
                '[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)] '
                + consume.replace('(tree,query)', '(IReadOnlySpatialIndex<Rectangle,int> tree, Rectangle query)'), 1)
        source = r.ROOT/f'ConsumerClock-{policy}.cs'
        source.write_text(text, encoding='utf8')
        (r.REPORT/f'ConsumerClock-{policy}.cs').write_text(text, encoding='utf8')
        project = r.ROOT/f'ConsumerClock-{policy}.csproj'
        original = r.ROOT/f'consumer-clock-{policy}-original'
        r.project(project, [source, r.REPO/'benchmarks/close-gap/BlockClocks.cs',
                            r.REPO/'benchmarks/mutable-packed/NativeBench.cs'], refs)
        r.run([r.DOTNET,'build',project,'-c','Release','--artifacts-path',r.ROOT/f'artifacts-consumer-clock-{policy}',
               '-o',original,'-p:UseSharedCompilation=false'], f'build-consumer-clock-{policy}.txt')
        candidate = r.ROOT/f'consumer-clock-{policy}-r21'
        shutil.copytree(original,candidate)
        shutil.copyfile(r.ROOT/'library-goal-candidate/Tedd.RTree.dll',candidate/'Tedd.RTree.dll')
        identities[policy] = {}
        for mode,out in (('original',original),('r21',candidate)):
            identities[policy][mode] = dict(caller=r.sha(out/'Bench.dll'),library=r.sha(out/'Tedd.RTree.dll'))
            for hw in ('1','0'):
                for d in ('uniform','clustered'):
                    log=f'consumer-clock-validation/{policy}-{mode}-{d}-hw{hw}.txt'
                    r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',
                           r.ROOT/f'retained/fixture-10000-{d}.txt','packed','validate'],
                          log,dict(r.ENV,DOTNET_TieredCompilation='1',DOTNET_TieredPGO='1',DOTNET_EnableHWIntrinsic=hw))
                    check=(r.REPORT/log).read_text()
                    assert 'validated=64' in check and 'validated-groups=4' in check
        # Separate code observer: no diagnostic timing enters the measured cut.
        r.run([r.DOTNET,'exec','--fx-version','10.0.13',candidate/'Bench.dll',
               r.ROOT/'retained/fixture-10000-uniform.txt','packed','warm'],
              f'consumer-clock-code-{policy}.txt',dict(r.ENV,DOTNET_TieredCompilation='1',DOTNET_TieredPGO='1',
              DOTNET_EnableHWIntrinsic='1',DOTNET_JitDisasm='*b__2* *Query*',DOTNET_JitDisasmAssemblies='Bench'))
        print('Consumer policy built, checked and code captured:',policy,flush=True)
    r.save('consumer-clock-builds.json',dict(identities=identities,driver=r.sha(__file__),clocks=r.sha(r.REPO/'benchmarks/close-gap/BlockClocks.cs')))


def measure():
    dest = r.REPORT/PHASE
    dest.mkdir(exist_ok=False)
    jobs = [(b,p,d,m) for b in range(3) for p in POLICIES for d in ('uniform','clustered') for m in ('original','r21')]
    random.Random(191104).shuffle(jobs)
    builds=json.loads((r.REPORT/'consumer-clock-builds.json').read_text())
    r.save(f'{PHASE}/protocol.json',dict(jobs=jobs,seed=191104,driver=r.sha(__file__),builds=builds,
        runtime='10.0.13',affinity=4,tiering=True,pgo=True,hardware_intrinsics='1',observer='Per-calibration-block GetThreadTimes/process-CPU/GC-count snapshots outside loop; no JitDisasm/profiler.',
        warmup_seconds=3,calibration_us=dict(build=1000000,query_groups=300000),
        hypotheses=dict(list='If list-enumerator tier/code is implicated, span/explicit optimized scalar may remove the large slow class while Search and IDs remain unchanged.',
                        cpu='Thread CPU/wall >=.8 in a slow final block contradicts predominantly descheduled/blocked execution; <=.5 indicates waiting/background competition requires further localization. OS accounting granularity and observer boundaries limit precision.',
                        neither='All policies slow or loss not reproduced cannot establish enumeration or tier as the cause. Diagnostic observations never replace earlier guard failures.'),
        purpose='Caller/runtime failure localization; not a library-only speedup, promotion gate, hardware-cycle attribution, independent-sampling or percentile study.',
        fixtures={d:r.sha(r.ROOT/f'retained/fixture-10000-{d}.txt') for d in ('uniform','clustered')},
        package_identity='Exact preserved dependency DLLs; no library source rebuild.',
        lab_workspace='workspace-56ac7483d5f244c5bfeec9f6cfbb43fe',lab_policy='10ee442b0300c37f26b8b08596dc910e6b4995b77dbbf88bf880752b7727824e',
        primary_sources=['https://learn.microsoft.com/en-us/dotnet/api/system.runtime.compilerservices.methodimploptions?view=net-10.0',
                         'https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getthreadtimes'],
        descriptive_slow_batch_us=dict(uniform=150,clustered=100)))
    shutil.copyfile(__file__,dest/'driver.py.txt')
    env=dict(r.ENV,DOTNET_TieredCompilation='1',DOTNET_TieredPGO='1',DOTNET_EnableHWIntrinsic='1')
    samples=[];blocks=[];identities=[]
    for i,(b,p,d,m) in enumerate(jobs):
        log=f'{PHASE}/{i:03d}.txt'
        out=r.run([r.DOTNET,'exec','--fx-version','10.0.13',r.ROOT/f'consumer-clock-{p}-{m}/Bench.dll',
                   r.ROOT/f'retained/fixture-10000-{d}.txt','packed','warm'],log,env)
        check=(r.REPORT/log).read_text()
        assert 'validated=64' in check and 'validated-groups=4' in check
        identity=json.loads(next(x.removeprefix('clock-identity:') for x in check.splitlines() if x.startswith('clock-identity:')))
        observations=json.loads(next(x.removeprefix('clock-blocks:') for x in check.splitlines() if x.startswith('clock-blocks:')))
        assert identity['affinity']==4 and identity['avx2'] and len(observations)==5
        assert len(identity['consumers'])==1
        assert bool(identity['consumers'][0]['flags'] & 512)==(p=='optimized')
        labels=dict(block=b,policy=p,distribution=d,mode=m,log=log)
        identities.append(dict(**labels,identity=identity))
        for op,us,reps,alloc in csv.reader(out.splitlines()):
            group=next(x for x in observations if x['operation']==op)
            last=group['observations'][-1]
            assert last['Repetitions']==int(reps) and abs(last['WallMs']*1000/int(reps)-float(us))<1e-8
            assert len(group['observations'])>=2
            samples.append(dict(**labels,operation=op,us=float(us),repetitions=int(reps),
                                observer_inclusive_allocation=float(alloc),clock=last))
        for group in observations:
            blocks.append(dict(**labels,**group))
        r.save(f'{PHASE}/samples.json',samples);r.save(f'{PHASE}/blocks.json',blocks);r.save(f'{PHASE}/identities.json',identities)
        print(f'Consumer clock {i+1}/{len(jobs)} {p} {m} {d}',flush=True)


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
