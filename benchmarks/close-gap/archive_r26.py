"""Incremental immutable provenance for D23-D24 and the additive R25-R26 prototype."""
import sys
sys.dont_write_bytecode = True
import hashlib
import json
import os
import zipfile
import study as r

NAME = 'reproduction-20261019-r26'
PARENT = 'reproduction-20261019-r22'
PREFIXES = ('consumer-clock-', 'duration-', 'specialized-', 'host-load-', 'host-specialized-')
EXACT = {'source-specialized', 'library-specialized'}
EXTENSIONS = {'.cs', '.csproj', '.json', '.jsonl', '.dll', '.pdb', '.xml', '.txt', '.exe', '.props', '.targets'}


def main():
    destination = r.REPORT / (NAME + '.zip')
    assert not destination.exists(), 'Do not replace an existing provenance archive.'
    parent = json.loads((r.REPORT / (PARENT + '.manifest.json')).read_text())
    assert r.sha(r.REPORT / (PARENT + '.zip')) == parent['archive_sha256']
    files = []
    for top in r.ROOT.iterdir():
        if top.is_file() and top.suffix in ('.cs', '.csproj', '.json'):
            files.append(top)
        elif top.is_dir() and (top.name in EXACT or top.name.startswith(PREFIXES)):
            files += [p for p in top.rglob('*') if p.is_file()
                      and (p.suffix.lower() in EXTENSIONS or top.name.startswith('host-'))
                      and not any(x in ('obj', 'bin', '.git', '__pycache__') for x in p.relative_to(top).parts)]
    records, blobs = {}, set()
    staged = r.ROOT / (NAME + '.zip')
    with zipfile.ZipFile(staged, 'x', compression=zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for p in sorted(files):
            assert p.resolve().is_relative_to(r.ROOT.resolve())
            data = p.read_bytes()
            digest = hashlib.sha256(data).hexdigest()
            records[p.relative_to(r.ROOT).as_posix()] = dict(sha256=digest, bytes=len(data))
            if digest not in blobs:
                z.writestr('blobs/' + digest, data)
                blobs.add(digest)
        z.writestr('files.json', json.dumps(records, indent=2))
    with zipfile.ZipFile(staged) as z:
        assert z.testzip() is None and json.loads(z.read('files.json')) == records
        for record in records.values():
            data = z.read('blobs/' + record['sha256'])
            assert len(data) == record['bytes'] and hashlib.sha256(data).hexdigest() == record['sha256']
    digest = r.sha(staged)
    os.replace(staged, destination)
    r.save(NAME + '.manifest.json', dict(archive_sha256=digest, files=records,
        unique_blobs=len(blobs), verified=True, parent_archive=PARENT + '.zip',
        parent_sha256=parent['archive_sha256'], workspace=str(r.ROOT),
        replay='Restore parent and then this incremental files.json, mapping each relative path to blobs/<sha256>. Verify paths, sizes and hashes before writing beneath the designated task workspace. Repository drivers, protocols and logs bind sources, inputs, runtime and executable identities. Existing phase drivers reject completed output paths.',
        exclusions='Compiler/cache/obj/bin folders and unrelated artifacts. This archive retains host pilots, including the rejected expensive observer pilot; no trial is excluded.',
        disposition='Research checkpoint on main. Production src unchanged, additive prototype unadopted. Workspace is still needed for remaining confirmation and the active parent goal.'))
    print(json.dumps(dict(files=len(records), unique_blobs=len(blobs), bytes=destination.stat().st_size,
                          sha256=digest, verified=True)))


if __name__ == '__main__':
    main()
