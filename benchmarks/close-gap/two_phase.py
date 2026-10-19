"""Separate vector discovery from scalar result collection using bounded descriptors."""
import sys
sys.dont_write_bytecode=True
import ctypes,json,shutil
import study as r

REPLACEMENT='''    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private int SearchCore(Rectangle query, List<T> results)
    {
        // Disjoint leaves/subtrees emit at most one descriptor per owned node.
        // <=137 nodes on this backend; at most 1096 bytes, with no heap rental.
        Span<ulong> matches = stackalloc ulong[_nodes.Length];
        int length = FindMatches(query, matches), found = 0;
        ref Node nodes = ref MemoryMarshal.GetArrayDataReference(_nodes);
        ref T values = ref MemoryMarshal.GetArrayDataReference(_values);
        for (int i = 0; i < length; i++)
        {
            ulong descriptor = matches[i];
            int nodeIndex = (int)(uint)descriptor;
            if (nodeIndex < 0)
            {
                Node subtree = Unsafe.Add(ref nodes, ~nodeIndex);
                results.AddRange(_values.AsSpan(subtree.FirstValue, subtree.ValueCount));
                found += subtree.ValueCount;
            }
            else
            {
                Node leaf = Unsafe.Add(ref nodes, nodeIndex);
                uint mask = (uint)(descriptor >> 32);
                while (mask != 0)
                {
                    int lane = BitOperations.TrailingZeroCount(mask); mask &= mask - 1;
                    results.Add(Unsafe.Add(ref values, leaf.First + lane)); found++;
                }
            }
        }
        return found;
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private int FindMatches(Rectangle query, Span<ulong> matches)
    {
        Span<int> stack = stackalloc int[64];
        int top = 0, length = 0;
        stack[top++] = _root;
        ref double data = ref MemoryMarshal.GetArrayDataReference(_bounds);
        ref Node nodes = ref MemoryMarshal.GetArrayDataReference(_nodes);
        var qMinX = Vector256.Create(query.MinX); var qMinY = Vector256.Create(query.MinY);
        var qMaxX = Vector256.Create(query.MaxX); var qMaxY = Vector256.Create(query.MaxY);
        while (top != 0)
        {
            int nodeIndex = stack[--top];
            Node node = Unsafe.Add(ref nodes, nodeIndex);
            int baseIndex = nodeIndex * 64;
            uint mask = 0;
            for (int lane = 0; lane < node.ChildCount; lane += 4)
            {
                var a = Avx.CompareLessThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane)), qMaxX);
                var b = Avx.CompareLessThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane + 16)), qMaxY);
                var c = Avx.CompareGreaterThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane + 32)), qMinX);
                var d = Avx.CompareGreaterThanOrEqual(Vector256.LoadUnsafe(ref data, (nuint)(baseIndex + lane + 48)), qMinY);
                mask |= (uint)Avx.MoveMask((a & b) & (c & d)) << lane;
            }
            mask &= (1u << node.ChildCount) - 1;
            if (node.Leaf)
            {
                if (mask != 0) matches[length++] = ((ulong)mask << 32) | (uint)nodeIndex;
                continue;
            }
            while (mask != 0)
            {
                int lane = BitOperations.TrailingZeroCount(mask); mask &= mask - 1;
                int p = baseIndex + lane, child = node.First + lane;
                if (query.MinX <= Unsafe.Add(ref data, p) && query.MinY <= Unsafe.Add(ref data, p + 16) &&
                    query.MaxX >= Unsafe.Add(ref data, p + 32) && query.MaxY >= Unsafe.Add(ref data, p + 48))
                    matches[length++] = (uint)~child;
                else stack[top++] = child;
            }
        }
        return length;
    }

'''

def build():
    name='blocked-phased';source=r.ROOT/f'source-{name}';shutil.copytree(r.ROOT/'source-blocked-local',source)
    text=(source/'PackedRTree.cs').read_text()
    begin=text.index('    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]\n    private int SearchCore(')
    end=text.index('    /// <inheritdoc/>\n    public List<T> Search',begin)
    text=text[:begin]+REPLACEMENT+text[end:]
    (source/'PackedRTree.cs').write_text(text,encoding='utf8');(r.REPORT/'BlockedPhasedPackedRTree.cs').write_text(text,encoding='utf8')
    r.run([r.DOTNET,'build',source/'Tedd.RTree.csproj','-c','Release','--artifacts-path',r.ROOT/f'artifacts-lib-{name}',
        '-o',r.ROOT/f'library-{name}','-p:UseSharedCompilation=false'],f'build-{name}.txt')
    r.check_library(name)
    selected=json.loads((r.REPORT/'caller-selection.json').read_text())['selected']
    out=r.ROOT/f'algorithm-{name}';shutil.copytree(r.ROOT/f'caller-{selected}',out)
    shutil.copyfile(r.ROOT/f'library-{name}/Tedd.RTree.dll',out/'Tedd.RTree.dll')
    r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',r.ROOT/'retained/fixture-1000-uniform.txt','packed'],
        f'jit-algorithm-{name}.txt',dict(r.ENV,DOTNET_JitDisasm='*SearchCore* *FindMatches*',DOTNET_JitDisasmAssemblies='Tedd.RTree'))
    r.save(f'{name}-build.json',dict(source=r.sha(source/'PackedRTree.cs'),library=r.sha(out/'Tedd.RTree.dll'),caller=r.sha(out/'Bench.dll')))
    print('Two-phase source built; full hardware/fallback oracles pass and code retained.',flush=True)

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
            modes=['original','blocked-local','blocked-phased','rust']
            r.measure('two-phase',modes,191087,{m:f'algorithm-{m}' for m in modes if m!='rust'})
        else:raise ValueError(sys.argv[1])
    finally:k.ReleaseMutex(m);k.CloseHandle(m)

if __name__=='__main__':main()
