"""Isolate live YMM state from collection calls; preserve rejected blocked controls."""
import sys
sys.dont_write_bytecode=True
import ctypes,json,shutil
import study as r

def build():
    name='blocked-local';source=r.ROOT/f'source-{name}';shutil.copytree(r.ROOT/'source-blocked10',source)
    text=(source/'PackedRTree.cs').read_text()
    begin=text.index('        var qMinX = Vector256.Create(query.MinX);')
    end=text.index('        while (top != 0)',begin)
    text=text[:begin]+text[end:]
    begin=text.index('            uint mask = 0;',text.index('    private int SearchCore('))
    end=text.index('            while (mask != 0)',begin)
    text=text[:begin]+'            uint mask = MatchNode(baseIndex, node.ChildCount, query);\n'+text[end:]
    helper='''    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private uint MatchNode(int baseIndex, int count, Rectangle query)
    {
        ref double data = ref MemoryMarshal.GetArrayDataReference(_bounds);
        var qMinX = Vector256.Create(query.MinX); var qMinY = Vector256.Create(query.MinY);
        var qMaxX = Vector256.Create(query.MaxX); var qMaxY = Vector256.Create(query.MaxY);
        uint mask = 0;
        for (int lane = 0; lane < count; lane += 4)
        {
            var a = Avx.CompareLessThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane)), qMaxX);
            var b = Avx.CompareLessThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane + 16)), qMaxY);
            var c = Avx.CompareGreaterThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane + 32)), qMinX);
            var d = Avx.CompareGreaterThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane + 48)), qMinY);
            mask |= (uint)Avx.MoveMask((a & b) & (c & d)) << lane;
        }
        return mask & ((1u << count) - 1);
    }

'''
    marker='    /// <inheritdoc/>\n    public List<T> Search'
    assert text.count(marker)==1;text=text.replace(marker,helper+marker)
    (source/'PackedRTree.cs').write_text(text,encoding='utf8')
    (r.REPORT/'BlockedLocalPackedRTree.cs').write_text(text,encoding='utf8')
    r.run([r.DOTNET,'build',source/'Tedd.RTree.csproj','-c','Release','--artifacts-path',r.ROOT/f'artifacts-lib-{name}',
           '-o',r.ROOT/f'library-{name}','-p:UseSharedCompilation=false'],f'build-{name}.txt')
    r.check_library(name)
    selected=json.loads((r.REPORT/'caller-selection.json').read_text())['selected']
    out=r.ROOT/f'algorithm-{name}';shutil.copytree(r.ROOT/f'caller-{selected}',out)
    shutil.copyfile(r.ROOT/f'library-{name}/Tedd.RTree.dll',out/'Tedd.RTree.dll')
    r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',r.ROOT/'retained/fixture-1000-uniform.txt','packed'],
          f'jit-algorithm-{name}.txt',dict(r.ENV,DOTNET_JitDisasm='*SearchCore* *MatchNode* *b__2*',DOTNET_JitDisasmAssemblies='Tedd.RTree Bench'))
    r.save(f'{name}-build.json',dict(source=r.sha(source/'PackedRTree.cs'),library=r.sha(out/'Tedd.RTree.dll'),caller=r.sha(out/'Bench.dll')))
    print('Local-vector source built and full hardware/fallback tests pass; code retained.',flush=True)

def main():
    k=ctypes.WinDLL('kernel32',use_last_error=True);k.CreateMutexW.restype=ctypes.c_void_p
    k.WaitForSingleObject.argtypes=[ctypes.c_void_p,ctypes.c_uint];k.ReleaseMutex.argtypes=[ctypes.c_void_p];k.CloseHandle.argtypes=[ctypes.c_void_p]
    k.GetCurrentProcess.restype=ctypes.c_void_p;k.SetProcessAffinityMask.argtypes=[ctypes.c_void_p,ctypes.c_size_t]
    m=k.CreateMutexW(None,False,'Global\\Tedd.RTree.PerformanceHost')
    if k.WaitForSingleObject(m,1000) not in (0,0x80):raise RuntimeError('Performance host busy')
    try:
        if not k.SetProcessAffinityMask(k.GetCurrentProcess(),4):raise ctypes.WinError(ctypes.get_last_error())
        if sys.argv[1]=='build':build()
        elif sys.argv[1]=='measure':
            modes=['original','blocked10','blocked-local','rust']
            r.measure('local-vectors',modes,191084,{m:f'algorithm-{m}' for m in modes if m!='rust'})
        else:raise ValueError(sys.argv[1])
    finally:k.ReleaseMutex(m);k.CloseHandle(m)

if __name__=='__main__':main()
