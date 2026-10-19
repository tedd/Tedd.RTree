"""Descriptive paired construction diagnostics; no promotion inference."""
import sys
sys.dont_write_bytecode=True
import json,statistics
from pathlib import Path

dest=Path(__file__).resolve().parents[2]/'Research/2026-10-19-close-gap/construction-pair'
samples=json.loads((dest/'samples.json').read_text());summary=[]
for n in (10000,100000):
    for d in ('uniform','clustered'):
        for reset in (False,True):
            group=[s for s in samples if (s['size'],s['distribution'],s['reset'])==(n,d,reset)]
            pairs={(s['process'],s['block'],s['mode']):s for s in group}
            ratios=[pairs[p,b,'facade']['us']/pairs[p,b,'direct']['us'] for p in range(3) for b in range(12)]
            allocations=[pairs[p,b,'facade']['allocated']-pairs[p,b,'direct']['allocated'] for p in range(3) for b in range(12)]
            row=dict(size=n,distribution=d,reset=reset,paired_ratio_median=statistics.median(ratios),
                paired_ratio_min=min(ratios),paired_ratio_max=max(ratios),extra_allocated_median=statistics.median(allocations))
            for mode in ('direct','facade'):
                rows=[s for s in group if s['mode']==mode]
                row[mode]=dict(median_us=statistics.median(s['us'] for s in rows),min_us=min(s['us'] for s in rows),
                    max_us=max(s['us'] for s in rows),gen2_count=sum(s['gen2'] for s in rows),
                    process_medians=[statistics.median(s['us'] for s in rows if s['process']==p) for p in range(3)])
            summary.append(row)
(dest/'summary.json').write_text(json.dumps(summary,indent=2),encoding='utf8')
for s in summary:
    print(s['size'],s['distribution'],'reset' if s['reset'] else 'ambient',
        f"paired={s['paired_ratio_median']:.4f} range={s['paired_ratio_min']:.3f}..{s['paired_ratio_max']:.3f}",
        f"direct={s['direct']['median_us']:.2f} facade={s['facade']['median_us']:.2f}",
        f"allocation_delta={s['extra_allocated_median']:.0f}",f"gen2={s['direct']['gen2_count']}/{s['facade']['gen2_count']}")
