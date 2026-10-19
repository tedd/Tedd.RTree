"""Bind captured D24 slow intervals to block CPU accounting; preserve all rows."""
import sys
sys.dont_write_bytecode=True
import json
from pathlib import Path

dest=Path(__file__).resolve().parents[2]/'Research/2026-10-19-close-gap/duration-observer-cut'
processes=json.loads((dest/'processes.json').read_text())
observations=json.loads((dest/'observations.json').read_text())
bylog={x['log']:x for x in observations}
samples=json.loads((dest/'samples.json').read_text())
rows=[];calibration=[]
for p in processes:
    matching=[x for x in samples if all(x[k]==p[k] for k in ('block','arm','distribution','mode'))]
    assert len(matching)==5
    log=matching[0]['log']
    if log not in bylog:continue
    record=bylog[log]
    for op in record['blocks']:
        if not op['operation'].startswith('query'):continue
        clock=op['observations'][-1]
        rows.append(dict(**p,log=log,pid=record['identity']['pid'],operation=op['operation'],
            wall_us=clock['WallMs']*1000/clock['Repetitions'],thread_us=clock['ThreadMs']*1000/clock['Repetitions'],
            thread_wall_ratio=clock['ThreadMs']/clock['WallMs'],process_wall_ratio=clock['ProcessMs']/clock['WallMs'],
            gen0=clock['Gen0'],gen1=clock['Gen1'],gen2=clock['Gen2']))
        if p['slow']:
            for i,c in enumerate(op['observations']):
                calibration.append(dict(**p,log=log,operation=op['operation'],sequence=i,final=i==len(op['observations'])-1,
                    wall_us=c['WallMs']*1000/c['Repetitions'],thread_us=c['ThreadMs']*1000/c['Repetitions'],clock=c))
(dest/'cpu-final-blocks.json').write_text(json.dumps(rows,indent=2),encoding='utf8')
(dest/'slow-calibration-blocks.json').write_text(json.dumps(calibration,indent=2),encoding='utf8')
slow=[x for x in rows if x['slow']]
text=['# Captured slow-block CPU accounting','','Only D24 final query blocks with directly captured CPU counters. Earlier quiet failures have no CPU clock evidence. OS accounting and observer boundary work limit precision; CPU time is not cycles, instruction attribution, or proof of the executing JIT code version.','',
      '| Source | Distribution | Process/block | Query group | Wall us | Thread us | Thread/wall | Process/wall | GC0/1/2 |',
      '|---|---|---|---|---:|---:|---:|---:|---|']
for x in slow:
    text.append(f'| {x["mode"]} | {x["distribution"]} | {x["pid"]}/{x["block"]} | {x["operation"]} | {x["wall_us"]:.3f} | {x["thread_us"]:.3f} | {x["thread_wall_ratio"]:.3f} | {x["process_wall_ratio"]:.3f} | {x["gen0"]}/{x["gen1"]}/{x["gen2"]} |')
(dest/'CPU.md').write_text('\n'.join(text)+'\n',encoding='utf8')
print(json.dumps(slow,indent=2))
