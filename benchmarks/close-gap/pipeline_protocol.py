"""R33 preparation: callback priming/deferred output/matched block durations."""
import sys
sys.dont_write_bytecode=True
import csv,ctypes,json,math,os,posixpath,shutil,stat,subprocess,tomllib,zipfile
from pathlib import Path,PurePosixPath
import study as r

NATIVE=r.ROOT/'pipeline-native'
RUSTBIN=Path('C:/Users/tedd/.rustup/toolchains/stable-x86_64-pc-windows-msvc/bin')


def rust_environment():
    env=dict(r.ENV,CARGO_HOME=str(NATIVE/'cargo-home'),CARGO_TARGET_DIR=str(NATIVE/'target'),
        RUSTC=str(RUSTBIN/'rustc.exe'),RUSTDOC=str(RUSTBIN/'rustdoc.exe'),RUSTFLAGS='-C target-cpu=native',
        RUSTC_WRAPPER='',RUSTC_WORKSPACE_WRAPPER='')
    env['PATH']=str(RUSTBIN)+os.pathsep+env['PATH']
    for name in ('CARGO_ENCODED_RUSTFLAGS','RUSTC_BOOTSTRAP','RUSTC_STAGE','OUT_DIR','ENSURE_NO_PANIC'):
        env.pop(name,None)
    return env


def prepare_native(resume=False):
    assert not (r.REPORT/'pipeline-native-preparation.json').exists()
    NATIVE.mkdir(exist_ok=resume)
    (NATIVE/'cargo-home').mkdir(exist_ok=resume)
    manifest=json.loads((r.OLD/'reproduction.manifest.json').read_text())['files']
    lock=json.loads((r.REPO/'benchmarks/cross-language/sources.lock.json').read_text())
    commits={x['name']:x['commit'] for x in lock['sources']}
    archives={}
    for short,name in [('geo','geo-index'),('static','static-aabb')]:
        archive=r.ROOT/f'retained/{short}.zip'
        assert r.sha(archive)==manifest[f'retained/{short}.zip']['sha256']
        dest=NATIVE/name
        dest.mkdir(exist_ok=resume)
        with zipfile.ZipFile(archive) as z:
            tops={PurePosixPath(x.filename).parts[0] for x in z.infolist()}
            assert len(tops)==1
            top=next(iter(tops))
            assert commits[name] in top,(name,top)
            links=[]
            def read_entry(entry_name,seen=()):
                assert entry_name not in seen
                item=z.getinfo(entry_name)
                if stat.S_ISLNK(item.external_attr>>16):
                    link=z.read(item).decode('utf8')
                    assert not link.startswith(('/','\\')) and ':' not in link and '\\' not in link
                    resolved=posixpath.normpath(posixpath.join(posixpath.dirname(entry_name),link))
                    assert PurePosixPath(resolved).parts[0]==top and '..' not in PurePosixPath(resolved).parts
                    links.append(dict(path=entry_name,target=resolved))
                    return read_entry(resolved,seen+(entry_name,))
                assert not item.is_dir()
                return z.read(item)
            for entry in z.infolist():
                parts=PurePosixPath(entry.filename).parts
                assert parts[0]==top and '..' not in parts and not entry.filename.startswith(('/','\\'))
                relative=Path(*parts[1:])
                target=(dest/relative).resolve()
                assert target.is_relative_to(dest.resolve())
                if entry.is_dir():target.mkdir(parents=True,exist_ok=True)
                else:
                    data=read_entry(entry.filename)
                    target.parent.mkdir(parents=True,exist_ok=True)
                    if target.exists():assert target.is_file() and target.read_bytes()==data
                    else:target.write_bytes(data)
        archives[name]=dict(commit=commits[name],archive=r.sha(archive),root=top,materialized_links=links)
    source=NATIVE/'native';(source/'src').mkdir(parents=True,exist_ok=resume)
    for file_name in ('Cargo.toml','Cargo.lock','src/lib.rs'):
        old=r.ROOT/'retained/native'/file_name
        assert r.sha(old)==manifest['retained/native/'+file_name]['sha256']
        target=source/file_name
        if target.exists():assert r.sha(target)==r.sha(old)
        else:shutil.copyfile(old,target)
    shutil.copyfile(r.REPO/'benchmarks/close-gap/PipelineWorker.rs',source/'src/main.rs')
    r.save('pipeline-native-preparation.json',dict(archives=archives,
        files={str(p.relative_to(NATIVE)):r.sha(p) for p in NATIVE.rglob('*') if p.is_file()},
        wrapper_only_change=True,compiler=str(RUSTBIN/'rustc.exe'),cargo=str(RUSTBIN/'cargo.exe')))
    r.run([RUSTBIN/'rustc.exe','--version','--verbose'],'pipeline-rustc-version.txt',rust_environment())
    r.run([RUSTBIN/'cargo.exe','--version'],'pipeline-cargo-version.txt',rust_environment())
    print('Pinned source archives verified/extracted; native wrapper prepared, compiler identities retained. No dependency build executed.',flush=True)


def fetch_native():
    assert (r.REPORT/'pipeline-native-preparation.json').exists()
    r.run([RUSTBIN/'cargo.exe','fetch','--locked','--manifest-path',NATIVE/'native/Cargo.toml'],
        'pipeline-native-fetch.txt',rust_environment())
    rows=[]
    for manifest in NATIVE.rglob('Cargo.toml'):
        data=tomllib.loads(manifest.read_text(encoding='utf8'))
        package=data.get('package',{})
        script=package.get('build')
        if script is False:continue
        script=manifest.parent/(script if isinstance(script,str) else 'build.rs')
        if script.exists():
            assert script.resolve().is_relative_to(NATIVE.resolve())
            rows.append(dict(package=package.get('name'),manifest=str(manifest.relative_to(NATIVE)),
                script=str(script.relative_to(NATIVE)),sha256=r.sha(script)))
    r.save('pipeline-native-buildscripts.json',rows)
    print(json.dumps(dict(fetched=True,scripts=rows)),flush=True)


def build_managed():
    identities={}
    for backend in ('original','specialized'):
        library=r.ROOT/('library-goal-original' if backend=='original' else 'library-specialized')/'Tedd.RTree.dll'
        for consumer in ('normalized','legacy'):
            base=(r.ROOT/f'Specialized-{consumer}.cs').read_text()
            if backend=='original':
                assert base.count('return PackedRTree.Create(entries);')==1
                base=base.replace('return PackedRTree.Create(entries);','return new PackedRTree<int>(entries);',1)
            begin=base.index('\nvoid Measure(')
            end=base.index('GC.KeepAlive(buildSink);',begin)
            fragment=(r.REPO/'benchmarks/close-gap/PipelineMeasure.cs.fragment').read_text()
            text=base[:begin]+'\n'+fragment+'\n'+base[end:]
            source=r.ROOT/f'Pipeline-{backend}-{consumer}.cs'
            source.write_text(text,encoding='utf8')
            (r.REPORT/source.name).write_text(text,encoding='utf8')
            refs=''.join(f'<Reference Include="{p.stem}"><HintPath>{p}</HintPath></Reference>'
                for p in (r.ROOT/'comparison-caller').glob('*.dll') if p.name not in ('Bench.dll','Tedd.RTree.dll'))
            refs+=f'<Reference Include="Tedd.RTree"><HintPath>{library}</HintPath></Reference>'
            items=[source,r.REPO/'benchmarks/close-gap/PipelineObservation.cs',r.REPO/'benchmarks/mutable-packed/NativeBench.cs']
            if consumer=='normalized':items.append(r.ROOT/'Checksum-old.cs')
            project=r.ROOT/f'Pipeline-{backend}-{consumer}.csproj'
            out=r.ROOT/f'pipeline-{backend}-{consumer}'
            r.project(project,items,refs)
            r.run([r.DOTNET,'build',project,'-c','Release','--artifacts-path',r.ROOT/f'artifacts-pipeline-{backend}-{consumer}',
                '-o',out,'-p:UseSharedCompilation=false'],f'build-pipeline-{backend}-{consumer}.txt')
            assert r.sha(out/'Tedd.RTree.dll')==r.sha(library)
            identities[f'{backend}-{consumer}']=dict(caller=r.sha(out/'Bench.dll'),library=r.sha(library),source=r.sha(source))
            for hw in ('1','0'):
                for n in (1000,10000,100000):
                    for d in ('uniform','clustered'):
                        log=f'pipeline-validation/{backend}-{consumer}-{n}-{d}-hw{hw}.txt'
                        r.run([r.DOTNET,'exec','--fx-version','10.0.13',out/'Bench.dll',r.ROOT/f'retained/fixture-{n}-{d}.txt','packed','validate'],
                            log,dict(r.ENV,DOTNET_EnableHWIntrinsic=hw),high_priority=True)
                        assert 'validated-groups=4' in (r.REPORT/log).read_text()
    r.save('pipeline-managed-builds.json',dict(identities=identities,library_source_changed=False,
        fragment=r.sha(r.REPO/'benchmarks/close-gap/PipelineMeasure.cs.fragment'),
        record=r.sha(r.REPO/'benchmarks/close-gap/PipelineObservation.cs'),
        policy='Mixed3s requested by warm argument; two100ms complete callback primers,1250ms settling after each, deferred formatting; measured build1000ms/query300ms. No Tier1 guarantee.'))
    print('Four pipeline callers built; all48 exact/fallback consumer validations pass, libraries unchanged.',flush=True)


def build_native():
    rows=json.loads((r.REPORT/'pipeline-native-buildscripts.json').read_text())
    for row in rows:assert r.sha(NATIVE/row['script'])==row['sha256']
    registry=NATIVE/'cargo-home/registry/src/index.crates.io-1949cf8c6b5b557f'
    support=[registry/'libm-0.2.16/configure.rs',registry/'autocfg-1.5.1/src/lib.rs',registry/'autocfg-1.5.1/src/rustc.rs']
    configs=[]
    for parent in [r.ROOT,*r.ROOT.parents,NATIVE/'cargo-home']:
        for leaf in ('.cargo/config','.cargo/config.toml','config','config.toml'):
            p=parent/leaf
            if p.is_file():configs.append(str(p))
    assert not configs,('Unexpected Cargo configuration requires inspection',configs)
    env=rust_environment()
    vcvars=Path('C:/Program Files/Microsoft Visual Studio/18/Insiders/VC/Auxiliary/Build/vcvars64.bat')
    cmdexe=Path('C:/Windows/System32/cmd.exe')
    assert vcvars.is_file() and cmdexe.is_file()
    # Only capture the developer environment; do not expose the environment output.
    command=f'"{cmdexe}" /d /s /c ""{vcvars}" >nul && set"'
    setup=subprocess.run(command,executable=str(cmdexe),cwd=r.ROOT,env=env,capture_output=True,text=True,
        timeout=30,creationflags=subprocess.CREATE_NO_WINDOW)
    if setup.returncode:raise RuntimeError('MSVC environment setup failed; output withheld to avoid exposing inherited environment')
    for line in setup.stdout.splitlines():
        if '=' in line and not line.startswith('='):
            key,value=line.split('=',1);env[key]=value
    controlled=rust_environment()
    for key in ('TEMP','TMP','CARGO_HOME','CARGO_TARGET_DIR','RUSTC','RUSTDOC','RUSTFLAGS','RUSTC_WRAPPER','RUSTC_WORKSPACE_WRAPPER'):
        env[key]=controlled[key]
    for name in ('CARGO_ENCODED_RUSTFLAGS','RUSTC_BOOTSTRAP','RUSTC_STAGE','OUT_DIR','ENSURE_NO_PANIC'):
        env.pop(name,None)
    env['PATH']=str(RUSTBIN)+os.pathsep+env['PATH']
    env.update(CARGO_PROFILE_RELEASE_LTO='thin',CARGO_PROFILE_RELEASE_CODEGEN_UNITS='1',
        CARGO_PROFILE_RELEASE_PANIC='abort',CARGO_PROFILE_RELEASE_OPT_LEVEL='3',
        CARGO_PROFILE_RELEASE_DEBUG_ASSERTIONS='false',CARGO_PROFILE_RELEASE_OVERFLOW_CHECKS='false')
    linker=Path(shutil.which('link.exe',path=env['PATH'])).resolve()
    assert linker.is_relative_to(Path('C:/Program Files/Microsoft Visual Studio/18/Insiders').resolve())
    env['CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_LINKER']=str(linker)
    sdk=Path('C:/Program Files (x86)/Windows Kits/10/Lib/10.0.26100.0')
    additions=[sdk/'ucrt/x64',sdk/'um/x64']
    assert all(p.is_dir() for p in additions)
    env['LIB']=env.get('LIB','')+';'+ ';'.join(map(str,additions))
    target=(NATIVE/'target').resolve();target.mkdir(exist_ok=True)
    assert target.is_relative_to(NATIVE.resolve())
    out=r.run([RUSTBIN/'cargo.exe','metadata','--offline','--locked','--format-version','1',
        '--manifest-path',NATIVE/'native/Cargo.toml'],'pipeline-native-metadata.txt',env)
    metadata=json.loads(out)
    assert Path(metadata['target_directory']).resolve()==target
    assert Path(metadata['workspace_root']).resolve()==(NATIVE/'native').resolve()
    r.save('pipeline-native-resolved-build.json',dict(target_directory=str(target),workspace_root=metadata['workspace_root'],
        compiler=str(RUSTBIN/'rustc.exe'),compiler_hash=r.sha(RUSTBIN/'rustc.exe'),linker=str(linker),linker_hash=r.sha(linker),
        vcvars=str(vcvars),vcvars_hash=r.sha(vcvars),extra_sdk_libraries=list(map(str,additions)),
        inspected_buildscripts=rows,inspected_support={str(p.relative_to(NATIVE)):r.sha(p) for p in support},
        effects='Compiler feature probes/generated source in Cargo OUT_DIR beneath verified task target_directory; probe subdirectories cleaned there. No database/service/deployment/global configuration writes.',
        profile=dict(target='x86_64-pc-windows-msvc',opt_level=3,lto='thin',codegen_units=1,panic='abort',rustflags='-C target-cpu=native'),
        packages=[dict(name=p['name'],version=p['version'],manifest=p['manifest_path']) for p in metadata['packages']]))
    r.run([RUSTBIN/'cargo.exe','build','--offline','--locked','--release','--target','x86_64-pc-windows-msvc',
        '--target-dir',target,'--manifest-path',NATIVE/'native/Cargo.toml','--bin','packed-worker'],
        'build-pipeline-native.txt',env)
    binary=target/'x86_64-pc-windows-msvc/release/packed-worker.exe'
    for mode in ('static','geo-hilbert','geo-str'):
        for n in (1000,10000,100000):
            for d in ('uniform','clustered'):
                log=f'pipeline-native-validation/{mode}-{n}-{d}.txt'
                r.run([binary,r.ROOT/f'retained/fixture-{n}-{d}.txt',mode,'validate'],log,env,high_priority=True)
                assert 'validated-groups=4' in (r.REPORT/log).read_text()
    r.save('pipeline-native-build.json',dict(binary=str(binary),sha256=r.sha(binary),
        library_source=r.sha(NATIVE/'native/src/lib.rs'),wrapper=r.sha(NATIVE/'native/src/main.rs'),
        cargo_manifest=r.sha(NATIVE/'native/Cargo.toml'),cargo_lock=r.sha(NATIVE/'native/Cargo.lock'),
        algorithm_source_unchanged=True,regime='New primed-callback harness; never substituted for old Rust baseline.'))
    print('Native pipeline worker built offline; all18 exact-ID/timed-group validations pass.',flush=True)


def validate_output(text):
    lines=text.splitlines()
    managed=next((x.removeprefix('pipeline-records:') for x in lines if x.startswith('pipeline-records:')),None)
    records=json.loads(managed) if managed is not None else [json.loads(x.removeprefix('pipeline-record:'))
        for x in lines if x.startswith('pipeline-record:')]
    assert len(records)==15
    expected=[(phase,operation) for phase in ('prime0','prime1','measured')
        for operation in ('build','query0','query1','query2','query3')]
    assert [(x['Phase'],x['Operation']) for x in records]==expected
    for x in records:
        target=100000 if x['Phase']!='measured' else 1000000 if x['Operation']=='build' else 300000
        assert x['TargetMicroseconds']==target
        assert x['Repetitions']>0 and x['Repetitions']&(x['Repetitions']-1)==0
        assert math.isfinite(x['Microseconds']) and x['Microseconds']>0
        start,end=(x['StartUtcTicks'],x['EndUtcTicks']) if managed is not None else (x['StartUnixNs'],x['EndUnixNs'])
        assert end>=start
    measured=[x for x in records if x['Phase']=='measured']
    csvrows=list(csv.reader(text.split('\nSTDERR:')[0].strip().splitlines()))
    assert len(csvrows)==5
    for (operation,us,repetitions,allocation),x in zip(csvrows,measured):
        assert operation==x['Operation'] and int(repetitions)==x['Repetitions']
        assert abs(float(us)-x['Microseconds']/x['Repetitions'])<1e-8
        if managed is not None:assert abs(float(allocation)-x['Allocated']/x['Repetitions'])<1e-8
        else:assert allocation=='NA'
    return records


def smoke():
    phase='pipeline-smoke'
    assert not (r.REPORT/phase).exists()
    builds=json.loads((r.REPORT/'pipeline-managed-builds.json').read_text())
    native=json.loads((r.REPORT/'pipeline-native-build.json').read_text())
    r.save(f'{phase}/protocol.json',dict(workers=3,managed_builds=builds,native=native,driver=r.sha(__file__),
        cases=['managed-default','managed-fullopts','native-static'],fixture=r.sha(r.ROOT/'retained/fixture-1000-uniform.txt'),
        purpose='Schema/callback qualification only. All15 primer/measured records retained, no library ranking or A/A pass claim.',
        affinity=4,priority='High',target_profiler=False))
    for name in ('managed-default','managed-fullopts','native-static'):
        env=dict(r.ENV,DOTNET_TieredCompilation='1' if name=='managed-default' else '0',
            DOTNET_TieredPGO='1' if name=='managed-default' else '0',DOTNET_EnableHWIntrinsic='1')
        fixture=r.ROOT/'retained/fixture-1000-uniform.txt'
        cmd=[native['binary'],fixture,'static','warm'] if name=='native-static' else [r.DOTNET,'exec','--fx-version','10.0.13',
            r.ROOT/'pipeline-specialized-normalized/Bench.dll',fixture,'packed','warm']
        log=f'{phase}/{name}.txt'
        r.run(cmd,log,env,high_priority=True)
        text=(r.REPORT/log).read_text()
        assert 'validated=64' in text and 'validated-groups=4' in text
        records=validate_output(text)
        process=json.loads((r.REPORT/(log+'.process.json')).read_text())
        assert process['before']['affinity']==process['after']['affinity']==4
        r.save(f'{phase}/{name}.records.json',records)
        print(f'Pipeline smoke {name}: all15 records/targets/CSV/oracles agree.',flush=True)
    r.save(f'{phase}/completed.json',dict(workers=3,schema_valid=True,diagnostic_only=True))


def main():
    k=ctypes.WinDLL('kernel32',use_last_error=True)
    k.CreateMutexW.restype=ctypes.c_void_p;k.CreateMutexW.argtypes=[ctypes.c_void_p,ctypes.c_int,ctypes.c_wchar_p]
    k.WaitForSingleObject.argtypes=[ctypes.c_void_p,ctypes.c_uint];k.ReleaseMutex.argtypes=[ctypes.c_void_p];k.CloseHandle.argtypes=[ctypes.c_void_p]
    k.GetCurrentProcess.restype=ctypes.c_void_p;k.SetProcessAffinityMask.argtypes=[ctypes.c_void_p,ctypes.c_size_t]
    lock=k.CreateMutexW(None,False,'Global\\Tedd.RTree.PerformanceHost')
    if not lock:raise ctypes.WinError(ctypes.get_last_error())
    if k.WaitForSingleObject(lock,1000) not in (0,0x80):raise RuntimeError('Performance host busy')
    try:
        if not k.SetProcessAffinityMask(k.GetCurrentProcess(),4):raise ctypes.WinError(ctypes.get_last_error())
        {'prepare-native':prepare_native,'resume-native':lambda:prepare_native(True),
         'fetch-native':fetch_native,'build-managed':build_managed,'build-native':build_native,'smoke':smoke}[sys.argv[1]]()
    finally:k.ReleaseMutex(lock);k.CloseHandle(lock)


if __name__=='__main__':main()
