"""Fresh interleaved multi-core (unpinned) concurrency, L3-parallel BulkLoad/SearchBatch, and thread-scaling runner."""
import csv, hashlib, json, os, random, statistics, subprocess, sys, time
from pathlib import Path

root, destination = map(lambda p: Path(p).resolve(), sys.argv[1:])
assert root.is_relative_to(Path('D:/Workspaces/AI').resolve())
destination.mkdir(parents=True, exist_ok=True)
repository = Path(__file__).resolve().parents[2]

stages = ('baseline', 'candidate')
hashes = {
    s: {name: hashlib.sha256((root / f'{s}-worker' / name).read_bytes()).hexdigest()
        for name in ('Bench.dll', 'Tedd.RTree.dll')}
    for s in stages
}
assert hashes['baseline']['Bench.dll'] == hashes['candidate']['Bench.dll'], 'Caller binary mismatch'

parallel_variants = ('rtree2d-double', 'packed2d-double', 'snapshot2d-double', 'rtree3d-int', 'rtree3d-double')
scaling_threads = (1, 4, 8, 16, 32)
sustained_scenarios = (
    '4r1w-10k-point-immediate',
    '4r1w-10k-broad-immediate',
    '4r1w-10k-point-snapshot',
    '4r1w-10k-broad-snapshot',
    '12r4w-100k-point-concurrent',
    '12r4w-100k-mixed-concurrent',
)

jobs = []
for r in range(3):
    for v in parallel_variants:
        for s in stages:
            jobs.append(('parallel', r, v, s))
    for t in scaling_threads:
        for s in stages:
            jobs.append(('scaling', r, str(t), s))
for r in range(2):
    for sc in sustained_scenarios:
        for s in stages:
            jobs.append(('sustained', r, sc, s))

random.Random(91823).shuffle(jobs)
source_rev = subprocess.check_output(['git', '-C', str(repository), 'rev-parse', 'HEAD'], text=True).strip()
protocol = dict(
    date='2026-12-29',
    runtime='10.0.16',
    affinity='unpinned (multi-core, L3-adaptive)',
    tiering=True,
    baseline_revision='433228ae5924a3fa01124f655704ef4787ddbd2a',
    baseline_label='1.0.25',
    candidate_revision=source_rev,
    shuffle_seed=91823,
    hashes=hashes,
    total_jobs=len(jobs),
)
(destination / 'protocol.json').write_text(json.dumps(protocol, indent=2) + '\n', encoding='utf8')

parallel_samples, scaling_samples, sustained_samples, processes = [], [], [], []
env = dict(os.environ)

for idx, (suite, rnd, arg, stage) in enumerate(jobs):
    cmd = ['dotnet', 'exec', '--fx-version', '10.0.16', str(root / f'{stage}-worker/Bench.dll'), suite, arg]
    t0 = time.time_ns()
    p = subprocess.Popen(cmd, cwd=root, env=env, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
    try:
        stdout, stderr = p.communicate(timeout=180)
    except subprocess.TimeoutExpired:
        p.kill(); p.wait(); raise
    if p.returncode != 0 or 'validated=1' not in stderr:
        (destination / 'failure.json').write_text(json.dumps(dict(cmd=cmd, rc=p.returncode, stdout=stdout, stderr=stderr), indent=2))
        raise RuntimeError(f'Worker failed: {cmd}\n{stderr}\n{stdout}')
    processes.append(dict(suite=suite, round=rnd, arg=arg, stage=stage, pid=p.pid, launch_utc_ns=t0, validation=stderr.strip()))
    for row in csv.reader(stdout.splitlines()):
        if suite == 'parallel':
            variant, op, us, reps, alloc = row
            parallel_samples.append(dict(round=rnd, stage=stage, variant=variant, operation=op, microseconds=float(us), repetitions=int(reps), allocation_bytes=float(alloc)))
        elif suite == 'scaling':
            threads, batch_us, m_qps, reps, total_q = row
            scaling_samples.append(dict(round=rnd, stage=stage, threads=int(threads), batch_us=float(batch_us), m_queries_per_sec=float(m_qps), repetitions=int(reps), total_queries=int(total_q)))
        else:
            sc, rps, p50, p95, p99, mx, frames, wops = row
            sustained_samples.append(dict(round=rnd, stage=stage, scenario=sc, reads_per_sec=float(rps), p50_us=float(p50), p95_us=float(p95), p99_us=float(p99), max_us=float(mx), writer_frames=int(frames), writer_ops_per_sec=float(wops)))
    print(f'{idx+1}/{len(jobs)} {suite} {arg} {stage}', flush=True)

(destination / 'processes.json').write_text(json.dumps(processes, indent=2) + '\n', encoding='utf8')
(destination / 'samples.json').write_text(json.dumps(dict(parallel=parallel_samples, scaling=scaling_samples, sustained=sustained_samples), indent=2) + '\n', encoding='utf8')

# Summarize medians/ranges into summary.json
summary = dict(protocol=protocol, parallel=[], scaling=[], sustained=[])
for v in parallel_variants:
    for op in ('build', 'batch1024'):
        entry = dict(variant=v, operation=op)
        for s in stages:
            sub = [x for x in parallel_samples if x['variant'] == v and x['operation'] == op and x['stage'] == s]
            vals = [x['microseconds'] for x in sub]
            allocs = [x['allocation_bytes'] for x in sub]
            entry[s] = dict(median_us=statistics.median(vals), min_us=min(vals), max_us=max(vals), median_alloc_bytes=statistics.median(allocs))
        entry['speedup'] = entry['baseline']['median_us'] / entry['candidate']['median_us']
        summary['parallel'].append(entry)

for t in scaling_threads:
    entry = dict(threads=t)
    for s in stages:
        sub = [x for x in scaling_samples if x['threads'] == t and x['stage'] == s]
        us_vals = [x['batch_us'] for x in sub]
        qps_vals = [x['m_queries_per_sec'] for x in sub]
        entry[s] = dict(median_us=statistics.median(us_vals), min_us=min(us_vals), max_us=max(us_vals), median_m_qps=statistics.median(qps_vals))
    entry['speedup'] = entry['baseline']['median_us'] / entry['candidate']['median_us']
    summary['scaling'].append(entry)

for sc in sustained_scenarios:
    entry = dict(scenario=sc)
    for s in stages:
        sub = [x for x in sustained_samples if x['scenario'] == sc and x['stage'] == s]
        entry[s] = dict(
            median_reads_per_sec=statistics.median(x['reads_per_sec'] for x in sub),
            min_reads_per_sec=min(x['reads_per_sec'] for x in sub),
            max_reads_per_sec=max(x['reads_per_sec'] for x in sub),
            median_p50_us=statistics.median(x['p50_us'] for x in sub),
            median_p95_us=statistics.median(x['p95_us'] for x in sub),
            median_p99_us=statistics.median(x['p99_us'] for x in sub),
            median_max_us=statistics.median(x['max_us'] for x in sub),
            median_writer_frames=statistics.median(x['writer_frames'] for x in sub),
            median_writer_ops_per_sec=statistics.median(x['writer_ops_per_sec'] for x in sub),
        )
    entry['read_speedup'] = entry['candidate']['median_reads_per_sec'] / entry['baseline']['median_reads_per_sec']
    entry['p99_speedup'] = entry['baseline']['median_p99_us'] / max(entry['candidate']['median_p99_us'], 0.001)
    entry['writer_speedup'] = entry['candidate']['median_writer_ops_per_sec'] / max(entry['baseline']['median_writer_ops_per_sec'], 0.001)
    summary['sustained'].append(entry)

(destination / 'summary.json').write_text(json.dumps(summary, indent=2) + '\n', encoding='utf8')
print('Wrote multi-core concurrency-scaling summary.')
