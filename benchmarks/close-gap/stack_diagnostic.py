"""D28: bounded sampled-thread-stack/code localization, never promotion timing."""
import sys
sys.dont_write_bytecode = True
import csv, ctypes, json, random, shutil, subprocess, time
from pathlib import Path
import psutil
import study as r

PHASE = 'scalar-stack-diagnostic'
CLI = Path('C:/Users/tedd/.dotnet/tools/dotnet-trace.exe')
TOOL_DIR = CLI.parent / '.store/dotnet-trace/10.0.731102/dotnet-trace/10.0.731102/tools/net8.0/any'


def build():
    clock = (r.REPO / 'benchmarks/close-gap/BlockClocks.cs').read_text()
    clock = clock.replace('long WallTicks);', 'long WallTicks, long UtcTicks);', 1)
    clock = clock.replace('double ProcessMs, int Gen0, int Gen1, int Gen2);',
        'double ProcessMs, int Gen0, int Gen1, int Gen2, long StartUtcTicks, long EndUtcTicks);', 1)
    clock = clock.replace('Stopwatch.GetTimestamp());', 'Stopwatch.GetTimestamp(), DateTime.UtcNow.Ticks);', 1)
    clock = clock.replace('long wall = Stopwatch.GetTimestamp();', 'long utc = DateTime.UtcNow.Ticks;\n        long wall = Stopwatch.GetTimestamp();', 1)
    clock = clock.replace('GC.CollectionCount(2) - start.Gen2);', 'GC.CollectionCount(2) - start.Gen2, start.UtcTicks, utc);', 1)
    clock = clock.replace('private static readonly Process Process',
        '[DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();\n    private static readonly Process Process', 1)
    clock = clock.replace('pid = Process.Id,', 'pid = Process.Id, main_os_tid = GetCurrentThreadId(),', 1)
    clocks = r.ROOT / 'TraceBlockClocks.cs'
    clocks.write_text(clock, encoding='utf8')
    (r.REPORT / 'TraceBlockClocks.cs').write_text(clock, encoding='utf8')
    base = (r.ROOT / 'Duration-observed100.cs').read_text()
    identities = {}
    for mode in ('original', 'specialized'):
        text = base
        library = r.ROOT / ('library-goal-original' if mode == 'original' else 'library-specialized') / 'Tedd.RTree.dll'
        if mode == 'specialized':
            old = 'if(mode=="packed")return new PackedRTree<int>(entries);'
            assert text.count(old) == 1
            text = text.replace(old, 'if(mode=="packed")return PackedRTree.Create(entries);', 1)
        source = r.ROOT / f'StackDiagnostic-{mode}.cs'
        source.write_text(text, encoding='utf8')
        (r.REPORT / source.name).write_text(text, encoding='utf8')
        refs = ''.join(f'<Reference Include="{p.stem}"><HintPath>{p}</HintPath></Reference>'
            for p in (r.ROOT / 'comparison-caller').glob('*.dll') if p.name not in ('Bench.dll', 'Tedd.RTree.dll'))
        refs += f'<Reference Include="Tedd.RTree"><HintPath>{library}</HintPath></Reference>'
        out = r.ROOT / f'stack-diagnostic-{mode}'
        project = r.ROOT / f'StackDiagnostic-{mode}.csproj'
        r.project(project, [source, clocks, r.REPO / 'benchmarks/mutable-packed/NativeBench.cs'], refs)
        r.run([r.DOTNET, 'build', project, '-c', 'Release', '--artifacts-path', r.ROOT / f'artifacts-stack-{mode}',
            '-o', out, '-p:UseSharedCompilation=false'], f'build-stack-{mode}.txt')
        identities[mode] = dict(caller=r.sha(out / 'Bench.dll'), library=r.sha(out / 'Tedd.RTree.dll'))
        for d in ('uniform', 'clustered'):
            for hw in ('1', '0'):
                log = f'stack-validation/{mode}-{d}-hw{hw}.txt'
                r.run([r.DOTNET, 'exec', '--fx-version', '10.0.13', out / 'Bench.dll',
                    r.ROOT / f'retained/fixture-10000-{d}.txt', 'packed', 'validate'], log,
                    dict(r.ENV, DOTNET_EnableHWIntrinsic=hw, DOTNET_TieredCompilation='1', DOTNET_TieredPGO='1'))
                assert 'validated=64' in (r.REPORT / log).read_text()
    build_reader(identities)
    print('Stack diagnostic callers and offline reader built; all8 semantic checks pass.', flush=True)


def build_reader(identities=None):
    if identities is None:
        identities = {m: dict(caller=r.sha(r.ROOT / f'stack-diagnostic-{m}/Bench.dll'),
            library=r.sha(r.ROOT / f'stack-diagnostic-{m}/Tedd.RTree.dll')) for m in ('original', 'specialized')}
        assert all('validated=64' in (r.REPORT / f'stack-validation/{m}-{d}-hw{h}.txt').read_text()
            for m in identities for d in ('uniform', 'clustered') for h in ('1', '0'))
    reader = r.ROOT / 'TraceRead.csproj'
    r.project(reader, [r.REPO / 'benchmarks/close-gap/TraceRead.cs'],
        ''.join(f'<Reference Include="{name}"><HintPath>{TOOL_DIR}/{name}.dll</HintPath></Reference>'
            for name in ('Microsoft.Diagnostics.Tracing.TraceEvent', 'Microsoft.Diagnostics.FastSerialization')), 'TraceRead')
    log = ('build-trace-reader-' + sys.argv[2] + '.txt') if len(sys.argv) > 2 else (
        'build-trace-reader-fixed.txt' if (r.REPORT / 'build-trace-reader.txt').exists() else 'build-trace-reader.txt')
    assert not (r.REPORT / log).exists(), 'Preserve previous build evidence'
    r.run([r.DOTNET, 'build', reader, '-c', 'Release', '--artifacts-path', r.ROOT / 'artifacts-trace-reader',
        '-o', r.ROOT / 'trace-reader', '-p:UseSharedCompilation=false'], log)
    r.save('stack-builds.json', dict(identities=identities, clocks=r.sha(r.ROOT / 'TraceBlockClocks.cs'),
        tool=r.sha(CLI), trace_library=r.sha(TOOL_DIR / 'Microsoft.Diagnostics.Tracing.TraceEvent.dll'),
        reader=r.sha(r.ROOT / 'trace-reader/TraceRead.dll')))
    print('Offline reader built; exact caller identities and8 prior semantic checks retained.', flush=True)


def capture(label, mode, delay=None):
    folder = r.ROOT / f'stack-capture-{label}'
    folder.mkdir(exist_ok=False)
    dest = r.REPORT / PHASE
    dest.mkdir(exist_ok=True)
    port = f'rtree-d28-{label}'
    collector = None
    try:
        own = psutil.Process()
        own.cpu_affinity([31])
        collector_log = folder / 'collector.txt'
        cmd = [CLI, 'collect', '--diagnostic-port', '\\\\.\\pipe\\' + port,
            '--profile', 'dotnet-common,dotnet-sampled-thread-time', '--buffersize', '64',
            '--duration', '00:00:01:00', '--output', folder / 'capture.nettrace']
        with collector_log.open('wb') as f:
            collector = subprocess.Popen(list(map(str, cmd)), cwd=r.ROOT, env=r.ENV,
                stdin=subprocess.DEVNULL, stdout=f, stderr=subprocess.STDOUT, creationflags=subprocess.CREATE_NO_WINDOW)
        actual = psutil.Process(collector.pid)
        collector_identity = dict(pid=collector.pid, created_s=actual.create_time(), affinity=actual.cpu_affinity(), priority=int(actual.nice()))
        assert collector_identity['affinity'] == [31]
        r.save(f'{PHASE}/{label}.collector.json', collector_identity)
        deadline = time.monotonic() + 20
        while 'Waiting for' not in collector_log.read_text(errors='replace'):
            if collector.poll() is not None:
                raise RuntimeError(('Collector exited before connection', collector_log.read_text(errors='replace')))
            if time.monotonic() > deadline:
                raise RuntimeError('Collector readiness timeout; no target launched')
            time.sleep(.1)
        own.cpu_affinity([2])
        env = dict(r.ENV, DOTNET_TieredCompilation='1', DOTNET_TieredPGO='1', DOTNET_EnableHWIntrinsic='1',
            DOTNET_DiagnosticPorts=port + ',connect,suspend', DOTNET_EventPipeThreadSamplingRate='10',
            DOTNET_JitDisasm='*b__2* *Query* *Search* *g__Run*', DOTNET_JitDisasmAssemblies='Bench Tedd.RTree',
            DOTNET_JitStdOutFile=str(folder / 'jit.txt'))
        if delay is not None:
            env['DOTNET_TC_CallCountingDelayMs'] = str(delay)
        log = f'{PHASE}/{label}.txt'
        r.run([r.DOTNET, 'exec', '--fx-version', '10.0.13', r.ROOT / f'stack-diagnostic-{mode}/Bench.dll',
            r.ROOT / 'retained/fixture-10000-uniform.txt', 'packed', 'warm'], log, env, timeout=120, high_priority=True)
        collector.wait(timeout=90)
        assert collector.returncode == 0, collector_log.read_text(errors='replace')
        raw = (r.REPORT / log).read_text()
        assert 'validated=64' in raw and 'validated-groups=4' in raw
        identity = json.loads(next(x.removeprefix('clock-identity:') for x in raw.splitlines() if x.startswith('clock-identity:')))
        blocks = json.loads(next(x.removeprefix('clock-blocks:') for x in raw.splitlines() if x.startswith('clock-blocks:')))
        assert identity['affinity'] == 4 and identity['avx2'] and identity['main_os_tid'] > 0
        assert all(o['EndUtcTicks'] >= o['StartUtcTicks'] for g in blocks for o in g['observations'])
        r.save(f'{PHASE}/{label}.blocks.json', dict(mode=mode, identity=identity, blocks=blocks))
        trace = folder / 'capture.nettrace'
        assert trace.is_file() and 0 < trace.stat().st_size <= 128*1024*1024
        r.run([r.DOTNET, 'exec', '--fx-version', '10.0.13', r.ROOT / 'trace-reader/TraceRead.dll',
            trace, folder / 'stacks.json', str(identity['pid'])], f'{PHASE}/{label}.reader.txt')
        parsed = json.loads((folder / 'stacks.json').read_text())
        assert parsed['expected_pid'] == identity['pid'] and parsed['matching_events'] > 0 and parsed['samples']
        for source, name in [(folder / 'jit.txt', f'{label}.jit.txt'), (collector_log, f'{label}.collector.txt'),
                             (folder / 'stacks.json', f'{label}.stacks.json')]:
            shutil.copyfile(source, dest / name)
        r.save(f'{PHASE}/{label}.artifacts.json', dict(mode=mode, trace=r.sha(trace), trace_bytes=trace.stat().st_size,
            parsed=r.sha(folder / 'stacks.json'), code=r.sha(folder / 'jit.txt'), events_lost=parsed['events_lost'],
            samples=len(parsed['samples']), methods=len(parsed['methods']), workspace=str(folder), requested_call_counting_delay_ms=delay))
        print(f'Diagnostic {label} {mode}: {len(parsed["samples"])} sampled-thread events, lost={parsed["events_lost"]}', flush=True)
    finally:
        if collector is not None and collector.poll() is None:
            collector.kill()
            collector.wait()
        psutil.Process().cpu_affinity([2])


def main():
    global PHASE
    k = ctypes.WinDLL('kernel32', use_last_error=True)
    k.CreateMutexW.restype = ctypes.c_void_p
    k.WaitForSingleObject.argtypes = [ctypes.c_void_p, ctypes.c_uint]
    k.ReleaseMutex.argtypes = [ctypes.c_void_p]
    k.CloseHandle.argtypes = [ctypes.c_void_p]
    lock = k.CreateMutexW(None, False, 'Global\\Tedd.RTree.PerformanceHost')
    if k.WaitForSingleObject(lock, 1000) not in (0, 0x80):
        raise RuntimeError('Performance host busy')
    try:
        psutil.Process().cpu_affinity([2])
        if sys.argv[1] == 'build':
            build()
        elif sys.argv[1] == 'reader':
            build_reader()
        elif sys.argv[1] == 'pilot':
            capture('pilot', 'specialized')
        elif sys.argv[1] == 'read-pilot':
            folder = r.ROOT / 'stack-capture-pilot'
            identity = json.loads((r.REPORT / PHASE / 'pilot.blocks.json').read_text())['identity']
            out = folder / 'stacks.all.json'
            assert not out.exists()
            r.run([r.DOTNET, 'exec', '--fx-version', '10.0.13', r.ROOT / 'trace-reader/TraceRead.dll',
                folder / 'capture.nettrace', out, str(identity['pid'])], f'{PHASE}/pilot.reader-keep-events.txt')
            parsed = json.loads(out.read_text())
            assert parsed['events_lost'] == 0 and parsed['methods'] and parsed['samples']
            assert any(x['tid'] == identity['main_os_tid'] for x in parsed['samples'])
            shutil.copyfile(out, r.REPORT / PHASE / 'pilot.stacks.all.json')
            print(f'Existing pilot reprocessed: {len(parsed["samples"])} sampled events, {len(parsed["methods"])} method records, no new target run.', flush=True)
        elif sys.argv[1] == 'capture':
            jobs = [(b, m) for b in range(3) for m in ('original', 'specialized')]
            random.Random(191108).shuffle(jobs)
            r.save(f'{PHASE}/protocol.json', dict(jobs=jobs, seed=191108, driver=r.sha(__file__),
                builds=json.loads((r.REPORT / 'stack-builds.json').read_text()), fixture=r.sha(r.ROOT / 'retained/fixture-10000-uniform.txt'),
                runtime='10.0.13', affinity=4, priority='High', collector_affinity=1<<31, collector_priority='Normal',
                tiering=True, pgo=True, mixed_warmup_s=3, query_calibration_ms=100, requested_sampling_interval_ms=10,
                observer='Managed EventPipe sampled-thread stacks/runtime events from startup plus JitDisasm and outside-loop CPU/GC/UTC clocks. Not kernel on-CPU sampling.',
                objective='Localize any reproduced >150us complete64-query scalar batch to traversal/consumer/runtime samples. Samples are not CPU-seconds, calls, individual latency, complete instruction causality or a promotion result.',
                policy='Six fixed workers; pilot is tool qualification only. Keep all traces/losses/failures. No retries or extra samples if slow class absent. No diagnostic/quiet timing substitution.',
                sources=['https://learn.microsoft.com/en-us/dotnet/core/diagnostics/diagnostic-port',
                         'https://learn.microsoft.com/en-us/dotnet/core/diagnostics/dotnet-trace',
                         'https://github.com/microsoft/perfview/blob/main/documentation/TraceEvent/TraceEventProgrammersGuide.md']))
            for i, (block, mode) in enumerate(jobs):
                capture(f'{i:03d}', mode)
            r.save(f'{PHASE}/completed.json', dict(workers=6, completed_ns=time.time_ns()))
        elif sys.argv[1] == 'delay-cut':
            PHASE = 'scalar-tier-delay-cut'
            (r.REPORT / PHASE).mkdir(exist_ok=False)
            assert json.loads((r.REPORT / 'scalar-stack-diagnostic/completed.json').read_text())['workers'] == 6
            assert all(r.ENV.get(prefix + name) is None for prefix in ('DOTNET_', 'COMPlus_')
                for name in ('TC_CallCountingDelayMs', 'TC_DelaySingleProcMultiplier', 'TC_AggressiveTiering'))
            jobs = [(b, arm, mode) for b in range(3) for arm in ('default', 'zero-delay') for mode in ('original', 'specialized')]
            random.Random(191109).shuffle(jobs)
            r.save(f'{PHASE}/protocol.json', dict(jobs=jobs, seed=191109, driver=r.sha(__file__),
                builds=json.loads((r.REPORT / 'stack-builds.json').read_text()),
                fixture=r.sha(r.ROOT / 'retained/fixture-10000-uniform.txt'),
                runtime='10.0.13', priority='High', affinity=4, collector_affinity=1<<31,
                tiering=True, pgo=True, mixed_warmup_s=3, query_calibration_ms=100, requested_sampling_interval_ms=10,
                treatment='Only DOTNET_TC_CallCountingDelayMs=0 versus no override; exact same diagnostic callers/dependencies and observation configuration as D28. No library source change.',
                hypothesis='Default single-CPU startup-like activity can perpetually delay call counting/promotion. Zero delay should produce optimized Tier1 consumer samples and remove the >150us slow class in both original/specialized.',
                falsifier='Any zero-delay slow/QuickJitted final sample contradicts the proposed remedy. If default slow/QuickJitted behavior does not reproduce, the causal contrast remains inconclusive. No samples expanded.',
                primary='Diagnostic only: all zero-delay workers below150us, have consumer samples and only optimized Tier1 consumer final samples; default at least one >150us worker with QuickJitted consumer samples required for reproduced-contrast support.',
                policy='Exactly12 workers, no retries/exclusions/extra samples. Preserve D28 and all earlier failed performance guards. Runtime-knob intervention does not prove a library speedup or default-runtime steady-state confirmation.',
                sources=['https://raw.githubusercontent.com/dotnet/runtime/v10.0.13/src/coreclr/inc/clrconfigvalues.h',
                    'https://raw.githubusercontent.com/dotnet/runtime/v10.0.13/src/coreclr/vm/tieredcompilation.cpp']))
            for i, (block, arm, mode) in enumerate(jobs):
                capture(f'delay-{i:03d}', mode, 0 if arm == 'zero-delay' else None)
            r.save(f'{PHASE}/completed.json', dict(workers=12, completed_ns=time.time_ns()))
        else:
            raise ValueError(sys.argv[1])
    finally:
        k.ReleaseMutex(lock)
        k.CloseHandle(lock)


if __name__ == '__main__':
    main()
