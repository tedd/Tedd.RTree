"""Inspect actual Tier0/Tier1 versions outside every quiet timing window."""
import sys
sys.dont_write_bytecode=True
import ctypes,shutil
import study as r

def main():
    k=ctypes.WinDLL('kernel32',use_last_error=True);k.CreateMutexW.restype=ctypes.c_void_p
    k.WaitForSingleObject.argtypes=[ctypes.c_void_p,ctypes.c_uint];k.ReleaseMutex.argtypes=[ctypes.c_void_p];k.CloseHandle.argtypes=[ctypes.c_void_p]
    k.GetCurrentProcess.restype=ctypes.c_void_p;k.SetProcessAffinityMask.argtypes=[ctypes.c_void_p,ctypes.c_size_t]
    m=k.CreateMutexW(None,False,'Global\\Tedd.RTree.PerformanceHost')
    if k.WaitForSingleObject(m,1000) not in (0,0x80):raise RuntimeError('Performance host busy')
    try:
        if not k.SetProcessAffinityMask(k.GetCurrentProcess(),4):raise ctypes.WinError(ctypes.get_last_error())
        caller_only = len(sys.argv)>1 and sys.argv[1]=='caller'
        tiered = len(sys.argv)==1 or sys.argv[1]!='full'
        phase='timed-caller-diagnostic' if caller_only else 'tiered-diagnostic' if tiered else 'fullopts-diagnostic';dest=r.REPORT/phase;dest.mkdir(exist_ok=False)
        jobs=[('original','uniform'),('proposal','uniform')]+([('proposal','clustered')] if tiered else [])
        if caller_only:jobs=[('proposal','uniform')]
        r.save(f'{phase}/protocol.json',dict(jobs=jobs,driver=r.sha(__file__),purpose='diagnostic only; stdout timings excluded from comparisons',
            runtime='10.0.13',tiering=tiered,pgo=tiered,affinity=4,observer='JitDisasm',warmup_seconds=3 if tiered else None,
            callers={m:dict(caller=r.sha(r.ROOT/f'confirm-normalized-{m}/Bench.dll'),library=r.sha(r.ROOT/f'confirm-normalized-{m}/Tedd.RTree.dll')) for m in ('original','proposal')}))
        shutil.copyfile(__file__,dest/'driver.py.txt')
        env=dict(r.ENV,DOTNET_TieredCompilation='1' if tiered else '0',DOTNET_TieredPGO='1' if tiered else '0',DOTNET_EnableHWIntrinsic='1',
            DOTNET_JitDisasm='*Search* *FindMatches* *b__* *Query* *Run* *Measure*',DOTNET_JitDisasmAssemblies='Tedd.RTree Bench')
        for mode,d in jobs:
            log=f'{phase}/{mode}-{d}.txt'
            r.run([r.DOTNET,'exec','--fx-version','10.0.13',r.ROOT/f'confirm-normalized-{mode}/Bench.dll',
                r.ROOT/f'retained/fixture-1000-{d}.txt','packed']+(['warm'] if tiered else []),log,env)
            assert 'validated=64' in (r.REPORT/log).read_text()
            print('Tiered diagnostic complete:',mode,d,flush=True)
    finally:k.ReleaseMutex(m);k.CloseHandle(m)

if __name__=='__main__':main()
