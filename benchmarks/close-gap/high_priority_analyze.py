"""R26 fixed-budget results and approximate host-window alignment; no exclusions."""
import sys
sys.dont_write_bytecode = True
import json
import statistics
from pathlib import Path

BASE = Path(__file__).resolve().parents[2] / 'Research/2026-10-19-close-gap'
dest = BASE / 'specialized-high-default'
read = lambda p: json.loads(p.read_text(encoding='utf8'))
protocol = read(dest / 'protocol.json')
samples = read(dest / 'samples.json')
summary = read(dest / 'summary.json')
assert len(protocol['jobs']) == 72 and len(samples) == 360
table = {(r['size'], r['distribution'], r['mode'], r['operation']): r for r in summary}
comparisons = []
for n in (1000, 10000, 100000):
    for d in ('uniform', 'clustered'):
        for op in ('build', 'queries'):
            costs = {m: table[n, d, m, op]['median_us'] for m in ('original', 'r21', 'specialized', 'rust')}
            assert all(table[n, d, m, op]['count'] == 3 for m in costs)
            ratios = {m: costs['specialized'] / costs[m] for m in ('original', 'r21', 'rust')}
            comparisons.append(dict(size=n, distribution=d, operation=op, median_us=costs,
                specialized_ratios=ratios, primary_pass=ratios['rust'] <= .90,
                original_guard_pass=ratios['original'] <= 1.10,
                small_guard_pass=n != 1000 or ratios['r21'] <= 1.05))

host = dest / 'host-load'
completion = read(host / 'completed.json')
identity = read(host / 'identity.json')
load = [json.loads(s) for s in (host / 'samples.jsonl').read_text().splitlines()]
assert len(load) == completion['samples'] and all(len(x['cpu_percent_per_logical']) == 32 for x in load)
assert identity['monitor_logical'] not in identity['target_core']['logical']
assert all(b['utc_ns'] > a['utc_ns'] for a, b in zip(load, load[1:]))
processes = []
for i, (block, n, d, mode) in enumerate(protocol['jobs']):
    log = f'specialized-high-default/{i:03d}.txt'
    rows = [x for x in samples if x['log'] == log]
    assert len(rows) == 5 and all((x['block'], x['size'], x['distribution'], x['mode']) == (block, n, d, mode) for x in rows)
    meta = read(BASE / (log + '.process.json'))
    a, b = meta['before'], meta['after']
    assert meta['requested_priority'] == 'High' and a['pid'] == b['pid']
    assert a['process_creation_ns'] == b['process_creation_ns']
    assert a['priority_class'] == b['priority_class'] == 128 and a['affinity'] == b['affinity'] == 4
    start, end = a['process_creation_ns'], b['process_exit_ns']
    assert end > start
    overlaps = []
    for x in load:
        lo, hi = x['utc_ns'] - round(x['interval_s'] * 1e9), x['utc_ns']
        overlap = max(0, min(hi, end) - max(lo, start)) / 1e9
        if overlap:
            overlaps.append((x, overlap))
    covered = sum(t for _, t in overlaps)
    wall = (end - start) / 1e9
    assert covered > 0
    processes.append(dict(block=block, size=n, distribution=d, mode=mode, log=log, pid=a['pid'],
        creation_ns=start, exit_ns=end, priority_class=128, affinity=4,
        whole_process_wall_s=wall, process_cpu_s=(b['kernel_ticks'] + b['user_ticks']) / 1e7,
        sampled_coverage_fraction=covered / wall, overlapping_samples=len(overlaps),
        smt_sibling_busy_samples=sum(x['cpu_percent_per_logical'][3] > 10 for x, _ in overlaps),
        smt_sibling_mean_busy_percent=sum(x['cpu_percent_per_logical'][3] * t for x, t in overlaps) / covered,
        smt_sibling_max_busy_percent=max(x['cpu_percent_per_logical'][3] for x, _ in overlaps),
        low_available_memory_samples=sum(x['memory']['available_bytes'] / x['memory']['total_bytes'] < .10 for x, _ in overlaps),
        minimum_available_memory_bytes=min(x['memory']['available_bytes'] for x, _ in overlaps)))

after = read(host / 'inventory-after.json')
before = read(host / 'inventory-before.json')
other = sorted([x for x in after['processes'] if x.get('cpu_percent_one_logical') is not None and x['pid'] != identity['pid']],
               key=lambda x: x['cpu_percent_one_logical'], reverse=True)[:12]
host_result = dict(samples=len(load), observer=completion,
    observer_quality_pass=completion['observer_percent_one_logical'] <= 1,
    minimum_worker_coverage_fraction=min(x['sampled_coverage_fraction'] for x in processes),
    maximum_sampling_interval_s=max(x['interval_s'] for x in load),
    median_sampling_interval_s=statistics.median(x['interval_s'] for x in load),
    smt_sibling_busy_samples=sum(x['cpu_percent_per_logical'][3] > 10 for x in load),
    smt_sibling_max_busy_percent=max(x['cpu_percent_per_logical'][3] for x in load),
    workers_overlapping_busy_sibling=sum(x['smt_sibling_busy_samples'] > 0 for x in processes),
    low_available_memory_samples=sum(x['memory']['available_bytes'] / x['memory']['total_bytes'] < .10 for x in load),
    minimum_available_memory_bytes=min(x['memory']['available_bytes'] for x in load),
    maximum_available_memory_bytes=max(x['memory']['available_bytes'] for x in load),
    inventory_unavailable_cpu_before=before['unavailable_cpu_processes'],
    inventory_unavailable_cpu_after=after['unavailable_cpu_processes'],
    phase_average_top_surviving_processes=other,
    limits='Intervals approximately align OS CPU counters to whole-process UTC lifetimes, including startup/validation/warmup/calibration. Not query-only exposure or causal attribution. One-Hz samples miss shorter events. Phase inventories omit processes that exit before the final inventory. No cache, bandwidth, effective-frequency or PMU evidence. No exclusions or observer-cost subtraction.')
disposition = dict(complete=True, workers=72, actual_high_affinity_verified=72,
    primary_passes=sum(x['primary_pass'] for x in comparisons), primary_total=12,
    original_guards_pass=all(x['original_guard_pass'] for x in comparisons),
    small_guards_pass=all(x['small_guard_pass'] for x in comparisons),
    observer_quality_pass=host_result['observer_quality_pass'],
    adopted=False, all_competitor_matrix_complete=False,
    confirmation_limits='This High-priority normalized-consumer epoch does not confirm FullOpts, scalar legacy, fallback performance, all competitors or all inputs. Earlier failed guards remain retained.')
for name, value in [('comparisons.json', comparisons), ('process-host-alignment.json', processes),
                    ('host-summary.json', host_result), ('disposition.json', disposition)]:
    (dest / name).write_text(json.dumps(value, indent=2) + '\n', encoding='utf8')

lines = ['# High-priority normalized comparison', '',
    'Fresh matched descriptive medians; microseconds per construction or complete 64-query batch. Three workers per cell. All 72 workers completed with exact-result checks; High priority (0x80), affinity 4, ordinary tiering/PGO. No observations excluded. Batch means do not establish individual latency, independence or significance.', '',
    '| Entries | Distribution | Operation | Original | R21 | Specialized | Rust | Specialized / Rust | Primary |',
    '|---:|---|---|---:|---:|---:|---:|---:|---|']
for x in comparisons:
    c = x['median_us']
    lines.append(f'| {x["size"]:,} | {x["distribution"]} | {x["operation"]} | {c["original"]:.3f} | {c["r21"]:.3f} | {c["specialized"]:.3f} | {c["rust"]:.3f} | {x["specialized_ratios"]["rust"]:.4f} | {"pass" if x["primary_pass"] else "fail"} |')
lines += ['', f'Primary (at least 10% lower time than static Rust): {disposition["primary_passes"]}/12. Original guards (at most 10% slower): {disposition["original_guards_pass"]}. Small R21 guards (at most 5% slower): {disposition["small_guards_pass"]}.', '',
    f'Host observer: {len(load)} samples; {completion["observer_window_cpu_s"]:.6f} CPU seconds over {completion["observer_window_wall_s"]:.3f} wall seconds ({completion["observer_percent_one_logical"]:.3f}% of one logical CPU). Observer <=1% gate: {host_result["observer_quality_pass"]}. Maximum interval {host_result["maximum_sampling_interval_s"]:.3f}s; minimum worker lifetime coverage {host_result["minimum_worker_coverage_fraction"]:.3%}.', '',
    f'SMT sibling logical CPU 3 exceeded 10% busy in {host_result["smt_sibling_busy_samples"]}/{len(load)} samples; maximum {host_result["smt_sibling_max_busy_percent"]:.1f}%; {host_result["workers_overlapping_busy_sibling"]}/72 workers overlapped at least one such interval. Minimum available physical memory {host_result["minimum_available_memory_bytes"] / 2**30:.2f} GiB; <10% available in {host_result["low_available_memory_samples"]} samples. Available RAM does not measure bandwidth contention.', '',
    '| Surviving process | PID | Phase CPU (% of one logical CPU) |', '|---|---:|---:|']
for x in other:
    lines.append(f'| {x["name"]} | {x["pid"]} | {x["cpu_percent_one_logical"]:.3f} |')
lines += ['', host_result['limits'], '',
    'Priority was requested at process creation using HIGH_PRIORITY_CLASS and queried on the retained OS handle around communicate(). The first query can occur after a short worker exits; these are not continuous priority samples. High priority does not isolate SMT resources, caches, memory bandwidth or CPU frequency.', '',
    disposition['confirmation_limits'], 'The additive factory preserves original source bytes; implementation remains a research prototype.']
(dest / 'RESULTS.md').write_text('\n'.join(lines) + '\n', encoding='utf8')
print(json.dumps(dict(disposition=disposition, host={k: v for k, v in host_result.items() if k not in ('phase_average_top_surviving_processes', 'limits')}, comparisons=comparisons), indent=2))
