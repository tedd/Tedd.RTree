"""Fresh full-goal confirmation; preserves the failed R21 mechanism threshold."""
import sys
sys.dont_write_bytecode=True
import csv,ctypes,json,random,shutil
from pathlib import Path
import study as r

def build():
    r.build_library('goal-original');r.check_library('goal-original')
    source=r.ROOT/'source-goal-candidate';source.mkdir()
    for p in (r.ROOT/'source-short-native-bounds').iterdir():
        if p.suffix in ('.cs','.csproj'):shutil.copyfile(p,source/p.name)
    r.run([r.DOTNET,'build',source/'Tedd.RTree.csproj','-c','Release','--artifacts-path',r.ROOT/'artifacts-lib-goal-candidate',
        '-o',r.ROOT/'library-goal-candidate','-p:UseSharedCompilation=false'],'build-goal-candidate.txt')
    r.check_library('goal-candidate')
    focused=r.ROOT/'goal-short-checks';shutil.copytree(r.ROOT/'short-precision-checks',focused)
    shutil.copyfile(r.ROOT/'library-goal-candidate/Tedd.RTree.dll',focused/'Tedd.RTree.dll')
    for hw in ('1','0'):
        r.run([r.DOTNET,'exec','--fx-version','10.0.13',focused/'ShortPrecisionChecks.dll'],f'goal-precision-hw{hw}.txt',dict(r.ENV,DOTNET_EnableHWIntrinsic=hw))
    identities={}
    for consumer in ('normalized','legacy'):
        text=(r.ROOT/'CallerTiering-unchanged.cs').read_text()
        if consumer=='legacy':
            assert text.count('return Checksum.Vector(result);')==1
            text=text.replace('return Checksum.Vector(result);','long sum=0;foreach(int id in result)sum+=id+1;return sum;',1)
        worker=r.ROOT/f'Goal-{consumer}.cs';worker.write_text(text,encoding='utf8')
        (r.REPORT/f'Goal-{consumer}.cs').write_text(text,encoding='utf8')
        refs=''.join(f'<Reference Include="{p.stem}"><HintPath>{p}</HintPath></Reference>' for p in (r.ROOT/'comparison-caller').glob('*.dll') if p.name not in ('Bench.dll','Tedd.RTree.dll'))
        refs+=f'<Reference Include="Tedd.RTree"><HintPath>{r.ROOT}/library-goal-original/Tedd.RTree.dll</HintPath></Reference>'
        project=r.ROOT/f'Goal-{consumer}.csproj';out=r.ROOT/f'goal-{consumer}-original'
        items=[worker,r.REPO/'benchmarks/mutable-packed/NativeBench.cs']
        if consumer=='normalized':items.append(r.ROOT/'Checksum-old.cs')
        r.project(project,items,refs)
        r.run([r.DOTNET,'build',project,'-c','Release','--artifacts-path',r.ROOT/f'artifacts-goal-{consumer}',
            '-o',out,'-p:UseSharedCompilation=false'],f'build-goal-{consumer}.txt')
        candidate=r.ROOT/f'goal-{consumer}-candidate';shutil.copytree(out,candidate)
        shutil.copyfile(r.ROOT/'library-goal-candidate/Tedd.RTree.dll',candidate/'Tedd.RTree.dll')
        identities[consumer]={}
        for mode,p in (('original',out),('candidate',candidate)):
            identities[consumer][mode]=dict(caller=r.sha(p/'Bench.dll'),library=r.sha(p/'Tedd.RTree.dll'))
            for hw in ('1','0'):
                for n in (1000,10000,100000):
                    for d in ('uniform','clustered'):
                        log=f'goal-validation/{consumer}-{mode}-{n}-{d}-hw{hw}.txt'
                        r.run([r.DOTNET,'exec','--fx-version','10.0.13',p/'Bench.dll',r.ROOT/f'retained/fixture-{n}-{d}.txt','packed','validate'],log,dict(r.ENV,DOTNET_EnableHWIntrinsic=hw))
                        text=(r.REPORT/log).read_text();assert 'validated=64' in text and 'validated-groups=4' in text
    r.save('goal-builds.json',dict(identities=identities,source={p.name:r.sha(p) for p in source.iterdir() if p.suffix in ('.cs','.csproj')},
        original_source={p.name:r.sha(p) for p in (r.ROOT/'source-goal-original').iterdir() if p.suffix in ('.cs','.csproj')},
        selection='R21 tentative goal-directed source; 20% mechanism primary failed and remains failed; fresh objective confirmation required'))
    print('Fresh goal candidate/original and normalized/legacy consumers pass all full/focused/hardware checks.',flush=True)

def measure(phase):
    settings={
        'goal-default':(5,191099,'normalized',True,'1',['original','candidate','rust']),
        'goal-fullopts':(3,191100,'normalized',False,'1',['original','candidate','rust']),
        'goal-fallback':(3,191101,'normalized',False,'0',['original','candidate']),
        'goal-legacy':(3,191102,'legacy',True,'1',['original','candidate','rust'])}
    blocks,seed,consumer,warm,hw,modes=settings[phase]
    dest=r.REPORT/phase;dest.mkdir(exist_ok=False)
    jobs=[(b,n,d,m) for b in range(blocks) for n in (1000,10000,100000) for d in ('uniform','clustered') for m in modes]
    random.Random(seed).shuffle(jobs);native=r.ROOT/'retained/native/target/release/packed-worker.exe'
    paths={m:r.ROOT/f'goal-{consumer}-{m}' for m in modes if m!='rust'}
    runtime=Path('C:/Program Files/dotnet/shared/Microsoft.NETCore.App/10.0.13')
    r.save(f'{phase}/protocol.json',dict(jobs=jobs,seed=seed,driver=r.sha(__file__),builds=json.loads((r.REPORT/'goal-builds.json').read_text()),
        native=r.sha(native),runtime='10.0.13',runtime_hashes={n:r.sha(runtime/n) for n in ('coreclr.dll','clrjit.dll','System.Private.CoreLib.dll')},
        tiering=warm,pgo=warm,hardware_intrinsics=hw,affinity=4,consumer=consumer,observer='none',warmup_seconds=3 if warm else None,
        calibration_us=dict(managed_build=1000000,managed_queries=100000,native_all=100000),
        fixtures={p.name:r.sha(p) for p in (r.ROOT/'retained').glob('fixture-*.txt')},
        objective='All twelve static Rust cells with >=10% lower medians, every original-relative guard <=1.10; other regimes separately reported. No statistical/universal claim. Prior failed mechanism gate remains failed.'))
    shutil.copyfile(__file__,dest/'driver.py.txt');samples=[]
    env=dict(r.ENV,DOTNET_TieredCompilation='1' if warm else '0',DOTNET_TieredPGO='1' if warm else '0',DOTNET_EnableHWIntrinsic=hw)
    for i,(b,n,d,m) in enumerate(jobs):
        fixture=r.ROOT/f'retained/fixture-{n}-{d}.txt'
        cmd=[native,fixture,'static'] if m=='rust' else [r.DOTNET,'exec','--fx-version','10.0.13',paths[m]/'Bench.dll',fixture,'packed']+(['warm'] if warm else [])
        out=r.run(cmd,f'{phase}/{i:03d}.txt',env);text=(dest/f'{i:03d}.txt').read_text();assert 'validated=64' in text
        if m!='rust':assert 'validated-groups=4' in text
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
