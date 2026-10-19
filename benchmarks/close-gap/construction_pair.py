"""Diagnostic only: same-process facade/backend construction and GC contrasts."""
import sys
sys.dont_write_bytecode=True
import ctypes,json,random
import study as r

def main():
    k=ctypes.WinDLL('kernel32',use_last_error=True);k.CreateMutexW.restype=ctypes.c_void_p
    k.WaitForSingleObject.argtypes=[ctypes.c_void_p,ctypes.c_uint];k.ReleaseMutex.argtypes=[ctypes.c_void_p];k.CloseHandle.argtypes=[ctypes.c_void_p]
    k.GetCurrentProcess.restype=ctypes.c_void_p;k.SetProcessAffinityMask.argtypes=[ctypes.c_void_p,ctypes.c_size_t]
    m=k.CreateMutexW(None,False,'Global\\Tedd.RTree.PerformanceHost')
    if k.WaitForSingleObject(m,1000) not in (0,0x80):raise RuntimeError('Performance host busy')
    try:
        if not k.SetProcessAffinityMask(k.GetCurrentProcess(),4):raise ctypes.WinError(ctypes.get_last_error())
        phase='construction-pair';dest=r.REPORT/phase;dest.mkdir(exist_ok=False)
        project=r.ROOT/'ConstructionPair.csproj';out=r.ROOT/'construction-pair'
        r.project(project,[r.REPO/'benchmarks/close-gap/ConstructionPair.cs'],
            f'<Reference Include="Tedd.RTree"><HintPath>{r.ROOT}/library-blocked-local/Tedd.RTree.dll</HintPath></Reference>','ConstructionPair')
        r.run([r.DOTNET,'build',project,'-c','Release','--artifacts-path',r.ROOT/'artifacts-construction-pair','-o',out,
            '-p:UseSharedCompilation=false'],f'{phase}/build.txt')
        jobs=[(p,n,d,g) for p in range(3) for n in (10000,100000) for d in ('uniform','clustered') for g in ('ambient','reset')]
        random.Random(191086).shuffle(jobs)
        r.save(f'{phase}/protocol.json',dict(jobs=jobs,seed=191086,blocks_per_process=12,calibration_ms=100,
            library=r.sha(out/'Tedd.RTree.dll'),caller=r.sha(out/'ConstructionPair.dll'),driver=r.sha(__file__),
            source=r.sha(r.REPO/'benchmarks/close-gap/ConstructionPair.cs'),runtime='10.0.13',tiering=False,pgo=False,
            affinity=4,observer='GC counters per block; no profiler',purpose='diagnostic, not promotion or replacement guard observations',
            interpretation='Compare paired facade/direct ratios and GC counts; reset is a separate diagnostic regime. No independence or PMU claim.'))
        rows=[]
        for i,(p,n,d,g) in enumerate(jobs):
            text=r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'ConstructionPair.dll',r.ROOT/f'retained/fixture-{n}-{d}.txt',g,p],f'{phase}/{i:03d}.txt')
            assert 'validated=construction-pair' in (dest/f'{i:03d}.txt').read_text()
            for line in text.splitlines():rows.append(dict(process=p,size=n,distribution=d,**json.loads(line)))
            r.save(f'{phase}/samples.json',rows);print(f'{phase} {i+1}/{len(jobs)} {n} {d} {g}',flush=True)
    finally:k.ReleaseMutex(m);k.CloseHandle(m)

if __name__=='__main__':main()
