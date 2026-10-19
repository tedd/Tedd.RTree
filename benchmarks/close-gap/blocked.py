"""Small-tree AoSoA prototype, separate from the currently frozen algorithm study."""
import sys
sys.dont_write_bytecode=True
import ctypes,json,shutil
import study as r

def build_one(name,bucket):
    source=r.ROOT/f'source-{name}';source.mkdir(exist_ok=False)
    for p in (r.REPO/'src/Tedd.RTree').iterdir():
        if p.suffix in ('.cs','.csproj'):shutil.copyfile(p,source/p.name)
    original=(source/'PackedRTree.cs').read_text()
    fallback=original.replace('PackedRTree','FallbackPackedRTree').replace('public sealed class FallbackPackedRTree','internal sealed class FallbackPackedRTree',1)
    (source/'FallbackPackedRTree.cs').write_text(fallback,encoding='utf8')
    shutil.copyfile(r.REPORT/'BlockedPackedRTree.cs',source/'PackedRTree.cs')
    shutil.copyfile(r.REPORT/f'{bucket}-SmallBucketOrder.cs',source/'SmallBucketOrder.cs')
    r.run([r.DOTNET,'build',source/'Tedd.RTree.csproj','-c','Release','--artifacts-path',r.ROOT/f'artifacts-lib-{name}',
           '-o',r.ROOT/f'library-{name}','-p:UseSharedCompilation=false'],f'build-{name}.txt')
    r.check_library(name)
    selected=json.loads((r.REPORT/'caller-selection.json').read_text())['selected']
    out=r.ROOT/f'algorithm-{name}';shutil.copytree(r.ROOT/f'caller-{selected}',out)
    shutil.copyfile(r.ROOT/f'library-{name}/Tedd.RTree.dll',out/'Tedd.RTree.dll')
    r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',r.ROOT/'retained/fixture-1000-uniform.txt','packed'],
          f'jit-algorithm-{name}.txt',dict(r.ENV,DOTNET_JitDisasm='*SearchCore* *Search* *b__2*',DOTNET_JitDisasmAssemblies='Tedd.RTree Bench'))
    r.save(f'{name}-build.json',dict(library=r.sha(out/'Tedd.RTree.dll'),caller=r.sha(out/'Bench.dll'),source=r.sha(source/'PackedRTree.cs'),bucket=bucket))
    print('Blocked small-tree source built, full hardware/fallback/held-out tests pass; code retained.',flush=True)

def main():
    k=ctypes.WinDLL('kernel32',use_last_error=True);k.CreateMutexW.restype=ctypes.c_void_p
    k.WaitForSingleObject.argtypes=[ctypes.c_void_p,ctypes.c_uint];k.ReleaseMutex.argtypes=[ctypes.c_void_p];k.CloseHandle.argtypes=[ctypes.c_void_p]
    k.GetCurrentProcess.restype=ctypes.c_void_p;k.SetProcessAffinityMask.argtypes=[ctypes.c_void_p,ctypes.c_size_t]
    m=k.CreateMutexW(None,False,'Global\\Tedd.RTree.PerformanceHost')
    if k.WaitForSingleObject(m,1000) not in (0,0x80):raise RuntimeError('Performance host busy')
    try:
        if not k.SetProcessAffinityMask(k.GetCurrentProcess(),4):raise ctypes.WinError(ctypes.get_last_error())
        if sys.argv[1]=='build':build_one('blocked','bucket12');build_one('blocked10','bucket10')
        elif sys.argv[1]=='measure':
            r.measure('blocked',['original','blocked','blocked10','rust'],191083,
                      {'original':'algorithm-original','blocked':'algorithm-blocked','blocked10':'algorithm-blocked10'})
        else:raise ValueError(sys.argv[1])
    finally:k.ReleaseMutex(m);k.CloseHandle(m)

if __name__=='__main__':main()
