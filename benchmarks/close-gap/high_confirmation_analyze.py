"""Evaluate R27 regimes independently against their frozen gates."""
import sys
sys.dont_write_bytecode = True
import json
from pathlib import Path
import host_analysis

dest = Path(__file__).resolve().parents[2] / 'Research/2026-10-19-close-gap/specialized-high-confirmation'
read = lambda p: json.loads(p.read_text())
protocol, samples = read(dest / 'protocol.json'), read(dest / 'samples.json')
assert read(dest / 'completed.json')['workers'] == 144 and len(samples) == 720
assert len(protocol['jobs']) == 144
host, processes = host_analysis.analyze(dest, samples, 144)
results = []
lines = ['# High-priority runtime and scalar-consumer confirmation', '',
    'Median microseconds per construction or complete materialized/consumed 64-query batch; three workers per cell. All144 workers completed exact-result checks at High priority/affinity4. Descriptive results; no exclusions, retries or statistical/universal claims.', '']
for regime, settings in protocol['settings'].items():
    rows = read(dest / regime / 'summary.json')
    t = {(x['size'], x['distribution'], x['mode'], x['operation']): x for x in rows}
    comparisons = []
    lines += [f'## {regime}', '', '| Entries | Distribution | Operation | Original | Specialized | Rust | Specialized/original | Specialized/Rust |',
              '|---:|---|---|---:|---:|---:|---:|---:|']
    for n in (1000, 10000, 100000):
        for d in ('uniform', 'clustered'):
            for op in ('build', 'queries', 'query0', 'query1', 'query2', 'query3'):
                c, o = t[n, d, 'specialized', op]['median_us'], t[n, d, 'original', op]['median_us']
                native = t.get((n, d, 'rust', op))
                rust = None if native is None else native['median_us']
                x = dict(size=n, distribution=d, operation=op, specialized_us=c, original_us=o,
                    rust_us=rust, original_ratio=c/o, rust_ratio=None if rust is None else c/rust)
                comparisons.append(x)
                if op in ('build', 'queries'):
                    lines.append(f'| {n:,} | {d} | {op} | {o:.3f} | {c:.3f} | '
                        + ('—' if rust is None else f'{rust:.3f}') + f' | {c/o:.4f} | '
                        + ('—' if rust is None else f'{c/rust:.4f}') + ' |')
    whole = [x for x in comparisons if x['operation'] in ('build', 'queries')]
    failures = [x for x in whole if x['original_ratio'] > 1.10]
    margins = [x for x in whole if x['rust_ratio'] is not None]
    result = dict(regime=regime, workers=sum(x[1] == regime for x in protocol['jobs']),
        original_guard_failures=failures, original_guards_passed=not failures,
        rust_cells_won=sum(x['rust_ratio'] < 1 for x in margins) if margins else None,
        rust_ten_percent_passes=sum(x['rust_ratio'] <= .90 for x in margins) if margins else None,
        rust_ten_percent_passed=all(x['rust_ratio'] <= .90 for x in margins) if margins else None,
        comparisons=comparisons, adopted=False)
    result['regime_passed'] = not failures and (not margins or result['rust_ten_percent_passed'])
    results.append(result)
    (dest / regime / 'disposition.json').write_text(json.dumps(result, indent=2)+'\n', encoding='utf8')
    lines += ['', f'Original guard failures: {len(failures)}. Rust wins: {result["rust_cells_won"]}/12; >=10% margins: {result["rust_ten_percent_passes"]}/12 (not applicable for fallback). Regime passed: {result["regime_passed"]}.', '']
lines += ['## Host activity', '',
    f'{host["samples"]} samples, observer {host["observer"]["observer_percent_one_logical"]:.3f}% of one logical CPU. Minimum worker coverage {host["minimum_worker_coverage_fraction"]:.3%}; maximum interval {host["maximum_sampling_interval_s"]:.3f}s. Observer quality passes: {host["observer_quality_pass"]}.', '',
    f'SMT sibling{host["sibling_logical"]} >10% busy in {host["sibling_busy_samples"]}/{host["samples"]} samples; max {host["sibling_max_busy_percent"]:.1f}%. {host["workers_overlapping_busy_sibling"]}/144 workers overlap. Minimum available memory {host["minimum_available_memory_bytes"]/2**30:.2f}GiB; <10% available in {host["low_available_memory_samples"]} samples.', '', host['limits'], '',
    'Unchanged original type/source does not establish timing equivalence across assemblies/processes. These failed guards remain failures; neither R26 nor a subsequent configuration replaces them. High priority is not physical-core isolation. No production implementation adoption or all-competitor claim.']
(dest / 'RESULTS.md').write_text('\n'.join(lines)+'\n', encoding='utf8')
disposition = dict(complete=True, workers=144, observer_quality_pass=host['observer_quality_pass'],
    all_regimes_passed=all(x['regime_passed'] for x in results), adopted=False,
    all_competitor_matrix_complete=False, regimes=[{k:v for k,v in x.items() if k!='comparisons'} for x in results])
(dest / 'disposition.json').write_text(json.dumps(disposition, indent=2)+'\n', encoding='utf8')
print(json.dumps(dict(disposition=disposition, host={k:v for k,v in host.items() if k not in ('phase_average_top_surviving_processes','limits')},
    legacy_uniform_processes=[x for x in processes if x['regime']=='legacy' and x['size']==10000 and x['distribution']=='uniform']), indent=2))
