"""Frozen caller cuts and spatial ordering/leaf-fusion experiments; in-memory only."""
import sys
sys.dont_write_bytecode=True
import csv,ctypes,hashlib,json,os,random,shutil,statistics,subprocess,time,zipfile
from pathlib import Path

REPO=Path(__file__).resolve().parents[2]
ROOT=Path('D:/Workspaces/AI/rtree-close-gap-20261019')
REPORT=REPO/'Research/2026-10-19-close-gap'
OLD=REPO/'Research/2026-10-19-disassembly'
DOTNET=Path('C:/Program Files/dotnet/dotnet.exe')
ENV=dict(os.environ,TEMP=str(ROOT),TMP=str(ROOT),DOTNET_CLI_HOME=str(ROOT/'cli-home'),
         DOTNET_CLI_TELEMETRY_OPTOUT='1',DOTNET_TieredCompilation='0',DOTNET_TieredPGO='0',
         CORECLR_ENABLE_PROFILING='0',COR_ENABLE_PROFILING='0',MSBUILDDISABLENODEREUSE='1')
for key in ('DOTNET_JitDisasm','COMPlus_JitDisasm','DOTNET_JitStdOutFile','COMPlus_JitStdOutFile'):
    ENV.pop(key,None)

def sha(p):return hashlib.sha256(Path(p).read_bytes()).hexdigest()

def save(name,value):
    p=REPORT/name;p.parent.mkdir(parents=True,exist_ok=True)
    staged=ROOT/'persistence.json';staged.write_text(json.dumps(value,indent=2),encoding='utf8')
    os.replace(staged,p)

def run(cmd,name,env=None,timeout=300,*,high_priority=False):
    command=list(map(str,cmd));start=time.time_ns()
    p=subprocess.Popen(command,cwd=ROOT,env=env or ENV,stdout=subprocess.PIPE,stderr=subprocess.PIPE,
                       creationflags=subprocess.CREATE_NO_WINDOW | (subprocess.HIGH_PRIORITY_CLASS if high_priority else 0))
    # Record the process identity before waiting; do not infer OS creation time from this timestamp.
    with (REPORT/'launches.jsonl').open('a',encoding='utf8') as f:
        f.write(json.dumps(dict(pid=p.pid,launch_ns=start,command=command,log=name,
            requested_priority='High' if high_priority else 'Inherited'))+'\n')
    def process_identity():
        k=ctypes.WinDLL('kernel32',use_last_error=True)
        k.GetPriorityClass.argtypes=[ctypes.c_void_p];k.GetPriorityClass.restype=ctypes.c_uint
        k.GetProcessAffinityMask.argtypes=[ctypes.c_void_p,ctypes.POINTER(ctypes.c_size_t),ctypes.POINTER(ctypes.c_size_t)]
        k.GetProcessTimes.argtypes=[ctypes.c_void_p,*([ctypes.POINTER(ctypes.c_ulonglong)]*4)]
        handle=ctypes.c_void_p(int(p._handle))  # CPython retains the owned process handle through communicate.
        priority=k.GetPriorityClass(handle)
        if not priority:raise ctypes.WinError(ctypes.get_last_error())
        affinity=ctypes.c_size_t();system=ctypes.c_size_t()
        if not k.GetProcessAffinityMask(handle,ctypes.byref(affinity),ctypes.byref(system)):
            raise ctypes.WinError(ctypes.get_last_error())
        created,exited,kernel,user=(ctypes.c_ulonglong() for _ in range(4))
        if not k.GetProcessTimes(handle,*map(ctypes.byref,(created,exited,kernel,user))):
            raise ctypes.WinError(ctypes.get_last_error())
        return dict(pid=p.pid,priority_class=priority,affinity=affinity.value,
                    process_creation_ns=(created.value-116444736000000000)*100,
                    process_exit_ns=(exited.value-116444736000000000)*100 if exited.value else None,
                    kernel_ticks=kernel.value,user_ticks=user.value)
    before=None
    if high_priority:
        try:
            before=process_identity()
            if before['priority_class']!=0x80:raise RuntimeError(('High priority not applied',before))
        except BaseException:
            p.kill();p.wait();raise
    try:out,err=p.communicate(timeout=timeout)
    except subprocess.TimeoutExpired:p.kill();p.wait();raise
    log=REPORT/name;log.parent.mkdir(parents=True,exist_ok=True);log.write_bytes(out+b'\nSTDERR:\n'+err)
    if high_priority:
        after=process_identity()
        save(name+'.process.json',dict(requested_priority='High',before=before,after=after,completed_ns=time.time_ns()))
        if after['priority_class']!=0x80:raise RuntimeError(('High priority changed',after))
    if p.returncode:raise RuntimeError((command,p.returncode,out[-2000:],err[-2000:]))
    return out.decode('utf8',errors='replace')

def project(path,items,refs='',assembly='Bench'):
    path.write_text(f'''<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><AssemblyName>{assembly}</AssemblyName><AssemblySearchPaths>{{HintPathFromItem}};{{RawFileName}}</AssemblySearchPaths><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings><EnableDefaultCompileItems>false</EnableDefaultCompileItems><AllowUnsafeBlocks>true</AllowUnsafeBlocks></PropertyGroup><ItemGroup>{''.join(f'<Compile Include="{p}"/>' for p in items)}{refs}</ItemGroup></Project>''',encoding='utf8')

def build_library(name,text=None,helper=None):
    source=ROOT/f'source-{name}';source.mkdir(exist_ok=False)
    for p in (REPO/'src/Tedd.RTree').iterdir():
        if p.suffix in ('.cs','.csproj'):shutil.copyfile(p,source/p.name)
    if text is not None:(source/'PackedRTree.cs').write_text(text,encoding='utf8')
    if helper is not None:(source/'SmallBucketOrder.cs').write_text(helper,encoding='utf8')
    run([DOTNET,'build',source/'Tedd.RTree.csproj','-c','Release','--artifacts-path',ROOT/f'artifacts-lib-{name}',
         '-o',ROOT/f'library-{name}','-p:UseSharedCompilation=false'],f'build-{name}.txt')
    return ROOT/f'library-{name}/Tedd.RTree.dll'

def restore():
    archive=OLD/'reproduction.zip';m=json.loads((OLD/'reproduction.manifest.json').read_text());assert sha(archive)==m['archive_sha256']
    records={}
    with zipfile.ZipFile(archive) as z:
        for name in z.namelist():
            if not (name.startswith(('retained/','comparison-caller/')) or name=='ComparisonWorker.cs'):continue
            data=z.read(name);assert hashlib.sha256(data).hexdigest()==m['files'][name]['sha256']
            p=ROOT/name;assert p.resolve().is_relative_to(ROOT.resolve());p.parent.mkdir(parents=True,exist_ok=True);p.write_bytes(data)
            records[name]=m['files'][name]
    shutil.copyfile(REPO/'global.json',ROOT/'global.json');save('restored.json',records)
    run([DOTNET,'--version'],'sdk.txt')
    build_library('original')
    tests=ROOT/'tests-source';tests.mkdir()
    for p in (REPO/'tests/Tedd.RTree.Tests').glob('*.cs'):shutil.copyfile(p,tests/p.name)
    proj=ROOT/'Tests.csproj'
    project(proj,[*tests.glob('*.cs'),REPO/'benchmarks/close-gap/ExtraChecks.cs'],
            f'<Reference Include="Tedd.RTree"><HintPath>{ROOT}/library-original/Tedd.RTree.dll</HintPath></Reference>','Checks')
    finish_prepare()

def finish_prepare():
    program=ROOT/'tests-source/Program.cs'
    original=(REPO/'tests/Tedd.RTree.Tests/Program.cs').read_text()
    assert original.count('PackedRTreeChecks.Run();')==1
    program.write_text(original.replace('PackedRTreeChecks.Run();','ExtraChecks.Run();\nPackedRTreeChecks.Run();',1),encoding='utf8')
    run([DOTNET,'build',ROOT/'Tests.csproj','-c','Release','--artifacts-path',ROOT/'artifacts-tests','-o',ROOT/'tests',
         '-p:UseSharedCompilation=false'],'build-tests-corrected.txt')
    check_library('original')
    original=(REPO/'benchmarks/disassembly/Checksum.cs').read_text()
    (ROOT/'Checksum-old.cs').write_text(original,encoding='utf8')
    guard='''        if (ids.Length < 8)
        {
            long tiny = 0;
            foreach (int id in ids) tiny += id + 1;
            return tiny;
        }
'''
    early=original.replace('        int i = 0;',guard+'        int i = 0;',1)
    (ROOT/'Checksum-early.cs').write_text(early,encoding='utf8')
    (REPORT/'ChecksumEarly.cs').write_text(early,encoding='utf8')
    for name,concrete in (('old',False),('early',False),('typed',True)):
        build_caller(name,ROOT/f'Checksum-{"old" if name=="old" else "early"}.cs',concrete)
    for mode in ('old','early','typed'):
        run([DOTNET,'exec','--fx-version','10.0.13',ROOT/f'caller-{mode}/Bench.dll',ROOT/'retained/fixture-1000-uniform.txt','packed'],
            f'jit-caller-{mode}.txt',dict(ENV,DOTNET_JitDisasm='*b__2* *Query*',DOTNET_JitDisasmAssemblies='Tedd.RTree Bench'))
    print('Baseline and caller variants built; full/held-out hardware and fallback checks pass.',flush=True)

def build_caller(name,checksum,concrete=False):
    text=(ROOT/'ComparisonWorker.cs').read_text()
    old='long sum=0;foreach(int id in result)sum+=id+1;return sum;';assert text.count(old)==1
    text=text.replace(old,'return Checksum.Vector(result);')
    if concrete:
        begin=text.index('                return new Prepared<IReadOnlySpatialIndex<Rectangle,int>,Rectangle>(()=>{')
        end=text.index('                },queries,',begin)
        text=text[:begin]+'                return new Prepared<PackedRTree<int>,Rectangle>(()=>{ return new PackedRTree<int>(entries);\n'+text[end:]
    source=ROOT/f'Caller-{name}.cs';source.write_text(text,encoding='utf8')
    refs=''.join(f'<Reference Include="{p.stem}"><HintPath>{p}</HintPath></Reference>' for p in (ROOT/'comparison-caller').glob('*.dll')
                 if p.name not in ('Bench.dll','Tedd.RTree.dll'))
    refs+=f'<Reference Include="Tedd.RTree"><HintPath>{ROOT}/library-original/Tedd.RTree.dll</HintPath></Reference>'
    proj=ROOT/f'Caller-{name}.csproj';project(proj,[source,checksum,REPO/'benchmarks/mutable-packed/NativeBench.cs'],refs)
    run([DOTNET,'build',proj,'-c','Release','--artifacts-path',ROOT/f'artifacts-caller-{name}',
         '-o',ROOT/f'caller-{name}','-p:UseSharedCompilation=false'],f'build-caller-{name}.txt')
    assert sha(ROOT/f'caller-{name}/Tedd.RTree.dll')==sha(ROOT/'library-original/Tedd.RTree.dll')

def check_library(name):
    out=ROOT/f'tests-{name}';shutil.copytree(ROOT/'tests',out)
    shutil.copyfile(ROOT/f'library-{name}/Tedd.RTree.dll',out/'Tedd.RTree.dll')
    for hw in ('1','0'):
        run([DOTNET,'exec','--fx-version','10.0.13',out/'Checks.dll'],f'tests-{name}-hw-{hw}.txt',dict(ENV,DOTNET_EnableHWIntrinsic=hw))

def summarize(phase,samples,modes,blocks):
    rows=[]
    for n in (1000,10000,100000):
        for dist in ('uniform','clustered'):
            for mode in modes:
                for operation in ('build','query0','query1','query2','query3','queries'):
                    values=[sum(s['us'] for s in samples if s['size']==n and s['distribution']==dist and s['mode']==mode and s['block']==b
                                and (s['operation'].startswith('query') if operation=='queries' else s['operation']==operation)) for b in range(blocks)]
                    rows.append(dict(size=n,distribution=dist,mode=mode,operation=operation,median_us=statistics.median(values),
                                     min_us=min(values),max_us=max(values),count=blocks))
    save(f'{phase}/summary.json',rows)

def measure(phase,modes,seed,callers=None):
    dest=REPORT/phase;dest.mkdir(exist_ok=False)
    jobs=[(b,n,d,m) for b in range(3) for n in (1000,10000,100000) for d in ('uniform','clustered') for m in modes]
    random.Random(seed).shuffle(jobs);native=ROOT/'retained/native/target/release/packed-worker.exe'
    paths={m:ROOT/(callers[m] if callers else f'caller-{m}') for m in modes if m!='rust'}
    protocol=dict(jobs=jobs,seed=seed,driver=sha(__file__),callers={m:dict(caller=sha(p/'Bench.dll'),library=sha(p/'Tedd.RTree.dll')) for m,p in paths.items()},
                  native=sha(native),runtime='10.0.13',affinity=4,tiering=False,pgo=False,observer='none',calibration_us=100000,
                  fixtures={p.name:sha(p) for p in (ROOT/'retained').glob('fixture-*.txt')})
    save(f'{phase}/protocol.json',protocol);shutil.copyfile(__file__,dest/'driver.py.txt');samples=[]
    for i,(b,n,d,m) in enumerate(jobs):
        fixture=ROOT/f'retained/fixture-{n}-{d}.txt'
        cmd=[native,fixture,'static'] if m=='rust' else [DOTNET,'exec','--fx-version','10.0.13',paths[m]/'Bench.dll',fixture,'packed']
        out=run(cmd,f'{phase}/{i:03d}.txt',dict(ENV,DOTNET_EnableHWIntrinsic='1'))
        assert 'validated=64' in (dest/f'{i:03d}.txt').read_text()
        for op,us,reps,alloc in csv.reader(out.splitlines()):
            samples.append(dict(block=b,size=n,distribution=d,mode=m,operation=op,us=float(us),repetitions=int(reps),
                                allocated=None if alloc=='NA' else float(alloc)))
        save(f'{phase}/samples.json',samples);print(f'{phase} {i+1}/{len(jobs)} {m} {n} {d}',flush=True)
    summarize(phase,samples,modes,3)

def select_caller():
    rows=json.loads((REPORT/'caller/summary.json').read_text())
    t={(v['size'],v['distribution'],v['mode'],v['operation']):v['median_us'] for v in rows}
    selected='old';best=1.0;dispositions={}
    for mode in ('early','typed'):
        primary=t[1000,'uniform',mode,'queries']/t[1000,'uniform','old','queries']
        worst=max(t[n,d,mode,op]/t[n,d,'old',op] for n in (1000,10000,100000) for d in ('uniform','clustered') for op in ('build','queries'))
        passed=primary<=.98 and worst<=1.10;dispositions[mode]=dict(primary_ratio=primary,worst_ratio=worst,passed=passed)
        if passed and primary<best:selected=mode;best=primary
    save('caller-selection.json',dict(selected=selected,dispositions=dispositions));print('Selected common caller:',selected,flush=True)
    return selected

def validate_callers():
    records=[]
    for mode in ('old','early','typed'):
        for n in (1000,10000,100000):
            for dist in ('uniform','clustered'):
                for hw in ('1','0'):
                    name=f'caller-validation/{mode}-{n}-{dist}-hw{hw}.txt'
                    run([DOTNET,'exec','--fx-version','10.0.13',ROOT/f'caller-{mode}/Bench.dll',
                         ROOT/f'retained/fixture-{n}-{dist}.txt','packed','validate'],name,dict(ENV,DOTNET_EnableHWIntrinsic=hw))
                    assert 'validated=64' in (REPORT/name).read_text()
                    records.append(dict(mode=mode,size=n,distribution=dist,hardware=hw,log=name))
    save('caller-validation.json',records)
    print('All caller exact-ID and checksum oracles pass in hardware and disabled-intrinsic regimes.',flush=True)

def algorithms():
    baseline=(REPO/'src/Tedd.RTree/PackedRTree.cs').read_text()
    for name,bits in (('bucket10',10),('bucket12',12)):
        text=baseline.replace('if (Count < 2048) keys.Sort(order);','if (Count < 2048) SmallBucketOrder.Sort(keys, order);',1)
        helper=f'''namespace Tedd.RTree;
internal static class SmallBucketOrder
{{
    internal static void Sort(ReadOnlySpan<uint> keys, Span<int> order)
    {{
        const int bits = {bits};
        Span<int> next = stackalloc int[1 << bits];
        next.Clear();
        for (int i = 0; i < keys.Length; i++) next[(int)(keys[i] >> (32-bits))]++;
        int sum = 0;
        for (int b = 0; b < next.Length; b++) {{ int count = next[b]; next[b] = sum; sum += count; }}
        for (int i = 0; i < keys.Length; i++) order[next[(int)(keys[i] >> (32-bits))]++] = i;
    }}
}}
'''
        build_library(name,text,helper);check_library(name)
        (REPORT/f'{name}-PackedRTree.cs').write_text(text,encoding='utf8')
        (REPORT/f'{name}-SmallBucketOrder.cs').write_text(helper,encoding='utf8')
    old='''            for (int j = 0; j < boxes.Length; j++)
                if (boxes[j].Intersects(bounds)) { results.Add(_values[start + j]); found++; }'''
    recursive='''                    found += SearchLevel(level - 1, first, first + Math.Min(_capacity, lowerEnd - first), bounds, results);'''
    for name,vector in (('fused',False),('fused-avx',True)):
        text=baseline.replace(old,'            return SearchLeaf(start, end, in bounds, results);',1)
        assert text!=baseline and recursive in text
        text=text.replace(recursive,'''                    int childEnd = first + Math.Min(_capacity, lowerEnd - first);
                    if (level == 1) found += SearchLeaf(first, childEnd, in bounds, results);
                    else found += SearchLevel(level - 1, first, childEnd, bounds, results);''',1)
        body='''        for (int j = 0; j < leaves.Length; j++)
            if (leaves[j].Intersects(bounds)) { results.Add(values[j]); found++; }
'''
        if vector:
            text=text.replace('using System.Runtime.Intrinsics;','''using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Runtime.CompilerServices;''',1)
            body='''        if (Avx.IsSupported)
        {
            var q = Vector256.LoadUnsafe(ref Unsafe.As<Rectangle, double>(ref Unsafe.AsRef(in bounds)));
            var mask = Vector256.Create(-1L).AsDouble();
            for (int j = 0; j < leaves.Length; j++)
            {
                var b = Vector256.LoadUnsafe(ref Unsafe.As<Rectangle, double>(ref Unsafe.AsRef(in leaves[j])));
                var left = Avx.InsertVector128(b, q.GetLower(), 1);
                var right = Avx.Permute2x128(q, b, 0x31);
                var match = Avx.Compare(right, left, FloatComparisonMode.UnorderedNotLessThanSignaling);
                if (Avx.TestC(match, mask)) { results.Add(values[j]); found++; }
            }
        }
        else
        {
'''+body+'''        }
'''
        helper='''    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private int SearchLeaf(int start, int end, in Rectangle bounds, List<T> results)
    {
        ReadOnlySpan<Rectangle> leaves = _boxes.AsSpan(start, end - start);
        ReadOnlySpan<T> values = _values.AsSpan(start, end - start);
        int found = 0;
'''+body+'''        return found;
    }

'''
        marker='    /// <inheritdoc/>\n    public List<T> Search'
        assert text.count(marker)==1;text=text.replace(marker,helper+marker)
        build_library(name,text);check_library(name)
        (REPORT/f'{name}-PackedRTree.cs').write_text(text,encoding='utf8')
    selected=json.loads((REPORT/'caller-selection.json').read_text())['selected']
    records={}
    for name in ('original','bucket10','bucket12','fused','fused-avx'):
        out=ROOT/f'algorithm-{name}';shutil.copytree(ROOT/f'caller-{selected}',out)
        shutil.copyfile(ROOT/f'library-{name}/Tedd.RTree.dll',out/'Tedd.RTree.dll')
        records[name]=dict(caller=sha(out/'Bench.dll'),library=sha(out/'Tedd.RTree.dll'))
        run([DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',ROOT/'retained/fixture-1000-uniform.txt','packed'],
            f'jit-algorithm-{name}.txt',dict(ENV,DOTNET_JitDisasm='*SearchLevel* *SearchLeaf* *Sort* *b__2*',
                                          DOTNET_JitDisasmAssemblies='Tedd.RTree Bench'))
    save('algorithm-builds.json',dict(common_caller=selected,variants=records))
    print('Algorithm variants built and validated; emitted code retained.',flush=True)

def refine_fusion():
    selected=json.loads((REPORT/'caller-selection.json').read_text())['selected']
    initial=REPORT/'algorithm-builds.json';shutil.copyfile(initial,REPORT/'algorithm-builds-initial.json')
    records=json.loads(initial.read_text())
    for old,name in (('fused','fused2'),('fused-avx','fused-avx2')):
        text=(ROOT/f'source-{old}/PackedRTree.cs').read_text()
        marker='''        int level = _starts.Length - 1;
        return SearchLevel'''
        assert text.count(marker)==1
        text=text.replace(marker,'''        int level = _starts.Length - 1;
        if (level == 0) return SearchLeaf(0, Count, in bounds, results);
        return SearchLevel''',1)
        method=text.index('    private int SearchLevel(')
        first=text.index('        if (level == 0)\n',method)
        then=text.index('        else\n        {\n',first)+len('        else\n        {\n')
        end=text.index('        return found;',then)
        body=text[then:end]
        assert body.endswith('        }\n')
        body=body[:-len('        }\n')]
        body='\n'.join(line[4:] if line.startswith('    ') else line for line in body.split('\n'))
        text=text[:first]+body+text[end:]
        build_library(name,text);check_library(name)
        (REPORT/f'{name}-PackedRTree.cs').write_text(text,encoding='utf8')
        out=ROOT/f'algorithm-{name}';shutil.copytree(ROOT/f'caller-{selected}',out)
        shutil.copyfile(ROOT/f'library-{name}/Tedd.RTree.dll',out/'Tedd.RTree.dll')
        records['variants'][name]=dict(caller=sha(out/'Bench.dll'),library=sha(out/'Tedd.RTree.dll'))
        run([DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',ROOT/'retained/fixture-1000-uniform.txt','packed'],
            f'jit-algorithm-{name}.txt',dict(ENV,DOTNET_JitDisasm='*SearchLevel* *SearchLeaf* *b__2*',
                                          DOTNET_JitDisasmAssemblies='Tedd.RTree Bench'))
    save('algorithm-builds.json',records)
    print('Pre-data fusion routing refinement validated; actual helper/body code retained.',flush=True)

def value_query():
    text=(ROOT/'source-fused2/PackedRTree.cs').read_text()
    old='private int SearchLevel(int level, int start, int end, in Rectangle bounds, List<T> results)'
    assert text.count(old)==1
    text=text.replace(old,old.replace('in Rectangle bounds','Rectangle bounds'),1)
    name='fused-value';build_library(name,text);check_library(name)
    (REPORT/f'{name}-PackedRTree.cs').write_text(text,encoding='utf8')
    selected=json.loads((REPORT/'caller-selection.json').read_text())['selected']
    out=ROOT/f'algorithm-{name}';shutil.copytree(ROOT/f'caller-{selected}',out)
    shutil.copyfile(ROOT/f'library-{name}/Tedd.RTree.dll',out/'Tedd.RTree.dll')
    run([DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',ROOT/'retained/fixture-1000-uniform.txt','packed'],
        f'jit-algorithm-{name}.txt',dict(ENV,DOTNET_JitDisasm='*SearchLevel* *SearchLeaf* *b__2*',DOTNET_JitDisasmAssemblies='Tedd.RTree Bench'))
    records=json.loads((REPORT/'algorithm-builds.json').read_text())
    records['variants'][name]=dict(caller=sha(out/'Bench.dll'),library=sha(out/'Tedd.RTree.dll'))
    save('algorithm-builds.json',records)

def main():
    ROOT.mkdir(parents=True,exist_ok=True)
    k=ctypes.WinDLL('kernel32',use_last_error=True);k.CreateMutexW.restype=ctypes.c_void_p
    k.WaitForSingleObject.argtypes=[ctypes.c_void_p,ctypes.c_uint];k.ReleaseMutex.argtypes=[ctypes.c_void_p];k.CloseHandle.argtypes=[ctypes.c_void_p]
    k.GetCurrentProcess.restype=ctypes.c_void_p;k.SetProcessAffinityMask.argtypes=[ctypes.c_void_p,ctypes.c_size_t]
    mutex=k.CreateMutexW(None,False,'Global\\Tedd.RTree.PerformanceHost')
    if k.WaitForSingleObject(mutex,1000) not in (0,0x80):raise RuntimeError('Performance host busy')
    try:
        if not k.SetProcessAffinityMask(k.GetCurrentProcess(),4):raise ctypes.WinError(ctypes.get_last_error())
        if sys.argv[1]=='prepare':restore()
        elif sys.argv[1]=='resume-prepare':finish_prepare()
        elif sys.argv[1]=='caller':measure('caller',['old','early','typed','rust'],191081);select_caller()
        elif sys.argv[1]=='validate-callers':validate_callers()
        elif sys.argv[1]=='build-algorithms':algorithms()
        elif sys.argv[1]=='refine-fusion':refine_fusion()
        elif sys.argv[1]=='value-query':value_query()
        elif sys.argv[1]=='algorithms':
            modes=['original','bucket10','bucket12','fused2','fused-avx2','fused-value','rust']
            measure('algorithms',modes,191082,{m:f'algorithm-{m}' for m in modes if m!='rust'})
        else:raise ValueError(sys.argv[1])
    finally:k.ReleaseMutex(mutex);k.CloseHandle(mutex)

if __name__=='__main__':main()
