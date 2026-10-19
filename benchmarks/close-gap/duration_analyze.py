"""Descriptive D24 factorial contrasts; no causal/adoption claim from absence."""
import sys
sys.dont_write_bytecode=True
import json,statistics
from pathlib import Path

dest=Path(__file__).resolve().parents[2]/'Research/2026-10-19-close-gap/duration-observer-cut'
protocol=json.loads((dest/'protocol.json').read_text())
samples=json.loads((dest/'samples.json').read_text())
assert len(samples)==len(protocol['jobs'])*5
processes=[]
for b,a,d,m in protocol['jobs']:
    rows=[x for x in samples if (x['block'],x['arm'],x['distribution'],x['mode'])==(b,a,d,m)]
    assert len(rows)==5
    cost=sum(x['us'] for x in rows if x['operation'].startswith('query'))
    processes.append(dict(block=b,arm=a,distribution=d,mode=m,query_us=cost,
                          slow=cost>protocol['descriptive_slow_batch_us'][d]))
summaries=[];t={}
for a in ('quiet100','quiet300','observed100','observed300'):
    for d in ('uniform','clustered'):
        for m in ('original','r21'):
            rows=[x for x in processes if (x['arm'],x['distribution'],x['mode'])==(a,d,m)]
            values=[x['query_us'] for x in rows]
            med=statistics.median(values);t[a,d,m]=med
            summaries.append(dict(arm=a,distribution=d,mode=m,median_us=med,min_us=min(values),max_us=max(values),
                                  slow_observations=sum(x['slow'] for x in rows),count=len(values)))
contrasts=[]
for d in ('uniform','clustered'):
    for m in ('original','r21'):
        dq=t['quiet300',d,m]/t['quiet100',d,m]
        do=t['observed300',d,m]/t['observed100',d,m]
        contrasts.append(dict(distribution=d,mode=m,duration_quiet_ratio=dq,duration_observed_ratio=do,
            observer_100_ratio=t['observed100',d,m]/t['quiet100',d,m],
            observer_300_ratio=t['observed300',d,m]/t['quiet300',d,m],multiplicative_interaction=do/dq))
for n,v in [('summary.json',summaries),('processes.json',processes),('contrasts.json',contrasts)]:
    (dest/n).write_text(json.dumps(v,indent=2),encoding='utf8')
result=dict(complete=True,jobs=len(protocol['jobs']),slow_observations=[x for x in processes if x['slow']],
            adopted=False,library_speedup_claim=False,unique_cause_established=False,previous_failed_guards_still_failed=True)
(dest/'disposition.json').write_text(json.dumps(result,indent=2),encoding='utf8')
text=['# Duration / observation factorial', '', 'Descriptive diagnostic medians in microseconds per complete 64-query batch. Both 10,000-entry fixtures and exact original/R21 libraries. Three processes per cell do not establish independence, statistical significance or universal stability. All earlier failures remain.', '',
      '| Arm | Distribution | Source | Median | Minimum | Maximum | Slow observations |', '|---|---|---|---:|---:|---:|---:|']
for x in summaries:
    text.append(f'| {x["arm"]} | {x["distribution"]} | {x["mode"]} | {x["median_us"]:.3f} | {x["min_us"]:.3f} | {x["max_us"]:.3f} | {x["slow_observations"]}/{x["count"]} |')
text+=['', '| Distribution | Source | 300/100 quiet | 300/100 observed | Observer/quiet 100 | Observer/quiet 300 | Interaction |',
       '|---|---|---:|---:|---:|---:|---:|']
for x in contrasts:
    text.append(f'| {x["distribution"]} | {x["mode"]} | {x["duration_quiet_ratio"]:.4f} | {x["duration_observed_ratio"]:.4f} | {x["observer_100_ratio"]:.4f} | {x["observer_300_ratio"]:.4f} | {x["multiplicative_interaction"]:.4f} |')
text+=['','No adoption gate or library speedup follows from this factorial. Duration/observer hypotheses require consistent contrasts across the other factor; interactions and absent failure reproduction restrict attribution. Frozen slow thresholds: uniform >150 us, clustered >100 us. No observations excluded.']
(dest/'RESULTS.md').write_text('\n'.join(text)+'\n',encoding='utf8')
print(json.dumps(dict(jobs=len(protocol['jobs']),slow_observations=len(result['slow_observations']))))
