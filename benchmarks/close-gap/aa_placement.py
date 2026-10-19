"""R32: identical-binary controls with fixed original/preselected CPU placements."""
import sys
sys.dont_write_bytecode=True
import ctypes,json,random,shutil
from pathlib import Path
import study as r
import high_rig

PHASE='aa-placement-precision'


def identities():
    selection=json.loads((r.REPORT/'aa-core-selection.json').read_text())
    assert selection['selected_logical']==16 and selection['selected_affinity']==65536
    root=r.REPORT/selection['source_phase']/'host-load'
    assert r.sha(root/'samples.jsonl')==selection['source_samples_sha256']
    assert r.sha(root/'identity.json')==selection['topology_identity_sha256']
    previous=json.loads((r.REPORT/'specialized-high-default/protocol.json').read_text())
    baseline=r.ROOT/'specialized-normalized'
    build=json.loads((r.REPORT/'specialized-builds.json').read_text())
    managed=dict(caller=r.sha(baseline/'Bench.dll'),library=r.sha(baseline/'Tedd.RTree.dll'))
    assert managed==build['identities']['normalized']
    native=r.ROOT/'retained/native/target/release/packed-worker.exe'
    assert r.sha(native)==previous['native']
    runtime=Path('C:/Program Files/dotnet/shared/Microsoft.NETCore.App/10.0.13')
    hashes={p:r.sha(runtime/p) for p in ('coreclr.dll','clrjit.dll','System.Private.CoreLib.dll')}
    assert hashes==previous['runtime_hashes']
    fixtures={p.name:r.sha(p) for p in (r.ROOT/'retained').glob('fixture-1000-*.txt')}
    assert fixtures=={p:h for p,h in previous['fixtures'].items() if p.startswith('fixture-1000-')}
    assert all(r.ENV.get(prefix+name) is None for prefix in ('DOTNET_','COMPlus_')
        for name in ('TC_CallCountingDelayMs','TC_DelaySingleProcMultiplier','TC_AggressiveTiering'))
    return dict(selection=selection,managed=managed,managed_dependencies={p.name:r.sha(p) for p in baseline.glob('*.dll')},
        native=r.sha(native),runtime='10.0.13',runtime_hashes=hashes,fixtures=fixtures),baseline,native


def pilot(k):
    phase='aa-placement-pilot'
    assert not (r.REPORT/phase).exists()
    meta,baseline,native=identities()
    r.save(f'{phase}/protocol.json',dict(meta,driver=r.sha(__file__),workers=2,diagnostic_only=True,
        purpose='Verify owned .NET/native High creation and affinity65536 before main72-worker budget. Pilot timings excluded.'))
    if not k.SetProcessAffinityMask(k.GetCurrentProcess(),65536):raise ctypes.WinError(ctypes.get_last_error())
    fixture=r.ROOT/'retained/fixture-1000-uniform.txt'
    for name,cmd in [('managed',[r.DOTNET,'exec','--fx-version','10.0.13',baseline/'Bench.dll',fixture,'packed','validate']),
                     ('native',[native,fixture,'static'])]:
        log=f'{phase}/{name}.txt'
        r.run(cmd,log,r.ENV,high_priority=True)
        p=json.loads((r.REPORT/(log+'.process.json')).read_text())
        assert p['before']['affinity']==p['after']['affinity']==65536
        assert 'validated=64' in (r.REPORT/log).read_text()
    r.save(f'{phase}/completed.json',dict(workers=2,affinity=65536,priority_class=128))
    print('A/A placement pilot: managed/native High and affinity65536 verified, exact outputs pass.',flush=True)


def measure():
    assert json.loads((r.REPORT/'aa-placement-pilot/completed.json').read_text())['workers']==2
    meta,baseline,native=identities()
    jobs=[dict(block=b,affinity=mask,regime=regime,size=1000,distribution=d,alias=alias,
               mode='rust' if regime=='native' else 'baseline')
        for b in range(3) for mask in (4,65536) for regime in ('default','fullopts','native')
        for d in ('uniform','clustered') for alias in ('A','B')]
    assert len(jobs)==72
    random.Random(191112).shuffle(jobs)
    def command(job):
        warm=job['regime']=='default'
        env=dict(r.ENV,DOTNET_TieredCompilation='1' if warm else '0',DOTNET_TieredPGO='1' if warm else '0',DOTNET_EnableHWIntrinsic='1')
        fixture=r.ROOT/f'retained/fixture-1000-{job["distribution"]}.txt'
        cmd=[native,fixture,'static'] if job['mode']=='rust' else [r.DOTNET,'exec','--fx-version','10.0.13',
            baseline/'Bench.dll',fixture,'packed']+(['warm'] if warm else [])
        return cmd,env
    for mask in (4,65536):
        for regime in ('default','fullopts','native'):
            for d in ('uniform','clustered'):
                a=dict(affinity=mask,regime=regime,distribution=d,mode='rust' if regime=='native' else 'baseline',alias='A')
                assert command(a)==command(dict(a,alias='B'))
    protocol=dict(meta,seed=191112,driver=r.sha(__file__),starting_commit='3cd6cab',
        purpose='Identical-binary A/A precision gate; no source treatment or library ranking.',
        equality='A/B exact same absolute executable/dependencies/input/arguments/environment/priority/placement; label is parent-side metadata only.',
        primary='For each placement, every12 build/complete64-query B/A median ratios in [.95,1.05], plus observer<=1% one logical CPU. Regimes separately reported.',
        scope='Only1000-entry uniform/clustered fixtures and exact retained normalized baseline/native binaries in this epoch. Not confidence intervals, independence, universal precision, observed Tier1 or complete competitor confirmation.',
        budget='Exactly72 workers, three per label/cell, shared shuffled order; no retries, exclusions, sample expansion or new core selection after results.',
        calibration_us=dict(managed_build=1000000,managed_queries=100000,native_all=100000),
        warmup='Default: original3s managed mixed warmup and ordinary PGO. Fullopts: exact retained calibration with tiering/PGO off. Native unchanged.',
        observer='No target profiler/disassembly/delay override. Existing1Hz monitor on logical31; both targets disjoint physical cores. Per-worker exposure derives from actual affinity mask.',
        host_policy='Retain every observation; report sibling>10% busy, available physical memory<10%, coverage/gaps and monitor CPU. No subtraction or causal attribution from overlap.',
        inference='Passing descriptive controls only permits further qualified comparisons in this scope; no source win or previous failed guard is repaired. Failure does not select replacement cores.')
    high_rig.measure(PHASE,jobs,command,protocol)


def main():
    k=ctypes.WinDLL('kernel32',use_last_error=True)
    k.CreateMutexW.restype=ctypes.c_void_p;k.CreateMutexW.argtypes=[ctypes.c_void_p,ctypes.c_int,ctypes.c_wchar_p]
    k.WaitForSingleObject.argtypes=[ctypes.c_void_p,ctypes.c_uint]
    k.ReleaseMutex.argtypes=[ctypes.c_void_p];k.CloseHandle.argtypes=[ctypes.c_void_p]
    k.GetCurrentProcess.restype=ctypes.c_void_p;k.SetProcessAffinityMask.argtypes=[ctypes.c_void_p,ctypes.c_size_t]
    lock=k.CreateMutexW(None,False,'Global\\Tedd.RTree.PerformanceHost')
    if not lock:raise ctypes.WinError(ctypes.get_last_error())
    if k.WaitForSingleObject(lock,1000) not in (0,0x80):
        k.CloseHandle(lock);raise RuntimeError('Performance host busy')
    try:
        if not k.SetProcessAffinityMask(k.GetCurrentProcess(),4):raise ctypes.WinError(ctypes.get_last_error())
        if sys.argv[1]=='pilot':pilot(k)
        elif sys.argv[1]=='measure':measure()
        else:raise ValueError(sys.argv[1])
    finally:
        k.SetProcessAffinityMask(k.GetCurrentProcess(),4)
        k.ReleaseMutex(lock);k.CloseHandle(lock)


if __name__=='__main__':main()
