"""Preserve exact research sources/dependencies/binaries without scratch caches."""
import sys
sys.dont_write_bytecode = True
import hashlib
import json
import os
import zipfile
import study as r

NAME = 'reproduction-20261019-r22'
PREFIXES = ('algorithm-', 'backend-cut-', 'caller-', 'confirm-', 'goal-', 'library-',
            'register-caller-', 'short-', 'single-', 'source-', 'tests-')
DIRECTORIES = {'comparison-caller', 'construction-pair', 'layout-dump', 'layouts',
               'native-bounds-caller', 'retained', 'tests'}
EXTENSIONS = {'.cs', '.csproj', '.json', '.dll', '.pdb', '.xml', '.txt', '.exe', '.zip',
              '.rs', '.toml', '.lock', '.md', '.props', '.targets'}


def main():
    destination = r.REPORT / (NAME + '.zip')
    assert not destination.exists(), 'Do not replace an existing provenance archive.'
    staged = r.ROOT / (NAME + '.zip')
    files = []
    for top in r.ROOT.iterdir():
        if top.is_file() and top.suffix in {'.cs', '.csproj', '.json'}:
            files.append(top)
        elif top.is_dir() and (top.name in DIRECTORIES or top.name.startswith(PREFIXES)):
            files += [p for p in top.rglob('*') if p.is_file() and p.suffix.lower() in EXTENSIONS
                      and not any(x in ('obj', 'bin', '.git', '__pycache__') for x in p.relative_to(top).parts)]
    records, blobs = {}, set()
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
        assert z.testzip() is None
        assert json.loads(z.read('files.json')) == records
        for name, record in records.items():
            data = z.read('blobs/' + record['sha256'])
            assert len(data) == record['bytes'] and hashlib.sha256(data).hexdigest() == record['sha256']
    archive_hash = r.sha(staged)
    os.replace(staged, destination)
    r.save(NAME + '.manifest.json', dict(archive_sha256=archive_hash, files=records,
        unique_blobs=len(blobs), verified=True, workspace=str(r.ROOT), runtime='CoreCLR 10.0.13',
        replay='Read files.json from ZIP; each relative path maps to blobs/<sha256>. Restore only beneath the designated research workspace after checking paths, sizes and hashes. Run retained DLLs with dotnet exec --fx-version 10.0.13. Complete protocol/order/environment/caller and fixture identities are in this research directory. Build commands are retained in launches.jsonl. Existing phase drivers intentionally reject reuse of completed output directories.',
        exclusions='Compiler temp folders, artifact caches, NuGet/user CLI caches and unrelated files; no evidence logs are deleted. Research drivers and observations remain in this repository.',
        disposition='Research checkpoint only, not adopted or published; active workspace remains required for unresolved scalar-consumer localization.'))
    print(json.dumps(dict(files=len(records), unique_blobs=len(blobs), archive_bytes=destination.stat().st_size,
                          sha256=archive_hash, verified=True)))


if __name__ == '__main__':
    main()
