"""Immutable R32/R33 worker provenance, including pinned offline Cargo inputs."""
import sys
sys.dont_write_bytecode=True
import ctypes,hashlib,json,os,tomllib,zipfile
from pathlib import Path
import study as r

NAME='reproduction-20261019-r33'
PARENT='reproduction-20261019-r31'


def archive():
    destination=r.REPORT/(NAME+'.zip')
    assert not destination.exists(),'Never replace an existing archive.'
    parent=json.loads((r.REPORT/(PARENT+'.manifest.json')).read_text())
    assert r.sha(r.REPORT/(PARENT+'.zip'))==parent['archive_sha256']
    for phase in ('aa-placement-precision','pipeline-aa-precision'):
        assert json.loads((r.REPORT/phase/'completed.json').read_text())['workers']==72
    builds=json.loads((r.REPORT/'pipeline-managed-builds.json').read_text())
    files=set()
    for name,identity in builds['identities'].items():
        folder=r.ROOT/('pipeline-'+name)
        assert r.sha(folder/'Bench.dll')==identity['caller']
        assert r.sha(folder/'Tedd.RTree.dll')==identity['library']
        for suffix in ('.cs','.csproj'):
            files.add(r.ROOT/('Pipeline-'+name+suffix))
        files.update(p for p in folder.rglob('*') if p.is_file()
            and not any(x in ('obj','bin','.git') for x in p.relative_to(folder).parts))
    native=r.ROOT/'pipeline-native'
    preparation=json.loads((r.REPORT/'pipeline-native-preparation.json').read_text())
    for relative,sha in preparation['files'].items():
        p=native/relative
        assert r.sha(p)==sha,(relative,'prepared source changed')
        files.add(p)
    lock=tomllib.loads((native/'native/Cargo.lock').read_text())
    crates=0
    for package in lock['package']:
        if not package.get('source','').startswith('registry+'):continue
        matches=list((native/'cargo-home/registry/cache').glob(f'*/{package["name"]}-{package["version"]}.crate'))
        assert len(matches)==1 and r.sha(matches[0])==package['checksum'],package['name']
        files.add(matches[0]);crates+=1
    # Public sparse-index metadata permits Cargo's --offline resolution after restore.
    files.update(p for p in (native/'cargo-home/registry/index').rglob('*') if p.is_file())
    build=json.loads((r.REPORT/'pipeline-native-build.json').read_text())
    binary=Path(build['binary'])
    assert r.sha(binary)==build['sha256']
    files.add(binary)
    if binary.with_suffix('.pdb').exists():files.add(binary.with_suffix('.pdb'))
    records={};blobs=set();staged=r.ROOT/(NAME+'.zip')
    with zipfile.ZipFile(staged,'x',compression=zipfile.ZIP_DEFLATED,compresslevel=9) as z:
        for p in sorted(files):
            assert not p.is_symlink() and p.resolve().is_relative_to(r.ROOT.resolve())
            data=p.read_bytes();sha=hashlib.sha256(data).hexdigest()
            records[p.relative_to(r.ROOT).as_posix()]=dict(sha256=sha,bytes=len(data))
            if sha not in blobs:z.writestr('blobs/'+sha,data);blobs.add(sha)
        z.writestr('files.json',json.dumps(records,indent=2))
    with zipfile.ZipFile(staged) as z:
        assert z.testzip() is None and json.loads(z.read('files.json'))==records
        for record in records.values():
            data=z.read('blobs/'+record['sha256'])
            assert len(data)==record['bytes'] and hashlib.sha256(data).hexdigest()==record['sha256']
    digest=r.sha(staged);os.replace(staged,destination)
    r.save(NAME+'.manifest.json',dict(archive_sha256=digest,files=records,
        unique_blobs=len(blobs),verified=True,parent_archive=PARENT+'.zip',parent_sha256=parent['archive_sha256'],
        workspace=str(r.ROOT),locked_registry_crates=crates,
        replay='Restore all parent archives then these relative paths from blobs/<sha256>, validating paths, sizes and hashes beneath the designated task workspace. Copy repository helper sources to their bound paths. Compiler/runtime/linker identities and exact invocations are retained in the build manifests. Completed-output guards prevent accidental reruns.',
        exclusions='Cargo compilation intermediates, unpacked registry sources (verified .crate inputs retained), compiler/SDK executables, build artifact caches and unrelated files. R32 workers are retained in the parent chain; host files and raw worker logs are durable repository evidence.',
        disposition='R32 and R33 both fail complete placement precision gates. No source adoption or repaired earlier result. Research checkpoint on original main; task workspace remains needed by unresolved parent research.'))
    print(json.dumps(dict(files=len(records),unique_blobs=len(blobs),crates=crates,
        bytes=destination.stat().st_size,sha256=digest,verified=True)),flush=True)


def main():
    k=ctypes.WinDLL('kernel32',use_last_error=True)
    k.CreateMutexW.restype=ctypes.c_void_p;k.CreateMutexW.argtypes=[ctypes.c_void_p,ctypes.c_int,ctypes.c_wchar_p]
    k.WaitForSingleObject.argtypes=[ctypes.c_void_p,ctypes.c_uint]
    k.ReleaseMutex.argtypes=[ctypes.c_void_p];k.CloseHandle.argtypes=[ctypes.c_void_p]
    lock=k.CreateMutexW(None,False,'Global\\Tedd.RTree.PerformanceHost')
    if not lock:raise ctypes.WinError(ctypes.get_last_error())
    if k.WaitForSingleObject(lock,1000) not in (0,0x80):raise RuntimeError('Performance host busy')
    try:archive()
    finally:k.ReleaseMutex(lock);k.CloseHandle(lock)


if __name__=='__main__':main()
