"""Additive specialized-class prototype; preserves every original source file."""
import sys
sys.dont_write_bytecode=True
import ctypes,json,shutil
import study as r


def build():
    source=r.ROOT/'source-specialized';source.mkdir(exist_ok=False)
    original={}
    for p in (r.REPO/'src/Tedd.RTree').iterdir():
        if p.suffix in ('.cs','.csproj'):
            shutil.copyfile(p,source/p.name);original[p.name]=r.sha(p)
    text=(r.ROOT/'source-goal-candidate/PackedRTree.cs').read_text()
    text=text.replace('FallbackPackedRTree<T>','PackedRTree<T>')
    assert text.count('public sealed class PackedRTree<T>')==1 and text.count('public PackedRTree(')==1
    text=text.replace('public sealed class PackedRTree<T>','public sealed class CompactPackedRTree<T>',1)
    text=text.replace('public PackedRTree(','public CompactPackedRTree(',1)
    text=text.replace('/// <summary>Research candidate with blocked coordinate storage for small immutable indexes.</summary>',
        '''/// <summary>An immutable two-dimensional index optimized for smaller datasets.</summary>
/// <remarks>Construction copies entries into owned storage. Concurrent searches require separate result lists.
/// An optional workspace is exclusive scratch storage during construction and is not retained.</remarks>''',1)
    (source/'CompactPackedRTree.cs').write_text(text,encoding='utf8')
    (r.REPORT/'CompactPackedRTree.cs').write_text(text,encoding='utf8')
    shutil.copyfile(r.REPO/'benchmarks/close-gap/SpecializedFactory.cs',source/'PackedRTree.Factory.cs')
    shutil.copyfile(r.ROOT/'source-goal-candidate/SmallBucketOrder.cs',source/'SmallBucketOrder.cs')
    assert all(r.sha(source/name)==value for name,value in original.items())
    r.run([r.DOTNET,'build',source/'Tedd.RTree.csproj','-c','Release','--artifacts-path',r.ROOT/'artifacts-lib-specialized',
           '-o',r.ROOT/'library-specialized','-p:UseSharedCompilation=false'],'build-specialized.txt')
    r.check_library('specialized')
    # Full existing semantic suite, now bound to CompactPackedRTree as well.
    tests=r.ROOT/'specialized-compact-test-source';tests.mkdir()
    for p in (r.ROOT/'tests-source').glob('*.cs'):
        (tests/p.name).write_text(p.read_text().replace('PackedRTree<','CompactPackedRTree<'),encoding='utf8')
    extra=tests/'ExtraChecks.cs';extra.write_text((r.REPO/'benchmarks/close-gap/ExtraChecks.cs').read_text().replace('PackedRTree<','CompactPackedRTree<'),encoding='utf8')
    project=r.ROOT/'SpecializedCompactChecks.csproj';out=r.ROOT/'specialized-compact-checks'
    refs=f'<Reference Include="Tedd.RTree"><HintPath>{r.ROOT}/library-specialized/Tedd.RTree.dll</HintPath></Reference>'
    r.project(project,list(tests.glob('*.cs')),refs,'CompactChecks')
    r.run([r.DOTNET,'build',project,'-c','Release','--artifacts-path',r.ROOT/'artifacts-specialized-compact-checks',
           '-o',out,'-p:UseSharedCompilation=false'],'build-specialized-compact-checks.txt')
    for hw in ('1','0'):
        r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'CompactChecks.dll'],f'specialized-compact-hw{hw}.txt',dict(r.ENV,DOTNET_EnableHWIntrinsic=hw))
    for name,file in [('selection','SpecializedSelectionChecks.cs'),('precision','ShortPrecisionChecks.cs')]:
        check=r.ROOT/f'Specialized-{name}.cs'
        text=(r.REPO/f'benchmarks/close-gap/{file}').read_text()
        if name=='precision':text=text.replace('PackedRTree<','CompactPackedRTree<')
        check.write_text(text,encoding='utf8')
        project=r.ROOT/f'Specialized-{name}.csproj';out=r.ROOT/f'specialized-{name}-checks'
        r.project(project,[check],refs,'SpecializedChecks')
        r.run([r.DOTNET,'build',project,'-c','Release','--artifacts-path',r.ROOT/f'artifacts-specialized-{name}',
               '-o',out,'-p:UseSharedCompilation=false'],f'build-specialized-{name}.txt')
        for hw in ('1','0'):
            r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'SpecializedChecks.dll'],f'specialized-{name}-hw{hw}.txt',dict(r.ENV,DOTNET_EnableHWIntrinsic=hw))
    identities={}
    for consumer in ('normalized','legacy'):
        text=(r.ROOT/f'Goal-{consumer}.cs').read_text()
        old='if(mode=="packed")return new PackedRTree<int>(entries);';assert text.count(old)==1
        text=text.replace(old,'if(mode=="packed")return PackedRTree.Create(entries);',1)
        worker=r.ROOT/f'Specialized-{consumer}.cs';worker.write_text(text,encoding='utf8')
        (r.REPORT/f'Specialized-{consumer}.cs').write_text(text,encoding='utf8')
        deps=''.join(f'<Reference Include="{p.stem}"><HintPath>{p}</HintPath></Reference>'
                     for p in (r.ROOT/'comparison-caller').glob('*.dll') if p.name not in ('Bench.dll','Tedd.RTree.dll'))+refs
        project=r.ROOT/f'Specialized-{consumer}.csproj';out=r.ROOT/f'specialized-{consumer}'
        items=[worker,r.REPO/'benchmarks/mutable-packed/NativeBench.cs']
        if consumer=='normalized':items.append(r.ROOT/'Checksum-old.cs')
        r.project(project,items,deps)
        r.run([r.DOTNET,'build',project,'-c','Release','--artifacts-path',r.ROOT/f'artifacts-specialized-{consumer}',
               '-o',out,'-p:UseSharedCompilation=false'],f'build-specialized-{consumer}.txt')
        for hw in ('1','0'):
            for n in (1000,10000,100000):
                for d in ('uniform','clustered'):
                    log=f'specialized-validation/{consumer}-{n}-{d}-hw{hw}.txt'
                    r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',r.ROOT/f'retained/fixture-{n}-{d}.txt','packed','validate'],log,dict(r.ENV,DOTNET_EnableHWIntrinsic=hw))
                    check=(r.REPORT/log).read_text();assert 'validated=64' in check and 'validated-groups=4' in check
        r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',r.ROOT/'retained/fixture-10000-uniform.txt','packed','warm'],
              f'specialized-code-{consumer}.txt',dict(r.ENV,DOTNET_TieredCompilation='1',DOTNET_TieredPGO='1',DOTNET_EnableHWIntrinsic='1',
              DOTNET_JitDisasm='*b__2* *Search*',DOTNET_JitDisasmAssemblies='Tedd.RTree Bench'))
        identities[consumer]=dict(caller=r.sha(out/'Bench.dll'),library=r.sha(out/'Tedd.RTree.dll'))
    r.save('specialized-builds.json',dict(identities=identities,original_source=original,
        original_sources_identical=True,source={p.name:r.sha(p) for p in source.iterdir() if p.suffix in ('.cs','.csproj')},
        disposition='Prototype additive classes/factory only; no performance/adoption claim yet; default PackedRTree source preserved.'))
    print('Specialized classes/factory pass original+compact/focused/selection and both consumer fallback checks; original source hashes unchanged.',flush=True)


def main():
    k=ctypes.WinDLL('kernel32',use_last_error=True);k.CreateMutexW.restype=ctypes.c_void_p
    k.WaitForSingleObject.argtypes=[ctypes.c_void_p,ctypes.c_uint];k.ReleaseMutex.argtypes=[ctypes.c_void_p];k.CloseHandle.argtypes=[ctypes.c_void_p]
    k.GetCurrentProcess.restype=ctypes.c_void_p;k.SetProcessAffinityMask.argtypes=[ctypes.c_void_p,ctypes.c_size_t]
    lock=k.CreateMutexW(None,False,'Global\\Tedd.RTree.PerformanceHost')
    if k.WaitForSingleObject(lock,1000) not in (0,0x80):raise RuntimeError('Performance host busy')
    try:
        if not k.SetProcessAffinityMask(k.GetCurrentProcess(),4):raise ctypes.WinError(ctypes.get_last_error())
        build()
    finally:k.ReleaseMutex(lock);k.CloseHandle(lock)


if __name__=='__main__':main()
