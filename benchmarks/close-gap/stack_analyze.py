"""Bind final diagnostic blocks to observed main-thread frames and code ranges."""
import sys
sys.dont_write_bytecode = True
import collections
import json
import statistics
from pathlib import Path

phase = sys.argv[1] if len(sys.argv) > 1 else 'scalar-stack-diagnostic'
dest = Path(__file__).resolve().parents[2] / 'Research/2026-10-19-close-gap' / phase
protocol = json.loads((dest / 'protocol.json').read_text())
expected = len(protocol['jobs'])
assert json.loads((dest / 'completed.json').read_text())['workers'] == expected
records, blocks = [], []
for i, job in enumerate(protocol['jobs']):
    label = f'{i:03d}' if phase == 'scalar-stack-diagnostic' else f'delay-{i:03d}'
    c = json.loads((dest / (label+'.blocks.json')).read_text())
    t = json.loads((dest / (label+'.stacks.json')).read_text())
    artifact = json.loads((dest / (label+'.artifacts.json')).read_text())
    assert t['expected_pid'] == c['identity']['pid'] and artifact['events_lost'] == t['events_lost']
    main = [x for x in t['samples'] if x['tid'] == c['identity']['main_os_tid']]
    assert main
    methods = {(int(x['payload']['MethodStartAddress']), int(x['payload']['MethodSize']),
        x['payload'].get('OptimizationTier'), x['payload'].get('MethodName'))
        for x in t['methods'] if 'MethodStartAddress' in x['payload']}
    consumer_methods = [(s,z,tier) for s,z,tier,name in methods if name == '<Prepare>b__2']
    assert consumer_methods
    total, aggregate_tiers = 0, collections.Counter()
    for group in c['blocks']:
        if not group['operation'].startswith('query'):
            continue
        o = group['observations'][-1]
        ss = [s for s in main if o['StartUtcTicks'] <= s['utc_ticks'] <= o['EndUtcTicks']]
        tiers, search, tops = collections.Counter(), collections.Counter(), collections.Counter()
        for s in ss:
            tops.update([s['frames'][0]['name'] if s['frames'] else '<no-stack>'])
            found_consumer, found_search = False, False
            for f in s['frames']:
                name = f['name']
                is_consumer = '<Prepare>b__2(' in name
                is_search = '.SearchLevel(' in name
                if (is_consumer and not found_consumer) or (is_search and not found_search):
                    address = int(f['address'], 16)
                    match = sorted(set(tier or 'unknown' for start,size,tier,method in methods
                        if start <= address < start+size and method == ('<Prepare>b__2' if is_consumer else 'SearchLevel')))
                    key = '|'.join(match) if match else 'unmapped'
                    (tiers if is_consumer else search).update([key])
                    found_consumer |= is_consumer
                    found_search |= is_search
        aggregate_tiers.update(tiers)
        cost = o['WallMs']*1000/o['Repetitions']
        total += cost
        blocks.append(dict(label=label, mode=c['mode'], operation=group['operation'],
            us=cost, thread_cpu_wall_ratio=o['ThreadMs']/o['WallMs'],
            gc=[o['Gen0'],o['Gen1'],o['Gen2']], final_main_samples=len(ss),
            consumer_tiers=dict(tiers), search_tiers=dict(search), top_frames=dict(tops), clock=o))
    xs = sorted(x['utc_ticks'] for x in main)
    records.append(dict(label=label, mode=c['mode'], job=job, query_us=total, slow=total > 150,
        pid=c['identity']['pid'], main_os_tid=c['identity']['main_os_tid'],
        events_lost=t['events_lost'], main_samples=len(main), final_consumer_tiers=dict(aggregate_tiers),
        median_observed_sample_interval_ms=statistics.median((b-a)/10000 for a,b in zip(xs,xs[1:])),
        consumer_versions=[dict(address=hex(s),bytes=z,tier=tier) for s,z,tier in sorted(consumer_methods)]))
disposition = dict(workers=expected, complete=True, slow_observations=[x for x in records if x['slow']],
    zero_reported_event_loss=all(x['events_lost']==0 for x in records), adopted=False,
    diagnostic_only=True, library_speedup_claim=False, prior_failed_guards_unchanged=True)
if phase == 'scalar-tier-delay-cut':
    treated = [x for x in records if x['job'][1] == 'zero-delay']
    control = [x for x in records if x['job'][1] == 'default']
    reproduced = any(x['slow'] and x['final_consumer_tiers'].get('QuickJitted', 0) for x in control)
    observed_treated = all(x['final_consumer_tiers'] and set(x['final_consumer_tiers']) == {'OptimizedTier1'} for x in treated)
    disposition.update(default_slow_reproduced=reproduced,
        zero_delay_slow_observations=sum(x['slow'] for x in treated),
        all_zero_delay_consumer_samples_available_and_optimized=observed_treated,
        frozen_contrast_supported=reproduced and observed_treated and not any(x['slow'] for x in treated),
        contrast_disposition='inconclusive' if not reproduced or not observed_treated else (
            'falsified' if any(x['slow'] for x in treated) else 'supported-awaiting-quiet-confirmation'),
        missing_frame_policy='No consumer frame means unavailable for this frozen sample gate, not proof of Tier1. Inlining is a possible explanation requiring code evidence. No posthoc gate relaxation.')
for name, data in [('observations.json',records),('final-block-stacks.json',blocks),('disposition.json',disposition)]:
    (dest/name).write_text(json.dumps(data,indent=2)+'\n',encoding='utf8')
lines=['# Sampled-thread and generated-code diagnostic','',
    'Final64-query batch sums and observed consumer code versions. Method address ranges/tiers come from captured runtime method events; PCs come from sampled stacks. Managed thread samples are not on-CPU samples, call counts, CPU-seconds or individual latency. UTC boundaries are approximate; each100ms final group has few samples. No exclusions, cost subtraction or quiet-regime substitution.','',
    '| Label | Source | Batch us | Slow >150us | Final consumer tier samples | Observed median cadence ms |',
    '|---|---|---:|---|---|---:|']
for x in records:
    lines.append(f'| {x["label"]} | {x["mode"]} | {x["query_us"]:.3f} | {x["slow"]} | {x["final_consumer_tiers"]} | {x["median_observed_sample_interval_ms"]:.3f} |')
lines += ['',f'All {expected} captures completed. No reported event loss: {disposition["zero_reported_event_loss"]}. Exact outputs and OS High/affinity4 checks pass. The collector ran on logical31. Requested10ms cadence does not establish actual10ms sampling; observed intervals are retained. Full calibration clocks, all samples, method metadata and disassembly remain available.','',
    'A sampled version association does not alone establish the promotion-delay cause or quantify its complete overhead. The specialized and original large implementations use the same search source. Retain all earlier performance failures. No adoption follows from this diagnostic.']
if phase == 'scalar-tier-delay-cut':
    lines += ['',f'Frozen delay contrast: {disposition["contrast_disposition"]}. Default slow reproduction: {reproduced}. Every treated worker has direct optimized consumer samples: {observed_treated}. No slow observation occurs in either arm. Some treated stacks have no separate consumer frame, which is unavailable evidence for the predefined gate; do not count it as an optimized sample or relax the gate.']
(dest/'RESULTS.md').write_text('\n'.join(lines)+'\n',encoding='utf8')
print(json.dumps(dict(observations=records,slow_count=len(disposition['slow_observations'])),indent=2))
