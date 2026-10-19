"""R27: fixed-budget High-priority scalar/FullOpts/fallback confirmation."""
import sys
sys.dont_write_bytecode = True
import csv
import ctypes
import json
import random
import shutil
import subprocess
import time
from pathlib import Path
import study as r

PHASE = 'specialized-high-confirmation'
SETTINGS = {
    'fullopts': dict(consumer='normalized', tiering=False, hardware='1', modes=['original', 'specialized', 'rust']),
    'legacy': dict(consumer='legacy', tiering=True, hardware='1', modes=['original', 'specialized', 'rust']),
    'fallback': dict(consumer='normalized', tiering=False, hardware='0', modes=['original', 'specialized']),
}


def main():
    k = ctypes.WinDLL('kernel32', use_last_error=True)
    k.CreateMutexW.restype = ctypes.c_void_p
    k.WaitForSingleObject.argtypes = [ctypes.c_void_p, ctypes.c_uint]
    k.ReleaseMutex.argtypes = [ctypes.c_void_p]
    k.CloseHandle.argtypes = [ctypes.c_void_p]
    k.GetCurrentProcess.restype = ctypes.c_void_p
    k.SetProcessAffinityMask.argtypes = [ctypes.c_void_p, ctypes.c_size_t]
    lock = k.CreateMutexW(None, False, 'Global\\Tedd.RTree.PerformanceHost')
    if k.WaitForSingleObject(lock, 1000) not in (0, 0x80):
        raise RuntimeError('Performance host busy')
    monitor = None
    try:
        if not k.SetProcessAffinityMask(k.GetCurrentProcess(), 4):
            raise ctypes.WinError(ctypes.get_last_error())
        dest = r.REPORT / PHASE
        dest.mkdir(exist_ok=False)
        host = r.ROOT / f'host-{PHASE}'
        old = json.loads((r.REPORT / 'goal-builds.json').read_text())
        specialized = json.loads((r.REPORT / 'specialized-builds.json').read_text())
        previous = json.loads((r.REPORT / 'specialized-high-default/protocol.json').read_text())
        paths = {(consumer, mode): r.ROOT / (f'goal-{consumer}-original' if mode == 'original' else f'specialized-{consumer}')
                 for consumer in ('normalized', 'legacy') for mode in ('original', 'specialized')}
        binaries = {}
        for (consumer, mode), p in paths.items():
            actual = dict(caller=r.sha(p / 'Bench.dll'), library=r.sha(p / 'Tedd.RTree.dll'))
            expected = old['identities'][consumer]['original'] if mode == 'original' else specialized['identities'][consumer]
            assert actual == expected, ('Executable drift', consumer, mode)
            binaries[f'{consumer}-{mode}'] = actual
        fixtures = {p.name: r.sha(p) for p in (r.ROOT / 'retained').glob('fixture-*.txt')}
        assert fixtures == previous['fixtures']
        native = r.ROOT / 'retained/native/target/release/packed-worker.exe'
        assert r.sha(native) == previous['native']
        runtime = Path('C:/Program Files/dotnet/shared/Microsoft.NETCore.App/10.0.13')
        runtime_hashes = {p: r.sha(runtime / p) for p in ('coreclr.dll', 'clrjit.dll', 'System.Private.CoreLib.dll')}
        assert runtime_hashes == previous['runtime_hashes']
        assert all(r.sha(r.REPO / 'src/Tedd.RTree' / p) == h for p, h in specialized['original_source'].items())
        jobs = [(b, regime, n, d, mode) for b in range(3) for regime, s in SETTINGS.items()
                for n in (1000, 10000, 100000) for d in ('uniform', 'clustered') for mode in s['modes']]
        assert len(jobs) == 144
        random.Random(191107).shuffle(jobs)
        monitor = subprocess.Popen([sys.executable, str(r.REPO / 'benchmarks/close-gap/host_monitor.py'), str(host), '2400'],
            cwd=r.ROOT, env=r.ENV, stdout=subprocess.PIPE, stderr=subprocess.PIPE, creationflags=subprocess.CREATE_NO_WINDOW)
        with (r.REPORT / 'launches.jsonl').open('a', encoding='utf8') as f:
            f.write(json.dumps(dict(pid=monitor.pid, launch_ns=time.time_ns(), command=['host_monitor.py', str(host), '2400'],
                log=f'{PHASE}/host-monitor.txt', requested_priority='BelowNormal/monitor')) + '\n')
        deadline = time.monotonic() + 30
        while not (host / 'ready').exists():
            if monitor.poll() is not None:
                raise RuntimeError(('Monitor exited before ready', monitor.communicate()))
            if time.monotonic() > deadline:
                raise RuntimeError('Monitor readiness timeout; no benchmark started')
            time.sleep(.1)
        identity = json.loads((host / 'identity.json').read_text())
        assert identity['target_core']['logical'] == [2, 3] and identity['monitor_logical'] not in (2, 3)
        r.save(f'{PHASE}/protocol.json', dict(jobs=jobs, seed=191107, settings=SETTINGS,
            driver=r.sha(__file__), common_driver=r.sha(r.REPO / 'benchmarks/close-gap/study.py'),
            host_observer=r.sha(r.REPO / 'benchmarks/close-gap/host_monitor.py'), host_identity=identity,
            binaries=binaries, native=r.sha(native), fixtures=fixtures, runtime='10.0.13', runtime_hashes=runtime_hashes,
            source_unchanged=True, priority='High creation flag; retained OS handle queried around communicate, not continuous sampling',
            affinity=4, observer='No target profiler/disassembly. Separate-physical-core lightweight host sampler at 1Hz; process inventories outside all workers.',
            warmup='Legacy: managed mixed three-second warmup, tiering/PGO on. Fullopts/fallback: original retained FullOpts harness, no explicit mixed warmup, tiering/PGO off.',
            calibration_us=dict(managed_build=1000000, managed_queries=100000, native_all=100000),
            primary='Each FullOpts/legacy regime separately: specialized <=.90x static Rust in all12 build/complete-query medians. All three regimes: every specialized/original whole-operation ratio <=1.10.',
            budget='Exactly144 workers, three per regime/fixture/mode. One shared shuffled order; no retries, exclusions, sample expansion or old/new cell splicing.',
            host_policy=previous['host_policy'], inference=previous['inference'],
            qualification='External rig: native comparison and dependency-library source treatment; separate from DotNetLab entry-assembly normal-build promotion. Fixed retained validated binaries; not a new-build confirmation.'))
        shutil.copyfile(__file__, dest / 'driver.py.txt')
        print('Starting144 fixed High-priority confirmation workers; host sampler ready.', flush=True)
        samples = []
        for i, (block, regime, n, distribution, mode) in enumerate(jobs):
            if monitor.poll() is not None:
                raise RuntimeError('Monitor ended early; preserve evidence, no restart')
            s = SETTINGS[regime]
            fixture = r.ROOT / f'retained/fixture-{n}-{distribution}.txt'
            env = dict(r.ENV, DOTNET_TieredCompilation='1' if s['tiering'] else '0',
                       DOTNET_TieredPGO='1' if s['tiering'] else '0', DOTNET_EnableHWIntrinsic=s['hardware'])
            cmd = [native, fixture, 'static'] if mode == 'rust' else [r.DOTNET, 'exec', '--fx-version', '10.0.13',
                paths[s['consumer'], mode] / 'Bench.dll', fixture, 'packed'] + (['warm'] if s['tiering'] else [])
            log = f'{PHASE}/{i:03d}.txt'
            out = r.run(cmd, log, env, high_priority=True)
            meta = json.loads((r.REPORT / (log + '.process.json')).read_text())
            assert meta['before']['affinity'] == meta['after']['affinity'] == 4
            text = (r.REPORT / log).read_text()
            assert 'validated=64' in text and (mode == 'rust' or 'validated-groups=4' in text)
            for operation, us, reps, alloc in csv.reader(out.splitlines()):
                samples.append(dict(block=block, regime=regime, size=n, distribution=distribution, mode=mode,
                    operation=operation, us=float(us), repetitions=int(reps), allocated=None if alloc == 'NA' else float(alloc), log=log))
            r.save(f'{PHASE}/samples.json', samples)
            print(f'Confirmation {i+1}/{len(jobs)} {regime} {mode} {n} {distribution}', flush=True)
        for regime, s in SETTINGS.items():
            r.summarize(f'{PHASE}/{regime}', [x for x in samples if x['regime'] == regime], s['modes'], 3)
        r.save(f'{PHASE}/completed.json', dict(workers=144, completed_ns=time.time_ns()))
    finally:
        try:
            if monitor is not None:
                host = r.ROOT / f'host-{PHASE}'
                if host.exists():
                    (host / 'stop').write_text('stop', encoding='ascii')
                try:
                    out, err = monitor.communicate(timeout=30)
                except subprocess.TimeoutExpired:
                    monitor.kill()
                    monitor.wait()
                    raise RuntimeError('Owned monitor shutdown timeout; coverage incomplete')
                dest = r.REPORT / PHASE
                (dest / 'host-monitor.txt').write_bytes(out + b'\nSTDERR:\n' + err)
                if host.exists():
                    target = dest / 'host-load'
                    target.mkdir(exist_ok=False)
                    for p in host.iterdir():
                        if p.is_file():
                            shutil.copyfile(p, target / p.name)
                if monitor.returncode != 0:
                    raise RuntimeError(('Owned monitor failed', monitor.returncode))
        finally:
            k.ReleaseMutex(lock)
            k.CloseHandle(lock)


if __name__ == '__main__':
    main()
