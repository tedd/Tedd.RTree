"""R33 matched primed-callback precision controls; no library treatment."""
import sys
sys.dont_write_bytecode=True
import ctypes,json,random,shutil
from pathlib import Path
import study as r
import high_rig
from pipeline_protocol import validate_output

PHASE='pipeline-aa-precision'


def measure():
    assert json.loads((r.REPORT/'pipeline-smoke/completed.json').read_text())['workers']==3
    builds=json.loads((r.REPORT/'pipeline-managed-builds.json').read_text())
    native=json.loads((r.REPORT/'pipeline-native-build.json').read_text())
    previous=json.loads((r.REPORT/'specialized-high-default/protocol.json').read_text())
    selection=json.loads((r.REPORT/'aa-core-selection.json').read_text())
    assert selection['selected_affinity']==65536
    baseline=r.ROOT/'pipeline-specialized-normalized'
    assert dict(caller=r.sha(baseline/'Bench.dll'),library=r.sha(baseline/'Tedd.RTree.dll'))=={
        k:builds['identities']['specialized-normalized'][k] for k in ('caller','library')}
    assert r.sha(native['binary'])==native['sha256']
    runtime=Path('C:/Program Files/dotnet/shared/Microsoft.NETCore.App/10.0.13')
    hashes={p:r.sha(runtime/p) for p in ('coreclr.dll','clrjit.dll','System.Private.CoreLib.dll')}
    assert hashes==previous['runtime_hashes']
    fixtures={p.name:r.sha(p) for p in (r.ROOT/'retained').glob('fixture-1000-*.txt')}
    assert fixtures=={p:h for p,h in previous['fixtures'].items() if p.startswith('fixture-1000-')}
    assert all(r.ENV.get(prefix+name) is None for prefix in ('DOTNET_','COMPlus_')
        for name in ('TC_CallCountingDelayMs','TC_DelaySingleProcMultiplier','TC_AggressiveTiering'))
    jobs=[dict(block=b,affinity=mask,regime=regime,size=1000,distribution=d,alias=alias,
        mode='rust' if regime=='native' else 'baseline')
        for b in range(3) for mask in (4,65536) for regime in ('default','fullopts','native')
        for d in ('uniform','clustered') for alias in ('A','B')]
    assert len(jobs)==72
    random.Random(191113).shuffle(jobs)
    def command(job):
        tiered=job['regime']=='default'
        env=dict(r.ENV,DOTNET_TieredCompilation='1' if tiered else '0',DOTNET_TieredPGO='1' if tiered else '0',DOTNET_EnableHWIntrinsic='1')
        fixture=r.ROOT/f'retained/fixture-1000-{job["distribution"]}.txt'
        cmd=[native['binary'],fixture,'static','warm'] if job['mode']=='rust' else [r.DOTNET,'exec','--fx-version','10.0.13',
            baseline/'Bench.dll',fixture,'packed','warm']
        return cmd,env
    for job in jobs:assert command(dict(job,alias='A'))==command(dict(job,alias='B'))
    def validate(job,text,process):
        records=validate_output(text)
        if job['mode']!='rust':
            identity=json.loads(next(x.removeprefix('pipeline-identity:') for x in text.splitlines() if x.startswith('pipeline-identity:')))
            assert identity['pid']==process['after']['pid'] and identity['framework']=='.NET 10.0.13'
            assert identity['tiering']==identity['pgo']==('1' if job['regime']=='default' else '0')
        else:identity=None
        return dict(records=records,identity=identity,primers_excluded_from_rankings=True)
    high_rig.measure(PHASE,jobs,command,dict(seed=191113,driver=r.sha(__file__),
        managed_builds=builds,native_build=native,managed_dependencies={p.name:r.sha(p) for p in baseline.glob('*.dll')},
        runtime='10.0.13',runtime_hashes=hashes,fixtures=fixtures,selection=selection,
        policy_helper=r.sha(r.REPO/'benchmarks/close-gap/pipeline_protocol.py'),
        purpose='New matched primed-callback protocol A/A controls; source libraries unchanged, no ranking or source treatment.',
        equality='A/B exact same absolute executable, arguments, dependencies, inputs, environment, priority and placement. Parent-only labels.',
        primary='For each placement, all12 construction/complete64-query B/A median ratios in [.95,1.05] plus observer<=1% one logical CPU. Report regimes separately.',
        scope='Only1000-entry uniform/clustered fixtures and exact new normalized/native workers in this epoch. No confidence/independence/Tier1/universal precision claim or all-competitor/source adoption.',
        budget='Exactly72 workers, three per label/cell, one shuffled order. No retries/exclusions/sample expansion/core replacement or prior failed gate substitution.',
        calibration_us=dict(priming_all=100000,measured_build=1000000,measured_query_group=300000),
        warmup='Both languages mixed3s, two exact complete callback primer cycles and1250ms settling after each. All15 records retained; formatting deferred until measured cycle completes.',
        observer='Existing1Hz monitor on31, no target profiler/disassembly or delay override. UTC stamps outside final block loops.',
        note='Diagnostic smoke and primer observations never enter medians. New native build retains pinned backend sources/lock/profile; wrapper/code generation is a new identity, not old-baseline substitution.'),validate_output=validate)


def main():
    k=ctypes.WinDLL('kernel32',use_last_error=True)
    k.CreateMutexW.restype=ctypes.c_void_p;k.CreateMutexW.argtypes=[ctypes.c_void_p,ctypes.c_int,ctypes.c_wchar_p]
    k.WaitForSingleObject.argtypes=[ctypes.c_void_p,ctypes.c_uint];k.ReleaseMutex.argtypes=[ctypes.c_void_p];k.CloseHandle.argtypes=[ctypes.c_void_p]
    k.GetCurrentProcess.restype=ctypes.c_void_p;k.SetProcessAffinityMask.argtypes=[ctypes.c_void_p,ctypes.c_size_t]
    lock=k.CreateMutexW(None,False,'Global\\Tedd.RTree.PerformanceHost')
    if not lock:raise ctypes.WinError(ctypes.get_last_error())
    if k.WaitForSingleObject(lock,1000) not in (0,0x80):raise RuntimeError('Performance host busy')
    try:
        if not k.SetProcessAffinityMask(k.GetCurrentProcess(),4):raise ctypes.WinError(ctypes.get_last_error())
        measure()
    finally:
        k.SetProcessAffinityMask(k.GetCurrentProcess(),4);k.ReleaseMutex(lock);k.CloseHandle(lock)


if __name__=='__main__':main()
