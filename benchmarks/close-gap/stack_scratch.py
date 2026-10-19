"""R30/M02: two bounded stack scratch spans; no other library delta."""
import sys
sys.dont_write_bytecode=True
import ctypes,json,random,shutil
from pathlib import Path
import study as r
import high_rig

PHASE = 'stack-scratch-screen'


def build():
    old = json.loads((r.REPORT / 'specialized-builds.json').read_text())
    source = r.ROOT / 'source-stack-scratch'
    source.mkdir(exist_ok=False)
    for name, digest in old['source'].items():
        p = r.ROOT / 'source-specialized' / name
        assert r.sha(p) == digest
        shutil.copyfile(p, source / name)
    file = source / 'CompactPackedRTree.cs'
    text = file.read_text()
    for before, after in [('workspace is null ? new int[Count] :', 'workspace is null ? stackalloc int[Count] :'),
                          ('workspace is null ? new uint[Count] :', 'workspace is null ? stackalloc uint[Count] :')]:
        assert text.count(before) == 1
        text = text.replace(before,after,1)
    file.write_text(text,encoding='utf8')
    (r.REPORT / 'StackScratch-CompactPackedRTree.cs').write_text(text,encoding='utf8')
    assert all(r.sha(source / name) == digest for name,digest in old['source'].items() if name != 'CompactPackedRTree.cs')
    lib = r.ROOT / 'library-stack-scratch'
    r.run([r.DOTNET,'build',source/'Tedd.RTree.csproj','-c','Release','--artifacts-path',r.ROOT/'artifacts-lib-stack-scratch',
        '-o',lib,'-p:UseSharedCompilation=false'],'build-stack-scratch.txt')
    for tag, original, assembly in [('original','tests','Checks'),('compact','specialized-compact-checks','CompactChecks'),
        ('selection','specialized-selection-checks','SpecializedChecks'),('precision','specialized-precision-checks','SpecializedChecks')]:
        out = r.ROOT / f'stack-scratch-{tag}-checks'
        shutil.copytree(r.ROOT / original,out)
        shutil.copyfile(lib/'Tedd.RTree.dll',out/'Tedd.RTree.dll')
        for hw in ('1','0'):
            r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/(assembly+'.dll')],f'stack-scratch-{tag}-hw{hw}.txt',
                dict(r.ENV,DOTNET_EnableHWIntrinsic=hw),high_priority=True)
    identities = {}
    for consumer in ('normalized','legacy'):
        original = r.ROOT / f'specialized-{consumer}'
        out = r.ROOT / f'stack-scratch-{consumer}'
        shutil.copytree(original,out)
        shutil.copyfile(lib/'Tedd.RTree.dll',out/'Tedd.RTree.dll')
        assert r.sha(out/'Bench.dll') == old['identities'][consumer]['caller']
        identities[consumer] = dict(caller=r.sha(out/'Bench.dll'),library=r.sha(out/'Tedd.RTree.dll'))
        for hw in ('1','0'):
            for n in (1000,10000,100000):
                for d in ('uniform','clustered'):
                    log = f'stack-scratch-validation/{consumer}-{n}-{d}-hw{hw}.txt'
                    r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',r.ROOT/f'retained/fixture-{n}-{d}.txt','packed','validate'],
                        log,dict(r.ENV,DOTNET_EnableHWIntrinsic=hw),high_priority=True)
                    assert 'validated-groups=4' in (r.REPORT/log).read_text()
    # Identical additional caller for exclusive workspace reuse, no benchmarked source change.
    text = (r.ROOT/'Specialized-normalized.cs').read_text()
    marker = 'var entries=boxes.Select((b,i)=>new SpatialEntry<int>(b,i)).ToArray();'
    assert text.count(marker)==1 and text.count('return PackedRTree.Create(entries);')==1
    text = text.replace(marker,marker+'\n                var workspace=new BulkLoadWorkspace(boxes.Length);',1)
    text = text.replace('return PackedRTree.Create(entries);','return PackedRTree.Create(entries, workspace: workspace);',1)
    worker = r.ROOT/'StackScratch-workspace.cs'
    worker.write_text(text,encoding='utf8')
    (r.REPORT/worker.name).write_text(text,encoding='utf8')
    refs = ''.join(f'<Reference Include="{p.stem}"><HintPath>{p}</HintPath></Reference>'
        for p in (r.ROOT/'specialized-normalized').glob('*.dll') if p.name!='Bench.dll')
    project = r.ROOT/'StackScratch-workspace.csproj'
    r.project(project,[worker,r.ROOT/'Checksum-old.cs',r.REPO/'benchmarks/mutable-packed/NativeBench.cs'],refs)
    baseline = r.ROOT/'stack-scratch-workspace-baseline'
    r.run([r.DOTNET,'build',project,'-c','Release','--artifacts-path',r.ROOT/'artifacts-stack-workspace',
        '-o',baseline,'-p:UseSharedCompilation=false'],'build-stack-scratch-workspace.txt')
    out = r.ROOT/'stack-scratch-workspace-candidate'
    shutil.copytree(baseline,out)
    shutil.copyfile(lib/'Tedd.RTree.dll',out/'Tedd.RTree.dll')
    identities['workspace'] = {}
    for mode,p in [('baseline',baseline),('stack',out)]:
        identities['workspace'][mode] = dict(caller=r.sha(p/'Bench.dll'),library=r.sha(p/'Tedd.RTree.dll'))
        for hw in ('1','0'):
            for d in ('uniform','clustered'):
                r.run([r.DOTNET,'exec','--fx-version','10.0.13',p/'Bench.dll',r.ROOT/f'retained/fixture-1000-{d}.txt','packed','validate'],
                    f'stack-scratch-validation/workspace-{mode}-{d}-hw{hw}.txt',dict(r.ENV,DOTNET_EnableHWIntrinsic=hw),high_priority=True)
    for mode,p in [('baseline',r.ROOT/'library-specialized'),('stack',lib)]:
        project=r.ROOT/f'StackScratch-allocation-{mode}.csproj'
        out=r.ROOT/f'stack-scratch-allocation-{mode}'
        r.project(project,[r.REPO/'benchmarks/close-gap/ScratchAllocationChecks.cs'],
            f'<Reference Include="Tedd.RTree"><HintPath>{p}/Tedd.RTree.dll</HintPath></Reference>','AllocationChecks')
        r.run([r.DOTNET,'build',project,'-c','Release','--artifacts-path',r.ROOT/f'artifacts-stack-allocation-{mode}',
            '-o',out,'-p:UseSharedCompilation=false'],f'build-stack-scratch-allocation-{mode}.txt')
        r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'AllocationChecks.dll'],f'stack-scratch-allocation-{mode}.txt',
            dict(r.ENV,DOTNET_EnableHWIntrinsic='1'),high_priority=True)
    allocations = {}
    for mode in ('baseline','stack'):
        raw=(r.REPORT/f'stack-scratch-allocation-{mode}.txt').read_text().split('\nSTDERR:')[0]
        allocations[mode]=json.loads(raw)
    for a,b in zip(allocations['baseline'],allocations['stack']):
        assert (a['count'],a['workspace']) == (b['count'],b['workspace'])
        n=a['count']
        expected=0 if a['workspace'] or n==0 or n>=2048 else ((24+4*n+7)//8*8)*(2 if n>16 else 1)
        assert a['bytes_per_build']-b['bytes_per_build']==expected,(a,b,expected)
    r.save('stack-scratch-allocations.json',allocations)
    # Diagnostic code only; timings never enter the quiet screen.
    r.run([r.DOTNET,'exec','--fx-version','10.0.13',r.ROOT/'stack-scratch-normalized/Bench.dll',
        r.ROOT/'retained/fixture-1000-uniform.txt','packed'], 'stack-scratch-constructor-code.txt',
        dict(r.ENV,DOTNET_EnableHWIntrinsic='1',DOTNET_JitDisasm='*:.ctor*',DOTNET_JitDisasmAssemblies='Tedd.RTree'),high_priority=True)
    r.save('stack-scratch-builds.json',dict(identities=identities,baseline=old,
        source={p.name:r.sha(p) for p in source.iterdir() if p.suffix in ('.cs','.csproj')},
        production_sources_unchanged=all(r.sha(r.REPO/'src/Tedd.RTree'/p)==h for p,h in old['original_source'].items()),
        delta='Only two constructor temporary heap spans become bounded stackalloc spans; no SkipLocalsInit/unsafe/factory/query change.'))
    print('Stack scratch passes original/compact/selection/precision, both consumers/fallback/workspace and exact allocation-delta checks.',flush=True)


def measure():
    builds=json.loads((r.REPORT/'stack-scratch-builds.json').read_text())
    modes=['baseline','stack','rust','baseline-workspace','stack-workspace']
    jobs=[dict(block=b,regime=regime,size=1000,distribution=d,mode=m)
        for b in range(3) for regime in ('default','fullopts') for d in ('uniform','clustered') for m in modes]
    assert len(jobs)==60
    random.Random(191110).shuffle(jobs)
    paths={'baseline':r.ROOT/'specialized-normalized','stack':r.ROOT/'stack-scratch-normalized',
        'baseline-workspace':r.ROOT/'stack-scratch-workspace-baseline','stack-workspace':r.ROOT/'stack-scratch-workspace-candidate'}
    native=r.ROOT/'retained/native/target/release/packed-worker.exe'
    previous=json.loads((r.REPORT/'specialized-high-default/protocol.json').read_text())
    binaries={m:dict(caller=r.sha(p/'Bench.dll'),library=r.sha(p/'Tedd.RTree.dll')) for m,p in paths.items()}
    assert binaries['baseline']==builds['baseline']['identities']['normalized']
    assert binaries['stack']==builds['identities']['normalized']
    assert binaries['baseline-workspace']==builds['identities']['workspace']['baseline']
    assert binaries['stack-workspace']==builds['identities']['workspace']['stack']
    assert all(r.sha(r.ROOT/'retained'/p)==h for p,h in previous['fixtures'].items() if p.startswith('fixture-1000-'))
    assert all(r.ENV.get(prefix+name) is None for prefix in ('DOTNET_','COMPlus_')
        for name in ('TC_CallCountingDelayMs','TC_DelaySingleProcMultiplier','TC_AggressiveTiering'))
    runtime=Path('C:/Program Files/dotnet/shared/Microsoft.NETCore.App/10.0.13')
    runtime_hashes={p:r.sha(runtime/p) for p in ('coreclr.dll','clrjit.dll','System.Private.CoreLib.dll')}
    assert runtime_hashes==previous['runtime_hashes'] and r.sha(native)==previous['native']
    def command(job):
        warm=job['regime']=='default'
        env=dict(r.ENV,DOTNET_TieredCompilation='1' if warm else '0',DOTNET_TieredPGO='1' if warm else '0',DOTNET_EnableHWIntrinsic='1')
        fixture=r.ROOT/f'retained/fixture-1000-{job["distribution"]}.txt'
        cmd=[native,fixture,'static'] if job['mode']=='rust' else [r.DOTNET,'exec','--fx-version','10.0.13',
            paths[job['mode']]/'Bench.dll',fixture,'packed']+(['warm'] if warm else [])
        return cmd,env
    high_rig.measure(PHASE,jobs,command,dict(seed=191110,driver=r.sha(__file__),builds=builds,binaries=binaries,
        runtime='10.0.13',runtime_hashes=runtime_hashes,native=r.sha(native),
        fixtures={p.name:r.sha(p) for p in (r.ROOT/'retained').glob('fixture-1000-*.txt')},
        calibration_us=dict(managed_build=1000000,managed_queries=100000,native_all=100000),
        primary='FullOpts uniform no-workspace construction stack/baseline <=.95; all default/FullOpts no-workspace/workspace build and complete64-query ratios <=1.05.',
        goal_component='Separately report eight no-workspace construction/query comparisons against static Rust across both distributions/regimes; <=.90 required for each, not a substitute for primary/guards.',
        observer='No target profiler/disassembly or new delay override. Separate-core one-Hz host sampler.',
        warmup='Default managed mixed3s, ordinary PGO; FullOpts exact old calibration with tiering/PGO off.',
        policy='Exactly60 workers, no retries/exclusions/sample expansion or old/new cell splicing. Preserve all prior failures; no universal/all-competitor/adoption claim.',
        host_policy=previous['host_policy'],inference=previous['inference']))


def main():
    k=ctypes.WinDLL('kernel32',use_last_error=True)
    k.CreateMutexW.restype=ctypes.c_void_p;k.WaitForSingleObject.argtypes=[ctypes.c_void_p,ctypes.c_uint]
    k.ReleaseMutex.argtypes=[ctypes.c_void_p];k.CloseHandle.argtypes=[ctypes.c_void_p]
    k.GetCurrentProcess.restype=ctypes.c_void_p;k.SetProcessAffinityMask.argtypes=[ctypes.c_void_p,ctypes.c_size_t]
    lock=k.CreateMutexW(None,False,'Global\\Tedd.RTree.PerformanceHost')
    if k.WaitForSingleObject(lock,1000) not in (0,0x80):raise RuntimeError('Performance host busy')
    try:
        if not k.SetProcessAffinityMask(k.GetCurrentProcess(),4):raise ctypes.WinError(ctypes.get_last_error())
        {'build':build,'measure':measure}[sys.argv[1]]()
    finally:k.ReleaseMutex(lock);k.CloseHandle(lock)


if __name__=='__main__':main()
