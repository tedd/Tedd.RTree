"""R31/A01-C09: exact ten-bit Hilbert prefix; no scratch/query/factory delta."""
import sys
sys.dont_write_bytecode=True
import ctypes,json,random,shutil
from pathlib import Path
import study as r
import high_rig

PHASE = 'prefix-keys-screen'


def build():
    old = json.loads((r.REPORT / 'specialized-builds.json').read_text())
    source = r.ROOT / 'source-prefix-keys'
    source.mkdir(exist_ok=False)
    for name, digest in old['source'].items():
        p = r.ROOT / 'source-specialized' / name
        assert r.sha(p) == digest
        shutil.copyfile(p, source / name)
    file = source / 'CompactPackedRTree.cs'
    text = file.read_text()
    assert text.count('PackedKeyEncoding.Fill(')==1
    text=text.replace('PackedKeyEncoding.Fill(','SmallKeyEncoding.Fill(',1)
    for helper in ('SmallHilbertPrefix.cs','SmallKeyEncoding.cs'):
        shutil.copyfile(r.REPO/'benchmarks/close-gap'/helper,source/helper)
    file.write_text(text,encoding='utf8')
    (r.REPORT / 'PrefixKeys-CompactPackedRTree.cs').write_text(text,encoding='utf8')
    assert all(r.sha(source / name) == digest for name,digest in old['source'].items() if name != 'CompactPackedRTree.cs')
    lib = r.ROOT / 'library-prefix-keys'
    r.run([r.DOTNET,'build',source/'Tedd.RTree.csproj','-c','Release','--artifacts-path',r.ROOT/'artifacts-lib-prefix-keys',
        '-o',lib,'-p:UseSharedCompilation=false'],'build-prefix-keys.txt')
    for tag, original, assembly in [('original','tests','Checks'),('compact','specialized-compact-checks','CompactChecks'),
        ('selection','specialized-selection-checks','SpecializedChecks'),('precision','specialized-precision-checks','SpecializedChecks')]:
        out = r.ROOT / f'prefix-keys-{tag}-checks'
        shutil.copytree(r.ROOT / original,out)
        shutil.copyfile(lib/'Tedd.RTree.dll',out/'Tedd.RTree.dll')
        for hw in ('1','0'):
            r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/(assembly+'.dll')],f'prefix-keys-{tag}-hw{hw}.txt',
                dict(r.ENV,DOTNET_EnableHWIntrinsic=hw),high_priority=True)
    identities = {}
    for consumer in ('normalized','legacy'):
        original = r.ROOT / f'specialized-{consumer}'
        out = r.ROOT / f'prefix-keys-{consumer}'
        shutil.copytree(original,out)
        shutil.copyfile(lib/'Tedd.RTree.dll',out/'Tedd.RTree.dll')
        assert r.sha(out/'Bench.dll') == old['identities'][consumer]['caller']
        identities[consumer] = dict(caller=r.sha(out/'Bench.dll'),library=r.sha(out/'Tedd.RTree.dll'))
        for hw in ('1','0'):
            for n in (1000,10000,100000):
                for d in ('uniform','clustered'):
                    log = f'prefix-keys-validation/{consumer}-{n}-{d}-hw{hw}.txt'
                    r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',r.ROOT/f'retained/fixture-{n}-{d}.txt','packed','validate'],
                        log,dict(r.ENV,DOTNET_EnableHWIntrinsic=hw),high_priority=True)
                    assert 'validated-groups=4' in (r.REPORT/log).read_text()
    # Identical additional caller for exclusive workspace reuse, no benchmarked source change.
    text = (r.ROOT/'Specialized-normalized.cs').read_text()
    marker = 'var entries=boxes.Select((b,i)=>new SpatialEntry<int>(b,i)).ToArray();'
    assert text.count(marker)==1 and text.count('return PackedRTree.Create(entries);')==1
    text = text.replace(marker,marker+'\n                var workspace=new BulkLoadWorkspace(boxes.Length);',1)
    text = text.replace('return PackedRTree.Create(entries);','return PackedRTree.Create(entries, workspace: workspace);',1)
    worker = r.ROOT/'PrefixKeys-workspace.cs'
    worker.write_text(text,encoding='utf8')
    (r.REPORT/worker.name).write_text(text,encoding='utf8')
    refs = ''.join(f'<Reference Include="{p.stem}"><HintPath>{p}</HintPath></Reference>'
        for p in (r.ROOT/'specialized-normalized').glob('*.dll') if p.name!='Bench.dll')
    project = r.ROOT/'PrefixKeys-workspace.csproj'
    r.project(project,[worker,r.ROOT/'Checksum-old.cs',r.REPO/'benchmarks/mutable-packed/NativeBench.cs'],refs)
    baseline = r.ROOT/'prefix-keys-workspace-baseline'
    r.run([r.DOTNET,'build',project,'-c','Release','--artifacts-path',r.ROOT/'artifacts-stack-workspace',
        '-o',baseline,'-p:UseSharedCompilation=false'],'build-prefix-keys-workspace.txt')
    out = r.ROOT/'prefix-keys-workspace-candidate'
    shutil.copytree(baseline,out)
    shutil.copyfile(lib/'Tedd.RTree.dll',out/'Tedd.RTree.dll')
    identities['workspace'] = {}
    for mode,p in [('baseline',baseline),('prefix',out)]:
        identities['workspace'][mode] = dict(caller=r.sha(p/'Bench.dll'),library=r.sha(p/'Tedd.RTree.dll'))
        for hw in ('1','0'):
            for d in ('uniform','clustered'):
                r.run([r.DOTNET,'exec','--fx-version','10.0.13',p/'Bench.dll',r.ROOT/f'retained/fixture-1000-{d}.txt','packed','validate'],
                    f'prefix-keys-validation/workspace-{mode}-{d}-hw{hw}.txt',dict(r.ENV,DOTNET_EnableHWIntrinsic=hw),high_priority=True)
    for mode,p in [('baseline',r.ROOT/'library-specialized'),('prefix',lib)]:
        project=r.ROOT/f'PrefixKeys-allocation-{mode}.csproj'
        out=r.ROOT/f'prefix-keys-allocation-{mode}'
        r.project(project,[r.REPO/'benchmarks/close-gap/ScratchAllocationChecks.cs'],
            f'<Reference Include="Tedd.RTree"><HintPath>{p}/Tedd.RTree.dll</HintPath></Reference>','AllocationChecks')
        r.run([r.DOTNET,'build',project,'-c','Release','--artifacts-path',r.ROOT/f'artifacts-stack-allocation-{mode}',
            '-o',out,'-p:UseSharedCompilation=false'],f'build-prefix-keys-allocation-{mode}.txt')
        r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'AllocationChecks.dll'],f'prefix-keys-allocation-{mode}.txt',
            dict(r.ENV,DOTNET_EnableHWIntrinsic='1'),high_priority=True)
    allocations = {}
    for mode in ('baseline','prefix'):
        raw=(r.REPORT/f'prefix-keys-allocation-{mode}.txt').read_text().split('\nSTDERR:')[0]
        allocations[mode]=json.loads(raw)
    for a,b in zip(allocations['baseline'],allocations['prefix']):
        assert (a['count'],a['workspace']) == (b['count'],b['workspace'])
        n=a['count']
        expected=0
        assert a['bytes_per_build']-b['bytes_per_build']==expected,(a,b,expected)
    r.save('prefix-keys-allocations.json',allocations)
    # Differential prefix, quantization and stable-order oracle, exact source helpers.
    project=r.ROOT/'PrefixEncodingChecks.csproj'
    items=[r.REPO/'benchmarks/close-gap/PrefixEncodingChecks.cs']+[source/p for p in
        ('SmallHilbertPrefix.cs','SmallKeyEncoding.cs','HilbertOrder.cs','PackedKeyEncoding.cs','PackedHilbertOrder.cs','SmallBucketOrder.cs')]
    r.project(project,items,f'<Reference Include="Tedd.RTree"><HintPath>{lib}/Tedd.RTree.dll</HintPath></Reference>','PrefixChecks')
    out=r.ROOT/'prefix-keys-oracle'
    r.run([r.DOTNET,'build',project,'-c','Release','--artifacts-path',r.ROOT/'artifacts-prefix-oracle',
        '-o',out,'-p:UseSharedCompilation=false'],'build-prefix-keys-oracle.txt')
    for hw in ('1','0'):
        r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'PrefixChecks.dll'],f'prefix-keys-oracle-hw{hw}.txt',
            dict(r.ENV,DOTNET_EnableHWIntrinsic=hw),high_priority=True)
    # Diagnostic code only; timings never enter the quiet screen.
    r.run([r.DOTNET,'exec','--fx-version','10.0.13',r.ROOT/'prefix-keys-normalized/Bench.dll',
        r.ROOT/'retained/fixture-1000-uniform.txt','packed'], 'prefix-keys-constructor-code.txt',
        dict(r.ENV,DOTNET_EnableHWIntrinsic='1',DOTNET_JitDisasm='*:.ctor* *Fill* *Encode*',DOTNET_JitDisasmAssemblies='Tedd.RTree'),high_priority=True)
    r.save('prefix-keys-builds.json',dict(identities=identities,baseline=old,
        source={p.name:r.sha(p) for p in source.iterdir() if p.suffix in ('.cs','.csproj')},
        production_sources_unchanged=all(r.sha(r.REPO/'src/Tedd.RTree'/p)==h for p,h in old['original_source'].items()),
        delta='Only small-index Hilbert encoding computes the ten consumed bits; quantization, stable order, allocations, factory and query source remain unchanged.'))
    print('Hilbert prefix passes full/focused/numeric/order/fallback/workspace and unchanged-allocation checks.',flush=True)


def measure():
    builds=json.loads((r.REPORT/'prefix-keys-builds.json').read_text())
    modes=['baseline','prefix','rust','baseline-workspace','prefix-workspace']
    jobs=[dict(block=b,regime=regime,size=1000,distribution=d,mode=m)
        for b in range(3) for regime in ('default','fullopts') for d in ('uniform','clustered') for m in modes]
    assert len(jobs)==60
    random.Random(191111).shuffle(jobs)
    paths={'baseline':r.ROOT/'specialized-normalized','prefix':r.ROOT/'prefix-keys-normalized',
        'baseline-workspace':r.ROOT/'prefix-keys-workspace-baseline','prefix-workspace':r.ROOT/'prefix-keys-workspace-candidate'}
    native=r.ROOT/'retained/native/target/release/packed-worker.exe'
    previous=json.loads((r.REPORT/'specialized-high-default/protocol.json').read_text())
    binaries={m:dict(caller=r.sha(p/'Bench.dll'),library=r.sha(p/'Tedd.RTree.dll')) for m,p in paths.items()}
    assert binaries['baseline']==builds['baseline']['identities']['normalized']
    assert binaries['prefix']==builds['identities']['normalized']
    assert binaries['baseline-workspace']==builds['identities']['workspace']['baseline']
    assert binaries['prefix-workspace']==builds['identities']['workspace']['prefix']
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
    high_rig.measure(PHASE,jobs,command,dict(seed=191111,driver=r.sha(__file__),builds=builds,binaries=binaries,
        runtime='10.0.13',runtime_hashes=runtime_hashes,native=r.sha(native),
        fixtures={p.name:r.sha(p) for p in (r.ROOT/'retained').glob('fixture-1000-*.txt')},
        calibration_us=dict(managed_build=1000000,managed_queries=100000,native_all=100000),
        primary='FullOpts uniform no-workspace construction prefix/baseline <=.95; all default/FullOpts no-workspace/workspace build and complete64-query ratios <=1.05.',
        goal_component='Separately report eight no-workspace construction/query comparisons against static Rust across both distributions/regimes; <=.90 required for each, not a substitute for primary/guards.',
        observer='No target profiler/disassembly or new delay override. Separate-core one-Hz host sampler.',
        warmup='Default managed mixed3s, ordinary PGO; FullOpts exact old calibration with tiering/PGO off.',
        policy='Exactly60 workers, no retries/exclusions/sample expansion or old/new cell splicing. Preserve all prior failures; no universal/all-competitor/adoption claim.',
        host_policy=previous['host_policy'],inference=previous['inference']))


def baseline_code():
    r.run([r.DOTNET,'exec','--fx-version','10.0.13',r.ROOT/'specialized-normalized/Bench.dll',
        r.ROOT/'retained/fixture-1000-uniform.txt','packed'],'prefix-keys-baseline-code.txt',
        dict(r.ENV,DOTNET_EnableHWIntrinsic='1',DOTNET_JitDisasm='*Fill* *Encode*',DOTNET_JitDisasmAssemblies='Tedd.RTree'),
        high_priority=True)


def main():
    k=ctypes.WinDLL('kernel32',use_last_error=True)
    k.CreateMutexW.restype=ctypes.c_void_p;k.WaitForSingleObject.argtypes=[ctypes.c_void_p,ctypes.c_uint]
    k.ReleaseMutex.argtypes=[ctypes.c_void_p];k.CloseHandle.argtypes=[ctypes.c_void_p]
    k.GetCurrentProcess.restype=ctypes.c_void_p;k.SetProcessAffinityMask.argtypes=[ctypes.c_void_p,ctypes.c_size_t]
    lock=k.CreateMutexW(None,False,'Global\\Tedd.RTree.PerformanceHost')
    if k.WaitForSingleObject(lock,1000) not in (0,0x80):raise RuntimeError('Performance host busy')
    try:
        if not k.SetProcessAffinityMask(k.GetCurrentProcess(),4):raise ctypes.WinError(ctypes.get_last_error())
        {'build':build,'measure':measure,'baseline-code':baseline_code}[sys.argv[1]]()
    finally:k.ReleaseMutex(lock);k.CloseHandle(lock)


if __name__=='__main__':main()
