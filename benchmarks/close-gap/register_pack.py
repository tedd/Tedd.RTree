"""Avoid scalar-store/wide-reload temporaries when forming constructor vectors."""
import sys
sys.dont_write_bytecode=True
import csv,ctypes,json,random,shutil
import study as r

SOURCES={'shortreg':'blocked-short','floatreg':'single-store'}

def build():
    records={}
    for mode,parent in SOURCES.items():
        source=r.ROOT/f'source-{mode}';shutil.copytree(r.ROOT/f'source-{parent}',source)
        text=(source/'PackedRTree.cs').read_text()
        old='Vector256.LoadUnsafe(ref Unsafe.As<Rectangle, double>(ref box))'
        assert text.count(old)==2
        text=text.replace(old,'Vector256.Create(box.MinX, box.MinY, box.MaxX, box.MaxY)')
        (source/'PackedRTree.cs').write_text(text,encoding='utf8');(r.REPORT/f'{mode}-PackedRTree.cs').write_text(text,encoding='utf8')
        r.run([r.DOTNET,'build',source/'Tedd.RTree.csproj','-c','Release','--artifacts-path',r.ROOT/f'artifacts-lib-{mode}',
            '-o',r.ROOT/f'library-{mode}','-p:UseSharedCompilation=false'],f'build-{mode}.txt')
        r.check_library(mode)
        helpers=[('short-precision-checks','ShortPrecisionChecks')] if mode=='shortreg' else [('single-precision-checks','SinglePrecisionChecks'),('single-migration-checks','SingleMigrationChecks')]
        for helper,assembly in helpers:
            out=r.ROOT/f'{helper}-{mode}';shutil.copytree(r.ROOT/helper,out)
            shutil.copyfile(r.ROOT/f'library-{mode}/Tedd.RTree.dll',out/'Tedd.RTree.dll')
            for hw in ('1','0'):
                r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/f'{assembly}.dll'],f'{mode}-{helper}-hw{hw}.txt',dict(r.ENV,DOTNET_EnableHWIntrinsic=hw))
        out=r.ROOT/f'register-caller-{mode}';shutil.copytree(r.ROOT/'caller-tiering-unchanged',out)
        shutil.copyfile(r.ROOT/f'library-{mode}/Tedd.RTree.dll',out/'Tedd.RTree.dll')
        for hw in ('1','0'):
            for d in ('uniform','clustered'):
                r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',r.ROOT/f'retained/fixture-1000-{d}.txt','packed','validate'],
                    f'register-validation/{mode}-{d}-hw{hw}.txt',dict(r.ENV,DOTNET_EnableHWIntrinsic=hw))
        r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',r.ROOT/'retained/fixture-1000-uniform.txt','packed','warm'],
            f'jit-register-{mode}.txt',dict(r.ENV,DOTNET_TieredCompilation='1',DOTNET_TieredPGO='1',DOTNET_EnableHWIntrinsic='1',
                DOTNET_JitDisasm='*PackedRTree*:.ctor *Store* *TryStoreSingle*',DOTNET_JitDisasmAssemblies='Tedd.RTree'))
        records[mode]=dict(source=r.sha(source/'PackedRTree.cs'),library=r.sha(out/'Tedd.RTree.dll'),caller=r.sha(out/'Bench.dll'))
        r.save('register-builds.json',records);print('Register-formed vector source built and validated:',mode,flush=True)

def measure():
    phase='register-pack';dest=r.REPORT/phase;dest.mkdir(exist_ok=False)
    modes=['control','short','shortreg','float','floatreg','rust'];jobs=[(b,1000,d,m) for b in range(3) for d in ('uniform','clustered') for m in modes]
    random.Random(191097).shuffle(jobs);native=r.ROOT/'retained/native/target/release/packed-worker.exe'
    paths={'control':r.ROOT/'single-caller-control','short':r.ROOT/'short-caller','float':r.ROOT/'single-refine-store',
        **{m:r.ROOT/f'register-caller-{m}' for m in SOURCES}}
    r.save(f'{phase}/protocol.json',dict(jobs=jobs,seed=191097,driver=r.sha(__file__),builds=json.loads((r.REPORT/'register-builds.json').read_text()),
        binaries={m:dict(caller=r.sha(p/'Bench.dll'),library=r.sha(p/'Tedd.RTree.dll')) for m,p in paths.items()},native=r.sha(native),
        runtime='10.0.13',tiering=True,pgo=True,affinity=4,observer='none',warmup_seconds=3,
        calibration_us=dict(managed_build=1000000,managed_queries=100000,native_all=100000),purpose='prespecified constructor mechanism screen, not full-matrix confirmation'))
    shutil.copyfile(__file__,dest/'driver.py.txt');samples=[]
    env=dict(r.ENV,DOTNET_TieredCompilation='1',DOTNET_TieredPGO='1',DOTNET_EnableHWIntrinsic='1')
    for i,(b,n,d,m) in enumerate(jobs):
        fixture=r.ROOT/f'retained/fixture-{n}-{d}.txt'
        cmd=[native,fixture,'static'] if m=='rust' else [r.DOTNET,'exec','--fx-version','10.0.13',paths[m]/'Bench.dll',fixture,'packed','warm']
        out=r.run(cmd,f'{phase}/{i:03d}.txt',env);log=(dest/f'{i:03d}.txt').read_text();assert 'validated=64' in log
        if m!='rust':assert 'validated-groups=4' in log
        for op,us,reps,alloc in csv.reader(out.splitlines()):
            samples.append(dict(block=b,size=n,distribution=d,mode=m,operation=op,us=float(us),repetitions=int(reps),allocated=None if alloc=='NA' else float(alloc)))
        r.save(f'{phase}/samples.json',samples);print(f'{phase} {i+1}/{len(jobs)} {m} {d}',flush=True)
    import statistics
    rows=[]
    for d in ('uniform','clustered'):
        for m in modes:
            for op in ('build','queries'):
                values=[sum(s['us'] for s in samples if s['block']==b and s['distribution']==d and s['mode']==m and
                    (s['operation'].startswith('query') if op=='queries' else s['operation']==op)) for b in range(3)]
                rows.append(dict(size=1000,distribution=d,mode=m,operation=op,median_us=statistics.median(values),min_us=min(values),max_us=max(values),count=3))
    r.save(f'{phase}/summary.json',rows)

def main():
    k=ctypes.WinDLL('kernel32',use_last_error=True);k.CreateMutexW.restype=ctypes.c_void_p
    k.WaitForSingleObject.argtypes=[ctypes.c_void_p,ctypes.c_uint];k.ReleaseMutex.argtypes=[ctypes.c_void_p];k.CloseHandle.argtypes=[ctypes.c_void_p]
    k.GetCurrentProcess.restype=ctypes.c_void_p;k.SetProcessAffinityMask.argtypes=[ctypes.c_void_p,ctypes.c_size_t]
    m=k.CreateMutexW(None,False,'Global\\Tedd.RTree.PerformanceHost')
    if k.WaitForSingleObject(m,1000) not in (0,0x80):raise RuntimeError('Performance host busy')
    try:
        if not k.SetProcessAffinityMask(k.GetCurrentProcess(),4):raise ctypes.WinError(ctypes.get_last_error())
        if sys.argv[1]=='build':build()
        elif sys.argv[1]=='measure':measure()
        else:raise ValueError(sys.argv[1])
    finally:k.ReleaseMutex(m);k.CloseHandle(m)

if __name__=='__main__':main()
