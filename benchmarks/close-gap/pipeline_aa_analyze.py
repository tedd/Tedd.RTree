"""Evaluate the matched primed-callback A/A precision gate."""
import sys
sys.dont_write_bytecode=True
import json,statistics
from pathlib import Path
import host_analysis

dest=Path(__file__).resolve().parents[2]/'Research/2026-10-19-close-gap/pipeline-aa-precision'
read=lambda p:json.loads(p.read_text())
protocol,samples=read(dest/'protocol.json'),read(dest/'samples.json')
assert len(protocol['jobs'])==72 and len(samples)==360 and read(dest/'completed.json')['workers']==72
for i,job in enumerate(protocol['jobs']):
    rows=[x for x in samples if x['log']==f'pipeline-aa-precision/{i:03d}.txt']
    assert len(rows)==5 and all(all(x[k]==v for k,v in job.items()) for x in rows)
host,processes=host_analysis.analyze(dest,samples,72,affinity=None)
summary=[];table={}
for mask in (4,65536):
    for regime in ('default','fullopts','native'):
        for d in ('uniform','clustered'):
            for alias in ('A','B'):
                for op in ('build','queries','query0','query1','query2','query3'):
                    values=[]
                    for b in range(3):
                        group=[x for x in samples if (x['affinity'],x['regime'],x['distribution'],x['alias'],x['block'])==(mask,regime,d,alias,b)]
                        assert len(group)==5
                        rows=[x for x in group if x['operation'].startswith('query')] if op=='queries' else [x for x in group if x['operation']==op]
                        assert len(rows)==(4 if op=='queries' else 1)
                        values.append(sum(x['us'] for x in rows))
                    entry=dict(affinity=mask,regime=regime,distribution=d,alias=alias,operation=op,median_us=statistics.median(values),values_us=values,
                        minimum_us=min(values),maximum_us=max(values))
                    summary.append(entry);table[mask,regime,d,alias,op]=entry['median_us']
comparisons=[];placements=[]
for mask in (4,65536):
    for regime in ('default','fullopts','native'):
        for d in ('uniform','clustered'):
            for op in ('build','queries'):
                a,b=table[mask,regime,d,'A',op],table[mask,regime,d,'B',op]
                comparisons.append(dict(affinity=mask,logical=mask.bit_length()-1,regime=regime,distribution=d,operation=op,
                    alias_a_us=a,alias_b_us=b,ratio=b/a,passed=.95<=b/a<=1.05))
    rows=[x for x in comparisons if x['affinity']==mask]
    assert len(rows)==12
    placements.append(dict(affinity=mask,logical=mask.bit_length()-1,comparisons=12,passes=sum(x['passed'] for x in rows),
        precision_passed=all(x['passed'] for x in rows),
        qualified=all(x['passed'] for x in rows) and host['observer_quality_pass'],
        worst_absolute_alias_difference=max(abs(x['ratio']-1) for x in rows),
        failures=[x for x in rows if not x['passed']],
        regimes={regime:all(x['passed'] for x in rows if x['regime']==regime) for regime in ('default','fullopts','native')}))
result=dict(complete=True,workers=72,placements=placements,observer_quality_pass=host['observer_quality_pass'],
    library_speedup_claim=False,adopted=False,previous_failed_guards_unchanged=True,
    scope=protocol['scope'])
for name,data in [('summary.json',summary),('comparisons.json',comparisons),('disposition.json',result)]:
    (dest/name).write_text(json.dumps(data,indent=2)+'\n',encoding='utf8')
lines=['# Matched primed-callback placement controls','',
    'Microseconds per construction or materialized/consumed64-query batch. A/B are parent-side labels only; exact same executable, arguments, dependencies, input and runtime configuration within each placement/regime. Three processes per label. New matched callback-primer protocol; all priming data excluded from ranking. No retry/exclusion/core replacement or source treatment.','',
    '| Logical CPU | Runtime | Distribution | Operation | A median | B median | B/A | Within [.95,1.05] |',
    '|---:|---|---|---|---:|---:|---:|---|']
for x in comparisons:
    lines.append(f'| {x["logical"]} | {x["regime"]} | {x["distribution"]} | {x["operation"]} | {x["alias_a_us"]:.3f} | {x["alias_b_us"]:.3f} | {x["ratio"]:.4f} | {x["passed"]} |')
for x in placements:
    lines += ['',f'Logical{x["logical"]}: {x["passes"]}/12 controls pass. Qualified in this bounded scope: {x["qualified"]}. Largest absolute alias difference {x["worst_absolute_alias_difference"]:.2%}. Regime precision passes: {x["regimes"]}.']
lines += ['',f'Observer: {host["samples"]} samples; {host["observer"]["observer_percent_one_logical"]:.3f}% of one logical CPU, <=1% quality pass {host["observer_quality_pass"]}. Minimum lifetime coverage {host["minimum_worker_coverage_fraction"]:.3%}; maximum interval {host["maximum_sampling_interval_s"]:.3f}s. Minimum available RAM {host["minimum_available_memory_bytes"]/2**30:.2f}GiB, <10% available in {host["low_available_memory_samples"]} samples.','']
for x in host['per_placement']:
    lines.append(f'Actual logical{x["target_logical"]}/sibling{x["sibling_logical"]}: {x["workers_overlapping_actual_sibling"]}/{x["workers"]} workers overlap >10% sibling busy. Across the entire phase, that sibling is >10% busy in{x["sibling_busy_samples_across_full_phase"]}/{host["samples"]} samples, max{x["sibling_max_busy_across_full_phase"]:.1f}%.')
lines += ['',host['limits'],'',protocol['scope'],
    'Passing descriptive controls are not statistical precision bounds or proof of Tier1. No complete competitor matrix/source promotion follows, and all earlier rejected outcomes remain.']
(dest/'RESULTS.md').write_text('\n'.join(lines)+'\n',encoding='utf8')
print(json.dumps(result,indent=2))
