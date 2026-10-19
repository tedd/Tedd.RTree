"""Verify user-requested High priority on owned .NET/native workers; no ranking."""
import sys
sys.dont_write_bytecode=True
import ctypes,json
import study as r


def main():
    k=ctypes.WinDLL('kernel32',use_last_error=True);k.CreateMutexW.restype=ctypes.c_void_p
    k.WaitForSingleObject.argtypes=[ctypes.c_void_p,ctypes.c_uint];k.ReleaseMutex.argtypes=[ctypes.c_void_p];k.CloseHandle.argtypes=[ctypes.c_void_p]
    k.GetCurrentProcess.restype=ctypes.c_void_p;k.SetProcessAffinityMask.argtypes=[ctypes.c_void_p,ctypes.c_size_t]
    lock=k.CreateMutexW(None,False,'Global\\Tedd.RTree.PerformanceHost')
    if k.WaitForSingleObject(lock,1000) not in (0,0x80):raise RuntimeError('Performance host busy')
    try:
        if not k.SetProcessAffinityMask(k.GetCurrentProcess(),4):raise ctypes.WinError(ctypes.get_last_error())
        phase='priority-pilot';(r.REPORT/phase).mkdir(exist_ok=False)
        fixture=r.ROOT/'retained/fixture-1000-uniform.txt'
        jobs=[('factory-selection',[r.DOTNET,'exec','--fx-version','10.0.13',r.ROOT/'specialized-selection-checks/SpecializedChecks.dll']),
              ('original-validation',[r.DOTNET,'exec','--fx-version','10.0.13',r.ROOT/'goal-normalized-original/Bench.dll',fixture,'packed','validate']),
              ('specialized-validation',[r.DOTNET,'exec','--fx-version','10.0.13',r.ROOT/'specialized-normalized/Bench.dll',fixture,'packed','validate']),
              ('native-diagnostic',[r.ROOT/'retained/native/target/release/packed-worker.exe',fixture,'static'])]
        r.save(f'{phase}/protocol.json',dict(jobs=[x[0] for x in jobs],driver=r.sha(__file__),common_driver=r.sha(r.REPO/'benchmarks/close-gap/study.py'),
            purpose='High priority creation and actual OS priority/affinity identity verification; native stdout timings excluded from rankings.',
            priority='High',affinity=4,runtime='10.0.13',production_source_changed=False))
        for label,cmd in jobs:
            r.run(cmd,f'{phase}/{label}.txt',dict(r.ENV,DOTNET_EnableHWIntrinsic='1'),high_priority=True)
            meta=json.loads((r.REPORT/f'{phase}/{label}.txt.process.json').read_text())
            assert meta['before']['affinity']==4 and meta['after']['affinity']==4
            print(label,'priority=',hex(meta['after']['priority_class']),'affinity=',meta['after']['affinity'],flush=True)
    finally:k.ReleaseMutex(lock);k.CloseHandle(lock)


if __name__=='__main__':main()
