"""Read exact owned index layouts and count algorithm work; not timing evidence."""
import sys
sys.dont_write_bytecode=True
import ctypes,json,shutil
import study as r

class Rect(ctypes.Structure):
    _fields_=[('x',ctypes.c_double),('y',ctypes.c_double),('max_x',ctypes.c_double),('max_y',ctypes.c_double)]

def overlap(a,b):return a[0]<=b[2] and a[2]>=b[0] and a[1]<=b[3] and a[3]>=b[1]
def contains(a,b):return a[0]<=b[0] and a[1]<=b[1] and a[2]>=b[2] and a[3]>=b[3]

def native_layout(boxes):
    path=r.ROOT/'retained/native/target/release/packed_native.dll'
    expected=json.loads((r.REPORT/'restored.json').read_text())['retained/native/target/release/packed_native.dll']['sha256']
    assert r.sha(path)==expected
    dll=ctypes.CDLL(str(path))
    dll.index_create.argtypes=[ctypes.c_uint32,ctypes.POINTER(Rect),ctypes.c_size_t];dll.index_create.restype=ctypes.c_void_p
    dll.index_destroy.argtypes=[ctypes.c_void_p];dll.index_destroy.restype=None
    source=(Rect*len(boxes))(*(Rect(*b) for b in boxes));ctx=dll.index_create(0,source,len(boxes));assert ctx
    try:
        # Layout offsets are bound only to this exact binary's retained Context::query
        # disassembly. Read-only access to this diagnostic process's own allocation.
        # Validate lengths first, then every leaf ID/box and each hierarchy parent.
        fields=list((ctypes.c_uint64*16).from_address(ctx))
        level_ptr,level_len=fields[7],fields[8]
        box_ptr,box_len,index_ptr=fields[9],fields[10],fields[11]
        capacity,count=fields[13],fields[14]
        assert capacity==16 and count==len(boxes)
        expected_levels=[];n=count;total=n
        expected_levels.append(total)
        while n>1:n=(n+15)//16;total+=n;expected_levels.append(total)
        assert box_len==total and level_len==len(expected_levels)
        assert all(p>65536 and p%8==0 for p in (level_ptr,box_ptr,index_ptr))
        levels=list((ctypes.c_size_t*level_len).from_address(level_ptr));assert levels==expected_levels
        raw=(Rect*box_len).from_address(box_ptr)
        bounds=[[b.x,b.y,b.max_x,b.max_y] for b in raw]
        indices=list((ctypes.c_size_t*box_len).from_address(index_ptr))
        assert sorted(indices[:count])==list(range(count))
        assert all(bounds[i]==boxes[indices[i]] for i in range(count))
        lower_start=0
        for level in range(1,len(levels)):
            lower_end=levels[level-1];upper_end=levels[level]
            for pos in range(lower_end,upper_end):
                first=indices[pos];assert lower_start<=first<lower_end and (first-lower_start)%16==0
                children=bounds[first:min(first+16,lower_end)]
                expected_box=[min(b[0] for b in children),min(b[1] for b in children),max(b[2] for b in children),max(b[3] for b in children)]
                assert bounds[pos]==expected_box
            lower_start=lower_end
        return dict(boxes=bounds,indices=indices,levels=levels,count=count,capacity=capacity,
                    binary=expected,offsets='Context offsets 0x38/40/48/50/58/68/70 from retained exact DLL disassembly')
    finally:dll.index_destroy(ctx)

def counts(layout,q,native=False):
    b=layout['boxes'];n=layout['count'];cap=layout['capacity']
    stats=dict(internal_tests=0,leaf_tests=0,copied_ids=0,individual_ids=0,leaf_ranges=0)
    ids=[]
    def scan(level,start,end):
        if level==0:
            stats['leaf_ranges']+=1
            for j in range(start,end):
                stats['leaf_tests']+=1
                if overlap(b[j],q):ids.append(layout['values'][j]);stats['individual_ids']+=1
            return
        for j in range(start,end):
            stats['internal_tests']+=1
            if not overlap(b[j],q):continue
            local=j-layout['starts'][level]
            if contains(q,b[j]):
                first=local*layout['spans'][level];num=min(layout['spans'][level],n-first)
                ids.extend(layout['values'][first:first+num]);stats['copied_ids']+=num
            else:
                first=layout['starts'][level-1]+local*cap
                scan(level-1,first,min(first+cap,layout['starts'][level]))
    if native:
        if not overlap(b[-1],q):return stats,ids
        stack=[(layout['indices'][-1],len(layout['levels'])-2)]
        while stack:
            first,level=stack.pop();end=min(first+cap,layout['levels'][level])
            leaf=first<n
            if leaf:stats['leaf_ranges']+=1
            for j in range(first,end):
                stats['leaf_tests' if leaf else 'internal_tests']+=1
                if not overlap(b[j],q):continue
                if leaf:ids.append(layout['indices'][j]);stats['individual_ids']+=1
                else:stack.append((layout['indices'][j],level-1))
    else:
        extent=[min(v[0] for v in b[:n]),min(v[1] for v in b[:n]),max(v[2] for v in b[:n]),max(v[3] for v in b[:n])]
        if not overlap(extent,q):return stats,ids
        if contains(q,extent):ids.extend(layout['values']);stats['copied_ids']=n
        else:scan(len(layout['starts'])-1,layout['starts'][-1],len(b))
    return stats,ids

def diagnose():
    project=r.ROOT/'LayoutDump.csproj'
    r.project(project,[r.REPO/'benchmarks/close-gap/LayoutDump.cs'],f'<Reference Include="Tedd.RTree"><HintPath>{r.ROOT}/library-original/Tedd.RTree.dll</HintPath></Reference>','LayoutDump')
    r.run([r.DOTNET,'build',project,'-c','Release','--artifacts-path',r.ROOT/'artifacts-layout','-o',r.ROOT/'layout-dump',
           '-p:UseSharedCompilation=false'],'layout-build.txt')
    dest=r.ROOT/'layouts';dest.mkdir(exist_ok=False);rows=[]
    for dist in ('uniform','clustered'):
        fixture=r.ROOT/f'retained/fixture-1000-{dist}.txt'
        lines=fixture.read_text().splitlines();n=int(lines[0]);boxes=[list(map(float,x.split())) for x in lines[1:n+1]]
        queries=[list(map(float,x.split())) for x in lines[n+1:]]
        layouts={'rust':native_layout(boxes)}
        for name in ('original','bucket10','bucket12'):
            shutil.copyfile(r.ROOT/f'library-{name}/Tedd.RTree.dll',r.ROOT/'layout-dump/Tedd.RTree.dll')
            output=dest/f'{name}-{dist}.json'
            r.run([r.DOTNET,'exec','--fx-version','10.0.13',r.ROOT/'layout-dump/LayoutDump.dll',fixture,output],f'layout-{name}-{dist}.txt')
            layout=json.loads(output.read_text());assert all(layout['boxes'][i]==boxes[layout['values'][i]] for i in range(n))
            layouts[name]=layout
        for name,layout in layouts.items():
            (dest/f'{name}-{dist}.json').write_text(json.dumps(layout),encoding='utf8')
            for i,q in enumerate(queries):
                stats,ids=counts(layout,q,name=='rust')
                expected=[k for k,b in enumerate(boxes) if overlap(b,q)]
                assert sorted(ids)==expected
                rows.append(dict(distribution=dist,mode=name,query=i,group=i%4,results=len(ids),**stats))
    r.save('topology-counts.json',rows)
    print('Exact native/managed layouts validated; per-query traversal work retained.',flush=True)

if __name__=='__main__':
    # Use the same host lock and affinity for these dependent native/managed diagnostics.
    k=ctypes.WinDLL('kernel32',use_last_error=True);k.CreateMutexW.restype=ctypes.c_void_p
    k.WaitForSingleObject.argtypes=[ctypes.c_void_p,ctypes.c_uint];k.ReleaseMutex.argtypes=[ctypes.c_void_p];k.CloseHandle.argtypes=[ctypes.c_void_p]
    mutex=k.CreateMutexW(None,False,'Global\\Tedd.RTree.PerformanceHost')
    if k.WaitForSingleObject(mutex,1000) not in (0,0x80):raise RuntimeError('Performance host busy')
    try:diagnose()
    finally:k.ReleaseMutex(mutex);k.CloseHandle(mutex)
