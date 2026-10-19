"""Localize the retained legacy failure; diagnostics never replace quiet samples."""
import sys
sys.dont_write_bytecode = True
import ctypes
import difflib
import shutil
import study as r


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
    try:
        if not k.SetProcessAffinityMask(k.GetCurrentProcess(), 4):
            raise ctypes.WinError(ctypes.get_last_error())
        phase = 'legacy-large-diagnostic'
        dest = r.REPORT / phase
        dest.mkdir(exist_ok=False)
        jobs = [(tiered, mode, d) for tiered in (True, False)
                for mode in ('original', 'candidate') for d in ('uniform', 'clustered')]
        original = (r.ROOT / 'source-goal-original/PackedRTree.cs').read_text()
        fallback = (r.ROOT / 'source-goal-candidate/FallbackPackedRTree.cs').read_text()
        renamed = original.replace('PackedRTree', 'FallbackPackedRTree')
        delta = '\n'.join(difflib.unified_diff(renamed.splitlines(), fallback.splitlines(),
                                             fromfile='renamed original', tofile='candidate fallback'))
        (dest / 'fallback-source-diff.txt').write_text(delta, encoding='utf8')
        r.save(f'{phase}/protocol.json', dict(jobs=jobs, driver=r.sha(__file__),
            purpose='Diagnostic cut for legacy 10k failure; every emitted timing excluded from quiet comparisons.',
            predictions=dict(tiering='If tier/PGO is involved, slow legacy code should differ in versions or generated caller/consumer code; FullOpts removes that source of variation.',
                             algorithm='Different traversal/algorithm is contradicted if fallback source and actual SearchLevel match; wrapper/caller changes remain possible.',
                             neither='Identical relevant code and persistent loss would require a different measured cut; no GC/PMU/load attribution follows.'),
            runtime='10.0.13', affinity=4, hardware_intrinsics='1', observer='JitDisasm',
            warmup_seconds=3, source_delta=delta,
            callers={m:dict(caller=r.sha(r.ROOT/f'goal-legacy-{m}/Bench.dll'),
                            library=r.sha(r.ROOT/f'goal-legacy-{m}/Tedd.RTree.dll'))
                     for m in ('original', 'candidate')},
            fixture_hashes={d:r.sha(r.ROOT/f'retained/fixture-10000-{d}.txt') for d in ('uniform','clustered')}))
        shutil.copyfile(__file__, dest / 'driver.py.txt')
        for tiered, mode, d in jobs:
            log = f'{phase}/{mode}-{d}-tier{int(tiered)}.txt'
            env = dict(r.ENV, DOTNET_TieredCompilation=str(int(tiered)),
                       DOTNET_TieredPGO=str(int(tiered)), DOTNET_EnableHWIntrinsic='1',
                       DOTNET_JitDisasm='*Search* *b__* *Query* *Run*',
                       DOTNET_JitDisasmAssemblies='Tedd.RTree Bench')
            r.run([r.DOTNET, 'exec', '--fx-version', '10.0.13',
                   r.ROOT/f'goal-legacy-{mode}/Bench.dll',
                   r.ROOT/f'retained/fixture-10000-{d}.txt', 'packed'] + (['warm'] if tiered else []), log, env)
            text = (r.REPORT / log).read_text()
            assert 'validated=64' in text and 'validated-groups=4' in text
            print('Legacy large diagnostic:', mode, d, 'tiered', tiered, flush=True)
    finally:
        k.ReleaseMutex(lock)
        k.CloseHandle(lock)


if __name__ == '__main__':
    main()
