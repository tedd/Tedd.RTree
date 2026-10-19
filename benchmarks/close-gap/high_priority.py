"""R26: user-requested High-priority comparison with bounded host observation."""
import sys
sys.dont_write_bytecode=True
import csv,ctypes,json,random,shutil,subprocess,time
from pathlib import Path
import study as r

PHASE='specialized-high-default'


def main():
    k=ctypes.WinDLL('kernel32',use_last_error=True);k.CreateMutexW.restype=ctypes.c_void_p
    k.WaitForSingleObject.argtypes=[ctypes.c_void_p,ctypes.c_uint];k.ReleaseMutex.argtypes=[ctypes.c_void_p];k.CloseHandle.argtypes=[ctypes.c_void_p]
    k.GetCurrentProcess.restype=ctypes.c_void_p;k.SetProcessAffinityMask.argtypes=[ctypes.c_void_p,ctypes.c_size_t]
    lock=k.CreateMutexW(None,False,'Global\\Tedd.RTree.PerformanceHost')
    if k.WaitForSingleObject(lock,1000) not in (0,0x80):raise RuntimeError('Performance host busy')
    monitor=None
    try:
        if not k.SetProcessAffinityMask(k.GetCurrentProcess(),4):raise ctypes.WinError(ctypes.get_last_error())
        dest=r.REPORT/PHASE;dest.mkdir(exist_ok=False)
        host=r.ROOT/f'host-{PHASE}'
        monitor=subprocess.Popen([sys.executable,str(r.REPO/'benchmarks/close-gap/host_monitor.py'),str(host),'1800'],
            cwd=r.ROOT,env=r.ENV,stdout=subprocess.PIPE,stderr=subprocess.PIPE,creationflags=subprocess.CREATE_NO_WINDOW)
        with (r.REPORT/'launches.jsonl').open('a',encoding='utf8') as f:
            f.write(json.dumps(dict(pid=monitor.pid,launch_ns=time.time_ns(),command=['host_monitor.py',str(host),'1800'],log=f'{PHASE}/host-monitor.txt',requested_priority='BelowNormal/monitor'))+'\n')
        deadline=time.monotonic()+30
        while not (host/'ready').exists():
            if monitor.poll() is not None:raise RuntimeError(('Host monitor exited before ready',monitor.communicate()))
            if time.monotonic()>deadline:raise RuntimeError('Host monitor readiness timeout; no benchmark started')
            time.sleep(.1)
        identity=json.loads((host/'identity.json').read_text())
        assert identity['target_core']['logical']==[2,3] and identity['monitor_logical'] not in (2,3)
        modes=['original','r21','specialized','rust']
        jobs=[(b,n,d,m) for b in range(3) for n in (1000,10000,100000) for d in ('uniform','clustered') for m in modes]
        random.Random(191106).shuffle(jobs)
        paths={'original':r.ROOT/'goal-normalized-original','r21':r.ROOT/'goal-normalized-candidate','specialized':r.ROOT/'specialized-normalized'}
        native=r.ROOT/'retained/native/target/release/packed-worker.exe'
        runtime=Path('C:/Program Files/dotnet/shared/Microsoft.NETCore.App/10.0.13')
        r.save(f'{PHASE}/protocol.json',dict(jobs=jobs,seed=191106,driver=r.sha(__file__),common_driver=r.sha(r.REPO/'benchmarks/close-gap/study.py'),
            host_observer=r.sha(r.REPO/'benchmarks/close-gap/host_monitor.py'),host_identity=identity,
            binaries={m:dict(caller=r.sha(p/'Bench.dll'),library=r.sha(p/'Tedd.RTree.dll')) for m,p in paths.items()},native=r.sha(native),
            specialized_build=json.loads((r.REPORT/'specialized-builds.json').read_text()),
            runtime='10.0.13',runtime_hashes={p:r.sha(runtime/p) for p in ('coreclr.dll','clrjit.dll','System.Private.CoreLib.dll')},
            priority='High at creation, actual OS class0x80/affinity4 checked before and after every worker',
            affinity=4,tiering=True,pgo=True,hardware_intrinsics='1',warmup_seconds=3,
            observer='No target profiler/disassembly. One-Hz host logical-CPU/memory/disk counters on separate physical core; process inventories only before/after entire window.',
            calibration_us=dict(managed_build=1000000,managed_queries=100000,retained_native_all=100000),
            primary='Specialized all12 static Rust build/complete-query medians <=.90x Rust; all specialized/original whole-operation ratios <=1.10; all small specialized/R21 build/query ratios <=1.05.',
            host_policy='Retain all observations. Report SMT-sibling sampled busy >10%, available-memory <10%, overlap/coverage and observer CPU. No posthoc exclusions, host-cost subtraction, or old-epoch cell replacement. Aggregate monitor CPU >1% of one logical marks host-observer quality failed; data still retained.',
            inference='Descriptive fixed-budget comparison. High priority reduces scheduling competition, not SMT/cache/bandwidth/frequency contention. No hardware-causal or independent/statistical claim.',
            power_scheme='Read-only powercfg reported High performance8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c; no setting changed',
            fixtures={p.name:r.sha(p) for p in (r.ROOT/'retained').glob('fixture-*.txt')}))
        shutil.copyfile(__file__,dest/'driver.py.txt')
        print('Host observer ready on logical CPU31; starting72 High-priority matched workers.',flush=True)
        samples=[]
        env=dict(r.ENV,DOTNET_TieredCompilation='1',DOTNET_TieredPGO='1',DOTNET_EnableHWIntrinsic='1')
        for i,(b,n,d,m) in enumerate(jobs):
            if monitor.poll() is not None:raise RuntimeError('Host observer ended early; do not restart or replace observations')
            fixture=r.ROOT/f'retained/fixture-{n}-{d}.txt'
            cmd=[native,fixture,'static'] if m=='rust' else [r.DOTNET,'exec','--fx-version','10.0.13',paths[m]/'Bench.dll',fixture,'packed','warm']
            log=f'{PHASE}/{i:03d}.txt'
            out=r.run(cmd,log,env,high_priority=True)
            meta=json.loads((r.REPORT/(log+'.process.json')).read_text())
            assert meta['before']['affinity']==4 and meta['after']['affinity']==4
            text=(r.REPORT/log).read_text();assert 'validated=64' in text
            if m!='rust':assert 'validated-groups=4' in text
            for op,us,reps,alloc in csv.reader(out.splitlines()):
                samples.append(dict(block=b,size=n,distribution=d,mode=m,operation=op,us=float(us),repetitions=int(reps),allocated=None if alloc=='NA' else float(alloc),log=log))
            r.save(f'{PHASE}/samples.json',samples)
            print(f'High-priority {i+1}/{len(jobs)} {m} {n} {d}',flush=True)
        r.summarize(PHASE,samples,modes,3)
    finally:
        if monitor is not None:
            # Stop only the owned monitor, preserve and verify its terminal result.
            host=r.ROOT/f'host-{PHASE}'
            if host.exists():(host/'stop').write_text('stop',encoding='ascii')
            try:out,err=monitor.communicate(timeout=30)
            except subprocess.TimeoutExpired:
                monitor.kill();monitor.wait();raise RuntimeError('Owned monitor shutdown timed out; coverage incomplete')
            dest=r.REPORT/PHASE
            (dest/'host-monitor.txt').write_bytes(out+b'\nSTDERR:\n'+err)
            if host.exists():
                target=dest/'host-load';target.mkdir(exist_ok=False)
                for p in host.iterdir():
                    if p.is_file():shutil.copyfile(p,target/p.name)
            if monitor.returncode!=0:raise RuntimeError(('Owned monitor failed',monitor.returncode))
        k.ReleaseMutex(lock);k.CloseHandle(lock)


if __name__=='__main__':main()
