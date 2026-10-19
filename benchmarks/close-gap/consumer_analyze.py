"""Summarize D23 block accounting without promoting a caller change as a library gain."""
import sys
sys.dont_write_bytecode = True
import json
import statistics
from pathlib import Path

dest=Path(__file__).resolve().parents[2]/'Research/2026-10-19-close-gap/consumer-clock-cut'
protocol=json.loads((dest/'protocol.json').read_text())
samples=json.loads((dest/'samples.json').read_text())
assert len(samples)==len(protocol['jobs'])*5
allrows=[];summaries=[];queryblocks=[]
for b,p,d,m in protocol['jobs']:
    selected=[x for x in samples if (x['block'],x['policy'],x['distribution'],x['mode'])==(b,p,d,m)]
    assert len(selected)==5
    qs=[x for x in selected if x['operation'].startswith('query')]
    wall=sum(x['us'] for x in qs)
    thread=sum(x['clock']['ThreadMs']*1000/x['repetitions'] for x in qs)
    process=sum(x['clock']['ProcessMs']*1000/x['repetitions'] for x in qs)
    allrows.append(dict(block=b,policy=p,distribution=d,mode=m,query_us=wall,
        query_thread_us=thread,query_process_us=process,thread_wall_ratio=thread/wall,
        process_wall_ratio=process/wall,slow_batch=wall>protocol['descriptive_slow_batch_us'][d],
        final_query_gc_collections={g:sum(x['clock'][g] for x in qs) for g in ('Gen0','Gen1','Gen2')}))
    for x in qs:
        queryblocks.append(dict(block=b,policy=p,distribution=d,mode=m,operation=x['operation'],
            thread_wall_ratio=x['clock']['ThreadMs']/x['clock']['WallMs'],
            process_wall_ratio=x['clock']['ProcessMs']/x['clock']['WallMs'],
            wall_ms=x['clock']['WallMs'],us=x['us'],clock=x['clock']))
for p in ('list','span','optimized'):
    for d in ('uniform','clustered'):
        for m in ('original','r21'):
            rows=[x for x in allrows if (x['policy'],x['distribution'],x['mode'])==(p,d,m)]
            summaries.append(dict(policy=p,distribution=d,mode=m,count=len(rows),
                median_query_us=statistics.median(x['query_us'] for x in rows),
                min_query_us=min(x['query_us'] for x in rows),max_query_us=max(x['query_us'] for x in rows),
                median_thread_wall_ratio=statistics.median(x['thread_wall_ratio'] for x in rows),
                slow_observations=sum(x['slow_batch'] for x in rows)))
slow=[x for x in allrows if x['slow_batch']]
result=dict(complete=True,jobs=len(protocol['jobs']),slow_observations=slow,
    slow_batch_thresholds_us=protocol['descriptive_slow_batch_us'],
    query_blocks_below_half_thread_cpu=sum(x['thread_wall_ratio']<=.5 for x in queryblocks),
    query_blocks_above_eighty_percent_thread_cpu=sum(x['thread_wall_ratio']>=.8 for x in queryblocks),
    query_blocks=len(queryblocks),adopted=False,library_speedup_claim=False,
    previous_failed_guards_still_failed=True,causal_hardware_attribution=False)
for name,obj in [('summary.json',summaries),('processes.json',allrows),('query-blocks.json',queryblocks),('disposition.json',result)]:
    (dest/name).write_text(json.dumps(obj,indent=2),encoding='utf8')
text=['# Scalar consumer / CPU clock cut','','Diagnostic regime only. Median microseconds per complete 64-query batch; two 10,000-entry fixtures. All libraries are unchanged. Block CPU snapshots are outside the repeated loop, have OS accounting granularity and include boundary work. Process CPU includes all target threads. No hardware cycles, independence, tail quantile or production-adoption claim.','',
      '| Policy | Distribution | Source | Median | Minimum | Maximum | Median thread/wall | Slow observations |',
      '|---|---|---|---:|---:|---:|---:|---:|']
for x in summaries:
    text.append(f'| {x["policy"]} | {x["distribution"]} | {x["mode"]} | {x["median_query_us"]:.3f} | {x["min_query_us"]:.3f} | {x["max_query_us"]:.3f} | {x["median_thread_wall_ratio"]:.3f} | {x["slow_observations"]}/{x["count"]} |')
text+=['','Slow-class thresholds fixed before observations from earlier fast/slow ranges: uniform >150 us; clustered >100 us. They classify observations without exclusions or statistical guarantees. Per-process/per-group accounting and all calibration blocks are retained. This caller/runtime cut never replaces old guard failures.']
(dest/'RESULTS.md').write_text('\n'.join(text)+'\n',encoding='utf8')
print(json.dumps(dict(jobs=len(protocol['jobs']),slow_observations=len(slow),
    query_blocks_below_half_thread_cpu=result['query_blocks_below_half_thread_cpu'],
    query_blocks_above_eighty_percent_thread_cpu=result['query_blocks_above_eighty_percent_thread_cpu'],query_blocks=len(queryblocks))))
