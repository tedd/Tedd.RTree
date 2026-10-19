"""Fresh-build confirmation of the frozen R15 source, with explicit caller regimes."""
import sys
sys.dont_write_bytecode=True
import csv,ctypes,json,random,shutil
from pathlib import Path
import study as r

def build():
    r.build_library('confirm-original');r.check_library('confirm-original')
    name='confirm-proposal';source=r.ROOT/f'source-{name}';source.mkdir()
    for p in (r.ROOT/'source-blocked-output').iterdir():
        if p.suffix in ('.cs','.csproj'):shutil.copyfile(p,source/p.name)
    r.run([r.DOTNET,'build',source/'Tedd.RTree.csproj','-c','Release','--artifacts-path',r.ROOT/f'artifacts-lib-{name}',
        '-o',r.ROOT/f'library-{name}','-p:UseSharedCompilation=false'],f'build-{name}.txt')
    r.check_library(name)
    identities={}
    for consumer in ('normalized','legacy'):
        text=(r.ROOT/('Caller-old.cs' if consumer=='normalized' else 'ComparisonWorker.cs')).read_text()
        # Longer managed build blocks address the independently observed construction spread.
        assert text.count('while (Run() < 100)')==1
        text=text.replace('while (Run() < 100)','while (Run() < (name == "build" ? 1000 : 100))',1)
        marker='object? buildSink = null;'
        assert text.count(marker)==1
        text=text.replace(marker,marker+'''
if (args.Length > 2 && args[2] == "warm")
{
    var warmup = Stopwatch.StartNew();
    while (warmup.Elapsed.TotalSeconds < 3)
    {
        buildSink = index.Build();
        for (int q = 0; q < queries.Length; q++) sink ^= index.Query(q);
    }
}
''',1)
        worker=r.ROOT/f'Confirm-{consumer}.cs';worker.write_text(text,encoding='utf8')
        refs=''.join(f'<Reference Include="{p.stem}"><HintPath>{p}</HintPath></Reference>' for p in (r.ROOT/'comparison-caller').glob('*.dll')
            if p.name not in ('Bench.dll','Tedd.RTree.dll'))
        refs+=f'<Reference Include="Tedd.RTree"><HintPath>{r.ROOT}/library-confirm-original/Tedd.RTree.dll</HintPath></Reference>'
        project=r.ROOT/f'Confirm-{consumer}.csproj';out=r.ROOT/f'confirm-{consumer}-original'
        items=[worker,r.REPO/'benchmarks/mutable-packed/NativeBench.cs']
        if consumer=='normalized':items.append(r.ROOT/'Checksum-old.cs')
        r.project(project,items,refs)
        r.run([r.DOTNET,'build',project,'-c','Release','--artifacts-path',r.ROOT/f'artifacts-confirm-{consumer}',
            '-o',out,'-p:UseSharedCompilation=false'],f'build-confirm-{consumer}.txt')
        shutil.copyfile(r.ROOT/'library-confirm-original/Tedd.RTree.dll',out/'Tedd.RTree.dll')
        candidate=r.ROOT/f'confirm-{consumer}-proposal';shutil.copytree(out,candidate)
        shutil.copyfile(r.ROOT/'library-confirm-proposal/Tedd.RTree.dll',candidate/'Tedd.RTree.dll')
        identities[consumer]={}
        for mode,p in (('original',out),('proposal',candidate)):
            identities[consumer][mode]=dict(caller=r.sha(p/'Bench.dll'),library=r.sha(p/'Tedd.RTree.dll'))
            for hw in ('1','0'):
                for n in (1000,10000,100000):
                    for d in ('uniform','clustered'):
                        log=f'confirm-validation/{consumer}-{mode}-{n}-{d}-hw{hw}.txt'
                        r.run([r.DOTNET,'exec','--fx-version','10.0.13',p/'Bench.dll',r.ROOT/f'retained/fixture-{n}-{d}.txt','packed','validate'],
                            log,dict(r.ENV,DOTNET_EnableHWIntrinsic=hw))
                        assert 'validated=64' in (r.REPORT/log).read_text()
    r.save('confirmation-builds.json',dict(identities=identities,selection='R15 tentative, exploratory timing confounded; clean confirmation required',
        source={p.name:r.sha(p) for p in source.iterdir() if p.suffix in ('.cs','.csproj')},
        original_source={p.name:r.sha(p) for p in (r.ROOT/'source-confirm-original').iterdir() if p.suffix in ('.cs','.csproj')}))
    print('Fresh baseline/proposal and both consumers built; full and caller hardware/fallback checks pass.',flush=True)

def measure(phase):
    settings={
        'confirmation':(5,191089,'normalized',False,'1',['original','proposal','rust']),
        'tiered':(3,191090,'normalized',True,'1',['original','proposal','rust']),
        'fallback':(3,191091,'normalized',False,'0',['original','proposal']),
        'legacy':(3,191092,'legacy',False,'1',['original','proposal','rust'])}
    blocks,seed,consumer,warm,hw,modes=settings[phase]
    dest=r.REPORT/phase;dest.mkdir(exist_ok=False)
    jobs=[(b,n,d,m) for b in range(blocks) for n in (1000,10000,100000) for d in ('uniform','clustered') for m in modes]
    random.Random(seed).shuffle(jobs)
    native=r.ROOT/'retained/native/target/release/packed-worker.exe'
    paths={m:r.ROOT/f'confirm-{consumer}-{m}' for m in modes if m!='rust'}
    env=dict(r.ENV,DOTNET_EnableHWIntrinsic=hw,DOTNET_TieredCompilation='1' if warm else '0',DOTNET_TieredPGO='1' if warm else '0')
    runtime=Path('C:/Program Files/dotnet/shared/Microsoft.NETCore.App/10.0.13')
    protocol=dict(jobs=jobs,seed=seed,driver=r.sha(__file__),builds=json.loads((r.REPORT/'confirmation-builds.json').read_text()),
        native=r.sha(native),runtime='10.0.13',runtime_hashes={n:r.sha(runtime/n) for n in ('coreclr.dll','clrjit.dll','System.Private.CoreLib.dll')},
        affinity=4,consumer=consumer,tiering=warm,pgo=warm,hardware_intrinsics=hw,warmup_seconds=3 if warm else None,observer='none',
        calibration_us=dict(managed_build=1000000,managed_queries=100000,retained_native_all=100000),
        fixtures={p.name:r.sha(p) for p in (r.ROOT/'retained').glob('fixture-*.txt')},
        gates='>=10% lower small builds and uniform queries vs original; every original guard <=1.10; all twelve static Rust cells and >=10% margin reported separately. Tiered/fallback guards <=1.10, legacy separately disclosed. No significance/independence inference.')
    r.save(f'{phase}/protocol.json',protocol);shutil.copyfile(__file__,dest/'driver.py.txt');samples=[]
    for i,(b,n,d,m) in enumerate(jobs):
        fixture=r.ROOT/f'retained/fixture-{n}-{d}.txt'
        cmd=[native,fixture,'static'] if m=='rust' else [r.DOTNET,'exec','--fx-version','10.0.13',paths[m]/'Bench.dll',fixture,'packed']+(['warm'] if warm else [])
        out=r.run(cmd,f'{phase}/{i:03d}.txt',env)
        assert 'validated=64' in (dest/f'{i:03d}.txt').read_text()
        for op,us,reps,alloc in csv.reader(out.splitlines()):
            samples.append(dict(block=b,size=n,distribution=d,mode=m,operation=op,us=float(us),repetitions=int(reps),allocated=None if alloc=='NA' else float(alloc)))
        r.save(f'{phase}/samples.json',samples);print(f'{phase} {i+1}/{len(jobs)} {m} {n} {d}',flush=True)
    r.summarize(phase,samples,modes,blocks)

def main():
    k=ctypes.WinDLL('kernel32',use_last_error=True);k.CreateMutexW.restype=ctypes.c_void_p
    k.WaitForSingleObject.argtypes=[ctypes.c_void_p,ctypes.c_uint];k.ReleaseMutex.argtypes=[ctypes.c_void_p];k.CloseHandle.argtypes=[ctypes.c_void_p]
    k.GetCurrentProcess.restype=ctypes.c_void_p;k.SetProcessAffinityMask.argtypes=[ctypes.c_void_p,ctypes.c_size_t]
    m=k.CreateMutexW(None,False,'Global\\Tedd.RTree.PerformanceHost')
    if k.WaitForSingleObject(m,1000) not in (0,0x80):raise RuntimeError('Performance host busy')
    try:
        if not k.SetProcessAffinityMask(k.GetCurrentProcess(),4):raise ctypes.WinError(ctypes.get_last_error())
        if sys.argv[1]=='build':build()
        else:measure(sys.argv[1])
    finally:k.ReleaseMutex(m);k.CloseHandle(m)

if __name__=='__main__':main()
