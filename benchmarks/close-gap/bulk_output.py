"""Size once and fill a public List span after complete match discovery."""
import sys
sys.dont_write_bytecode=True
import ctypes,json,shutil
import study as r

COLLECTOR='''    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private int SearchCore(Rectangle query, List<T> results)
    {
        Span<ulong> matches = stackalloc ulong[_nodes.Length];
        int length = FindMatches(query, matches, out int found);
        if (found == 0) return 0;
        int previous = results.Count;
        CollectionsMarshal.SetCount(results, checked(previous + found));
        // No list mutation/callback occurs while this span is live. All newly
        // exposed slots are initialized by the disjoint descriptors below.
        Span<T> output = CollectionsMarshal.AsSpan(results).Slice(previous, found);
        int written = 0;
        ref Node nodes = ref MemoryMarshal.GetArrayDataReference(_nodes);
        ref T values = ref MemoryMarshal.GetArrayDataReference(_values);
        for (int i = 0; i < length; i++)
        {
            ulong descriptor = matches[i];
            int nodeIndex = (int)(uint)descriptor;
            if (nodeIndex < 0)
            {
                Node subtree = Unsafe.Add(ref nodes, ~nodeIndex);
                _values.AsSpan(subtree.FirstValue, subtree.ValueCount).CopyTo(output.Slice(written, subtree.ValueCount));
                written += subtree.ValueCount;
            }
            else
            {
                Node leaf = Unsafe.Add(ref nodes, nodeIndex);
                uint mask = (uint)(descriptor >> 32);
                while (mask != 0)
                {
                    int lane = BitOperations.TrailingZeroCount(mask); mask &= mask - 1;
                    output[written++] = Unsafe.Add(ref values, leaf.First + lane);
                }
            }
        }
        return found;
    }

'''

def build():
    name='blocked-output';source=r.ROOT/f'source-{name}';shutil.copytree(r.ROOT/'source-blocked-phased',source)
    text=(source/'PackedRTree.cs').read_text()
    marker='    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]\n'
    begin=text.index(marker+'    private int SearchCore(');end=text.index(marker+'    private int FindMatches(',begin)
    text=text[:begin]+COLLECTOR+text[end:]
    text=text.replace('private int FindMatches(Rectangle query, Span<ulong> matches)','private int FindMatches(Rectangle query, Span<ulong> matches, out int found)',1)
    text=text.replace('        int top = 0, length = 0;','        int top = 0, length = 0;\n        found = 0;',1)
    text=text.replace('if (mask != 0) matches[length++] = ((ulong)mask << 32) | (uint)nodeIndex;',
        'if (mask != 0) { matches[length++] = ((ulong)mask << 32) | (uint)nodeIndex; found += BitOperations.PopCount(mask); }',1)
    text=text.replace('                    matches[length++] = (uint)~child;',
        '                {\n                    matches[length++] = (uint)~child;\n                    found += Unsafe.Add(ref nodes, child).ValueCount;\n                }',1)
    assert 'out int found' in text and 'found += Unsafe.Add(ref nodes, child).ValueCount' in text
    (source/'PackedRTree.cs').write_text(text,encoding='utf8');(r.REPORT/'BlockedOutputPackedRTree.cs').write_text(text,encoding='utf8')
    r.run([r.DOTNET,'build',source/'Tedd.RTree.csproj','-c','Release','--artifacts-path',r.ROOT/f'artifacts-lib-{name}',
        '-o',r.ROOT/f'library-{name}','-p:UseSharedCompilation=false'],f'build-{name}.txt')
    r.check_library(name)
    selected=json.loads((r.REPORT/'caller-selection.json').read_text())['selected']
    out=r.ROOT/f'algorithm-{name}';shutil.copytree(r.ROOT/f'caller-{selected}',out)
    shutil.copyfile(r.ROOT/f'library-{name}/Tedd.RTree.dll',out/'Tedd.RTree.dll')
    r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',r.ROOT/'retained/fixture-1000-uniform.txt','packed'],
        f'jit-algorithm-{name}.txt',dict(r.ENV,DOTNET_JitDisasm='*SearchCore* *FindMatches* *SetCount*',DOTNET_JitDisasmAssemblies='Tedd.RTree System.Private.CoreLib'))
    r.save(f'{name}-build.json',dict(source=r.sha(source/'PackedRTree.cs'),library=r.sha(out/'Tedd.RTree.dll'),caller=r.sha(out/'Bench.dll')))
    print('Sized-output source built; full hardware/fallback oracles pass and code retained.',flush=True)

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
            modes=['original','blocked-phased','blocked-output','rust']
            r.measure('bulk-output',modes,191088,{m:f'algorithm-{m}' for m in modes if m!='rust'})
        else:raise ValueError(sys.argv[1])
    finally:k.ReleaseMutex(m);k.CloseHandle(m)

if __name__=='__main__':main()
