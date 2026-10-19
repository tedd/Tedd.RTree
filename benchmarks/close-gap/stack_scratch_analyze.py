"""Evaluate the frozen R30 primary, all guards and separate Rust component."""
import sys
sys.dont_write_bytecode = True
import json,statistics
from pathlib import Path
import host_analysis

dest=Path(__file__).resolve().parents[2]/'Research/2026-10-19-close-gap/stack-scratch-screen'
read=lambda p:json.loads(p.read_text())
protocol,samples=read(dest/'protocol.json'),read(dest/'samples.json')
assert len(protocol['jobs'])==60 and len(samples)==300 and read(dest/'completed.json')['workers']==60
table,summary={},[]
for regime in ('default','fullopts'):
    for d in ('uniform','clustered'):
        for mode in ('baseline','stack','rust','baseline-workspace','stack-workspace'):
            for op in ('build','queries','query0','query1','query2','query3'):
                values=[]
                for block in range(3):
                    rows=[x for x in samples if (x['regime'],x['distribution'],x['mode'],x['block'])==(regime,d,mode,block)]
                    assert len(rows)==5
                    selected=[x for x in rows if x['operation'].startswith('query')] if op=='queries' else [x for x in rows if x['operation']==op]
                    assert len(selected)==(4 if op=='queries' else 1)
                    values.append(sum(x['us'] for x in selected))
                entry=dict(regime=regime,distribution=d,mode=mode,operation=op,median_us=statistics.median(values),
                    minimum_us=min(values),maximum_us=max(values),values_us=values)
                summary.append(entry);table[regime,d,mode,op]=entry['median_us']
guards,rust=[],[]
for regime in ('default','fullopts'):
    for d in ('uniform','clustered'):
        for workspace in (False,True):
            suffix='-workspace' if workspace else ''
            for op in ('build','queries'):
                a,b=table[regime,d,'baseline'+suffix,op],table[regime,d,'stack'+suffix,op]
                guards.append(dict(regime=regime,distribution=d,workspace=workspace,operation=op,
                    baseline_us=a,stack_us=b,ratio=b/a,passed=b/a<=1.05))
                if not workspace:
                    native=table[regime,d,'rust',op]
                    rust.append(dict(regime=regime,distribution=d,operation=op,stack_us=b,rust_us=native,
                        ratio=b/native,passed=b/native<=.90))
primary=table['fullopts','uniform','stack','build']/table['fullopts','uniform','baseline','build']
host,processes=host_analysis.analyze(dest,samples,60)
result=dict(complete=True,workers=60,primary_ratio=primary,primary_passed=primary<=.95,
    guards_passed=all(x['passed'] for x in guards),guard_failures=[x for x in guards if not x['passed']],guards=guards,
    rust_component_passes=sum(x['passed'] for x in rust),rust_component_total=8,
    rust_component_passed=all(x['passed'] for x in rust),rust_component=rust,
    observer_quality_pass=host['observer_quality_pass'],adopted=False,
    full_competitor_matrix_complete=False,previous_failed_guards_unchanged=True)
result['source_gate_passed']=result['primary_passed'] and result['guards_passed'] and result['observer_quality_pass']
result['disposition']='supported-awaiting-independent-confirmation' if result['source_gate_passed'] else 'rejected'
for name,data in [('summary.json',summary),('disposition.json',result)]:
    (dest/name).write_text(json.dumps(data,indent=2)+'\n',encoding='utf8')
lines=['# Bounded stack scratch screen','',
    'Fresh matched median microseconds per construction or complete materialized/consumed64-query batch. Three processes per cell; descriptive, not independent/significant or individual-query latency evidence. All60 workers completed exact outputs at High priority/affinity4. No excluded or repeated observations.','',
    '| Runtime | Distribution | Workspace | Operation | Baseline | Stack | Stack/baseline | Guard <=1.05 |',
    '|---|---|---|---|---:|---:|---:|---|']
for x in guards:
    lines.append(f'| {x["regime"]} | {x["distribution"]} | {x["workspace"]} | {x["operation"]} | {x["baseline_us"]:.3f} | {x["stack_us"]:.3f} | {x["ratio"]:.4f} | {x["passed"]} |')
lines += ['',f'Primary FullOpts uniform construction ratio {primary:.4f} (<=.95): {result["primary_passed"]}. Every guard passes: {result["guards_passed"]}. Source disposition: {result["disposition"]}.','',
    '| Runtime | Distribution | Operation | Stack | Static Rust | Stack/Rust | >=10% lower time |',
    '|---|---|---|---:|---:|---:|---|']
for x in rust:
    lines.append(f'| {x["regime"]} | {x["distribution"]} | {x["operation"]} | {x["stack_us"]:.3f} | {x["rust_us"]:.3f} | {x["ratio"]:.4f} | {x["passed"]} |')
lines += ['',f'Separate Rust component: {result["rust_component_passes"]}/8. This component cannot substitute for a failed primary or guard. Earlier failures remain; no adoption or all-competitor claim.','',
    f'Host sampler: {host["samples"]} samples, {host["observer"]["observer_percent_one_logical"]:.3f}% of one logical CPU; quality passes {host["observer_quality_pass"]}. Sibling logical3 >10% busy in {host["sibling_busy_samples"]}/{host["samples"]} samples, max {host["sibling_max_busy_percent"]:.1f}%; {host["workers_overlapping_busy_sibling"]}/60 workers overlap. Minimum worker coverage {host["minimum_worker_coverage_fraction"]:.3%}; max interval {host["maximum_sampling_interval_s"]:.3f}s. Available memory minimum {host["minimum_available_memory_bytes"]/2**30:.2f}GiB; <10% available in {host["low_available_memory_samples"]} samples.','',host['limits'],'',
    'Exact allocation checks separately establish8048 fewer heap bytes per1000-entry null-workspace construction, with no workspace/fallback allocation change. Stack initialization/probe overhead is retained in elapsed time. Runtime tiers during this quiet screen are not observed and are not inferred from old captures.']
(dest/'RESULTS.md').write_text('\n'.join(lines)+'\n',encoding='utf8')
print(json.dumps({k:v for k,v in result.items() if k not in ('guards','rust_component')},indent=2))
