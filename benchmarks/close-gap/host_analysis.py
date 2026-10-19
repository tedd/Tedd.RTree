"""Descriptive one-Hz host overlap with owned worker lifetimes; never exclusion."""
import sys
sys.dont_write_bytecode = True
import json
import statistics


def analyze(dest, samples, expected_workers, affinity=4):
    read = lambda p: json.loads(p.read_text(encoding='utf8'))
    host = dest / 'host-load'
    completion, identity = read(host / 'completed.json'), read(host / 'identity.json')
    load = [json.loads(s) for s in (host / 'samples.jsonl').read_text().splitlines()]
    assert len(load) == completion['samples']
    assert all(b['utc_ns'] > a['utc_ns'] for a, b in zip(load, load[1:]))
    grouped = {}
    for s in samples:
        grouped.setdefault(s['log'], []).append(s)
    assert len(grouped) == expected_workers
    processes = []
    for log, rows in grouped.items():
        assert len(rows) == 5
        first = rows[0]
        mask=int(first['affinity']) if affinity is None else affinity
        assert mask>0 and mask&(mask-1)==0
        target=mask.bit_length()-1
        core=next(g for c in identity['cores'] for g in c if g['group']==0 and g['mask']&mask)
        siblings=[x for x in core['logical'] if x!=target]
        assert len(siblings)==1 and identity['monitor_logical'] not in core['logical']
        sibling=siblings[0]
        meta = read(dest.parents[0] / (log + '.process.json'))
        a, b = meta['before'], meta['after']
        assert meta['requested_priority'] == 'High' and a['pid'] == b['pid']
        assert a['process_creation_ns'] == b['process_creation_ns']
        assert a['priority_class'] == b['priority_class'] == 128 and a['affinity'] == b['affinity'] == mask
        start, end = a['process_creation_ns'], b['process_exit_ns']
        assert end > start
        overlaps = []
        for x in load:
            lo, hi = x['utc_ns'] - round(x['interval_s'] * 1e9), x['utc_ns']
            overlap = max(0, min(hi, end) - max(lo, start)) / 1e9
            if overlap:
                overlaps.append((x, overlap))
        covered = sum(t for _, t in overlaps)
        assert covered > 0
        processes.append(dict({k: first[k] for k in ('regime', 'block', 'size', 'distribution', 'mode','alias') if k in first},
            log=log, pid=a['pid'], creation_ns=start, exit_ns=end, priority_class=128, affinity=mask,
            target_logical=target,sibling_logical=sibling,
            whole_process_wall_s=(end-start)/1e9, process_cpu_s=(b['kernel_ticks']+b['user_ticks'])/1e7,
            sampled_coverage_fraction=covered/((end-start)/1e9), overlapping_samples=len(overlaps),
            sibling_busy_samples=sum(x['cpu_percent_per_logical'][sibling] > 10 for x, _ in overlaps),
            sibling_mean_busy_percent=sum(x['cpu_percent_per_logical'][sibling]*t for x, t in overlaps)/covered,
            sibling_max_busy_percent=max(x['cpu_percent_per_logical'][sibling] for x, _ in overlaps),
            low_available_memory_samples=sum(x['memory']['available_bytes']/x['memory']['total_bytes'] < .10 for x, _ in overlaps),
            minimum_available_memory_bytes=min(x['memory']['available_bytes'] for x, _ in overlaps),
            query_us=sum(x['us'] for x in rows if x['operation'].startswith('query'))))
    before, after = read(host / 'inventory-before.json'), read(host / 'inventory-after.json')
    targets=sorted({x['target_logical'] for x in processes})
    siblings=sorted({x['sibling_logical'] for x in processes})
    placements=[]
    for target in targets:
        rows=[x for x in processes if x['target_logical']==target]
        sibling=rows[0]['sibling_logical']
        placements.append(dict(target_logical=target,sibling_logical=sibling,workers=len(rows),
            workers_overlapping_actual_sibling=sum(x['sibling_busy_samples']>0 for x in rows),
            sibling_busy_samples_across_full_phase=sum(x['cpu_percent_per_logical'][sibling]>10 for x in load),
            sibling_max_busy_across_full_phase=max(x['cpu_percent_per_logical'][sibling] for x in load)))
    result = dict(samples=len(load), target_logical=targets[0] if len(targets)==1 else None,
        sibling_logical=siblings[0] if len(siblings)==1 else None,per_placement=placements,observer=completion,
        observer_quality_pass=completion['observer_percent_one_logical'] <= 1,
        minimum_worker_coverage_fraction=min(x['sampled_coverage_fraction'] for x in processes),
        maximum_sampling_interval_s=max(x['interval_s'] for x in load),
        median_sampling_interval_s=statistics.median(x['interval_s'] for x in load),
        sibling_busy_samples=sum(any(x['cpu_percent_per_logical'][s]>10 for s in siblings) for x in load),
        sibling_max_busy_percent=max(x['cpu_percent_per_logical'][s] for x in load for s in siblings),
        workers_overlapping_busy_sibling=sum(x['sibling_busy_samples'] > 0 for x in processes),
        low_available_memory_samples=sum(x['memory']['available_bytes']/x['memory']['total_bytes'] < .10 for x in load),
        minimum_available_memory_bytes=min(x['memory']['available_bytes'] for x in load),
        inventory_unavailable_cpu_before=before['unavailable_cpu_processes'],
        inventory_unavailable_cpu_after=after['unavailable_cpu_processes'],
        phase_average_top_surviving_processes=sorted([x for x in after['processes'] if x.get('cpu_percent_one_logical') is not None
            and x['pid'] != identity['pid']], key=lambda x: x['cpu_percent_one_logical'], reverse=True)[:12],
        limits='Approximately aligned whole-process lifetimes include startup/validation/warmup/calibration; not query-only or causal evidence. One-Hz sampling misses shorter events. Phase inventories omit processes exiting before final inventory. No cache/bandwidth/frequency/PMU data. No exclusions or observer-cost subtraction.')
    for name, data in [('host-summary.json', result), ('process-host-alignment.json', processes)]:
        (dest / name).write_text(json.dumps(data, indent=2)+'\n', encoding='utf8')
    return result, processes
