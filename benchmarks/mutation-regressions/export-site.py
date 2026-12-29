"""Export only completed confirmation data; retain static charts when scripting is disabled."""
import csv
import html as html_mod
import json
import math
import re
import sys
from pathlib import Path

root = Path(__file__).resolve().parents[2]
candidate = sys.argv[1]
rows = list(csv.DictReader((root/'benchmarks/results/mutation-regressions/final/summary.csv').open()))
results = []
for row in rows:
    if row['operation'] not in ('build','queries','mutation','mutated'): continue
    results.append(dict(dimension=int(row['dimension']),coordinate=row['coordinate'],size=int(row['size']),
                        distribution=row['distribution'],mode=row['mode'],stage='control' if row['stage']=='baseline' else 'candidate',operation=row['operation'],
                        medianUs=float(row['median_us']),minUs=float(row['min_us']),maxUs=float(row['max_us'])))
(root/'site/assets/generic-packed.json').write_text(json.dumps(dict(date='2026-12-29',control='79a5dd2',candidate=candidate,results=results),indent=2)+'\n')

def value(dim,coordinate,size,distribution,mode,stage,operation):
    return next(r['medianUs'] for r in results if (r['dimension'],r['coordinate'],r['size'],r['distribution'],r['mode'],r['stage'],r['operation']) == (dim,coordinate,size,distribution,mode,stage,operation))

section = '''      <div class="coordinate-benchmark" id="generic-benchmarks">
        <h3>2D and 3D API performance</h3>
        <p>Compare the current implementation with version 1.0.12 on identical geometry. Plain trees, snapshots, and concurrent indexes support all four coordinate types. Select an API and workload to see its measured construction and search throughput.</p>
        <div class="benchmark-controls generic-controls">
          <div><label for="generic-dimension">Dimension</label><select id="generic-dimension"><option value="3">3D</option><option value="2">2D</option></select></div>
          <div><label for="generic-coordinate">Coordinates</label><select id="generic-coordinate"><option>double</option><option>float</option><option>int</option><option>long</option></select></div>
          <div><label for="generic-mode">API</label><select id="generic-mode"><option value="plain">Plain mutable</option><option value="snapshot">Snapshot</option><option value="concurrent">Concurrent</option></select></div>
          <div><label for="generic-fixture">Workload</label><select id="generic-fixture"><option value="100000/uniform">100,000 · uniform</option><option value="100000/clustered">100,000 · clustered</option><option value="10000/uniform">10,000 · uniform</option><option value="10000/clustered">10,000 · clustered</option></select></div>
        </div>
        <p class="benchmark-method" id="generic-scope">Plain mutable APIs: 10,000 and 100,000 entries, uniform and clustered. Snapshot and concurrent measurements: 10,000 uniform entries.</p>
        <div class="chart-grid" aria-live="polite">
'''
for operation,title,unit in (('build','Build throughput','M entries/s'),('queries','Query throughput','M windows/s')):
    selected = [(stage,value(3,'double',100000,'uniform','plain',stage,operation)) for stage in ('control','candidate')]
    selected.sort(key=lambda r:r[1]);units=100000 if operation=='build' else 64;peak=units/selected[0][1]
    section+=f'<figure class="bar-chart generic-chart" data-operation="{operation}"><figcaption><span data-generic-fixture>3D double · 100,000 uniform entries · plain</span><strong>{title}</strong><small>{unit} · higher is better</small></figcaption><div class="generic-chart-rows">\n'
    for stage,time in selected:
        rate=units/time;label='Current (C#)' if stage=='candidate' else '1.0.12 (C#)'
        section+=f'<div class="bar-row{" comparison-ours" if stage=="candidate" else ""}"><span>{label}</span><div class="bar-track"><i class="bar {"ours" if stage=="candidate" else "other"}" style="width:{rate/peak*100:.2f}%"></i></div><b>{rate:.3f}</b></div>\n'
    section+='</div></figure>\n'
def render_generic_line_graph(dim, coordinate, size, distribution, mode):
    ops = [('build', 'Bulk build'), ('queries', '64 queries'), ('mutation', '1,000 updates'), ('mutated', '64 queries after updates')]
    rows = []
    for op, label in ops:
        try:
            old = value(dim, coordinate, size, distribution, mode, 'control', op)
            new = value(dim, coordinate, size, distribution, mode, 'candidate', op)
            rows.append((op, label, old, new))
        except StopIteration:
            pass
    vals = [v for _, _, o, n in rows for v in (o, n)]
    lo_exp = math.floor(math.log10(min(vals)))
    hi_exp = math.ceil(math.log10(max(vals)))
    if lo_exp == hi_exp: hi_exp += 1
    w, h, pad_l, pad_r, pad_t, pad_b = 920, 260, 100, 88, 26, 38
    pw, ph = w - pad_l - pad_r, h - pad_t - pad_b
    xs = [pad_l + (pw * 0.5 if len(rows) == 1 else i * pw / (len(rows) - 1)) for i in range(len(rows))]
    def y_pos(v):
        t = (math.log10(max(v, 1e-9)) - lo_exp) / (hi_exp - lo_exp)
        return pad_t + ph * (1.0 - t)
    def fmt_us(v):
        return f'{v / 1000:.3f} ms' if v >= 1000 else f'{v:.1f} µs'
    def fmt_tick(v):
        return f'{v / 1000:g} ms' if v >= 1000 else f'{v:g} µs'

    svg = [f'<svg class="line-svg" viewBox="0 0 {w} {h}" role="img" aria-label="Selected workload timings comparison">']
    for exp in range(lo_exp, hi_exp + 1):
        tv = 10 ** exp
        y = y_pos(tv)
        svg.append(f'<line class="grid-line" x1="{pad_l}" y1="{y:.1f}" x2="{w - pad_r}" y2="{y:.1f}"/>')
        svg.append(f'<text x="{pad_l - 8}" y="{y + 4:.1f}" text-anchor="end">{fmt_tick(tv)}</text>')
    svg.append(f'<line class="axis-line" x1="{pad_l}" y1="{pad_t + ph}" x2="{w - pad_r}" y2="{pad_t + ph}"/>')
    for x, (_, label, _, _) in zip(xs, rows):
        svg.append(f'<text x="{x:.1f}" y="{h - 12}" text-anchor="middle">{html_mod.escape(label)}</text>')

    old_pts = ' '.join(f'{x:.1f},{y_pos(o):.1f}' for x, (_, _, o, _) in zip(xs, rows))
    new_pts = ' '.join(f'{x:.1f},{y_pos(n):.1f}' for x, (_, _, _, n) in zip(xs, rows))
    svg.append(f'<polyline class="series-line" points="{old_pts}" stroke="#7b8f94" stroke-width="2" stroke-dasharray="5 3"/>')
    svg.append(f'<polyline class="series-line" points="{new_pts}" stroke="#0d8a7e" stroke-width="3"/>')
    for x, (_, label, o, n) in zip(xs, rows):
        yo, yn = y_pos(o), y_pos(n)
        svg.append(f'<circle cx="{x:.1f}" cy="{yo:.1f}" r="3.8" fill="#7b8f94"><title>1.0.12 (C#) · {html_mod.escape(label)}: {fmt_us(o)}</title></circle>')
        svg.append(f'<circle cx="{x:.1f}" cy="{yn:.1f}" r="4.8" fill="#0d8a7e"><title>Current (C#) · {html_mod.escape(label)}: {fmt_us(n)} ({o / n:.2f}×)</title></circle>')
        top_y = min(yo, yn) - 10
        bot_y = max(yo, yn) + 15
        if yn <= yo:
            svg.append(f'<text class="point-label ours" x="{x:.1f}" y="{top_y:.1f}" text-anchor="middle">{fmt_us(n)} ({o / n:.2f}×)</text>')
            svg.append(f'<text class="point-label" x="{x:.1f}" y="{bot_y:.1f}" text-anchor="middle">{fmt_us(o)}</text>')
        else:
            svg.append(f'<text class="point-label" x="{x:.1f}" y="{top_y:.1f}" text-anchor="middle">{fmt_us(o)}</text>')
            svg.append(f'<text class="point-label ours" x="{x:.1f}" y="{bot_y:.1f}" text-anchor="middle">{fmt_us(n)} ({o / n:.2f}×)</text>')
    svg.append('</svg>')
    legend = '<div class="line-legend"><span class="line-legend-item ours"><i class="line-swatch" style="color:#0d8a7e"></i>Current (C#)</span><span class="line-legend-item"><i class="line-swatch dashed" style="color:#7b8f94"></i>1.0.12 (C#)</span></div>'
    return f'{legend}<div class="line-chart-card"><h4 id="generic-graph-title">{dim}D {coordinate} · {size:,} {distribution} entries · {mode}</h4><p>Median elapsed time · log scale · lower is better</p>{"".join(svg)}</div>'

section+='''        </div>
        <div class="results-panel" data-tab-panel="generic"><div class="results-heading"><div class="results-heading-copy"><h3>Selected workload timings</h3><p>Median of three fresh-process measurements · lower is better</p></div><div class="view-tabs" role="tablist" aria-label="Selected workload timings view"><button type="button" class="view-tab" role="tab" aria-selected="true" data-view="graph">Graph</button><button type="button" class="view-tab" role="tab" aria-selected="false" data-view="table">Table</button></div></div><div class="line-chart-panel" role="tabpanel" data-panel="graph" id="generic-graph">''' + render_generic_line_graph(3, 'double', 100000, 'uniform', 'plain') + '''</div><div class="table-scroll" role="tabpanel" data-panel="table" hidden><table><caption id="generic-caption">3D double · 100,000 uniform entries · plain</caption><thead><tr><th scope="col">Operation</th><th scope="col">1.0.12 (C#)</th><th scope="col">Current (C#)</th><th scope="col">Speedup</th></tr></thead><tbody id="generic-timings">
'''
for operation,label in (('build','Bulk build'),('queries','64 queries'),('mutation','1,000 updates'),('mutated','64 queries after updates')):
    old,new=[value(3,'double',100000,'uniform','plain',stage,operation) for stage in ('control','candidate')]
    scale,unit=(1000,'ms') if operation in ('build','mutation') else (1,'µs')
    section+=f'<tr><th scope="row">{label}</th><td>{old/scale:.3f} {unit}</td><td class="comparison-ours">{new/scale:.3f} {unit}</td><td>{old/new:.2f}×</td></tr>\n'
section+='''        </tbody></table></div></div>
        <p class="benchmark-method">29 December 2026 · Ryzen 9 5950X · Windows 11 · .NET 10.0.16 · three fresh-process blocks per variant/workload, fixed shuffled order, one CPU affinity, node capacity 16. Builds use prepared entries; 64 query windows include points, edge contacts, and complete containment. Every returned ID is checked against brute force before timing, and again after moves in mutable APIs. Queries reuse a result list and consume all IDs. Update batches move 1,000 items after 64 warm-up moves on a separate tree.</p>
        <p class="benchmark-method">The comparison uses the actual dimension selected; 3D queries test all three axes. Version 1.0.12: library source at 79a5dd2, matching NuGet 1.0.12. Snapshot construction includes full-batch publication; concurrent construction and queries include normal locking. These charts compare releases of Tedd.RTree; the cross-language charts above cover the original 2D API. Precision at extreme coordinates and adjacent long values beyond 2⁵³ is tested separately from the timing fixtures.</p>
        <p class="benchmark-method">UPDATE_FINDINGS</p>
        <div class="evidence-links"><a href="https://github.com/tedd/Tedd.RTree/blob/main/benchmarks/GENERIC-PACKED.md">All APIs, timings and mutation guardrails ↗</a><a href="https://github.com/tedd/Tedd.RTree/blob/main/benchmarks/results/mutation-regressions/final/summary.csv">Medians, ranges and allocation CSV ↗</a><a href="assets/generic-packed.json">Chart data ↗</a></div>
      </div>
'''
mutation_keys = {(r['dimension'],r['coordinate'],r['size'],r['distribution'],r['mode']) for r in rows if r['operation']=='mutation'}
ratios = []
for key in mutation_keys:
    matching = [r for r in rows if tuple(r[k] for k in ('dimension','coordinate','size','distribution','mode'))==key and r['operation']=='mutation']
    old = float(next(r['median_us'] for r in matching if r['stage']=='baseline'))
    new = float(next(r['median_us'] for r in matching if r['stage']=='candidate'))
    ratios.append(new/old)
improved = sum(1 for r in ratios if r < 1)
if max(ratios) < 1:
    findings = f'Mutable update batches take {(1-max(ratios))*100:.0f}–{(1-min(ratios))*100:.0f}% less time than version 1.0.12 across these measured workloads. The table compares construction, queries and updates with version 1.0.12. Medians describe these workloads, not universal rankings or tail latency. Mutation guardrails, allocation, ranges and source identities are available in the full record.'
else:
    findings = f'{improved} of {len(ratios)} measured mutable update batches are faster than version 1.0.12 (up to {(1-min(ratios))*100:.0f}% less time / {1/min(ratios):.1f}× faster; range {min(ratios):.2f}×–{max(ratios):.2f}× of 1.0.12). The table compares construction, queries and updates with version 1.0.12. Medians describe these workloads, not universal rankings or tail latency. Allocation, ranges and source identities are available in the full record.'
section=section.replace('UPDATE_FINDINGS',findings)
path=root/'site/index.html';html=path.read_text(encoding='utf8')
hero=list(re.finditer(r'        <p class="hero-evidence"[^>]*>.*?</p>',html))[1]
build=value(3,'double',100000,'uniform','plain','candidate','build')/1000
query=value(3,'double',100000,'uniform','plain','candidate','queries')
old_build=value(3,'double',100000,'uniform','plain','control','build')/1000
old_query=value(3,'double',100000,'uniform','plain','control','queries')
hero_text=f'        <p class="hero-evidence" id="generic-hero-evidence">For 100,000 uniform 3D boxes with <code>double</code> coordinates, bulk loading takes <strong>{build:.3f} ms</strong> and 64 queries take <strong>{query:.2f} µs</strong>, compared with {old_build:.3f} ms and {old_query:.2f} µs in version 1.0.12. <a href="#generic-benchmarks">Explore timings for every coordinate type and API</a>.</p>'
html=html[:hero.start()]+hero_text+html[hero.end():]
start=html.index('      <div class="coordinate-benchmark" id="generic-benchmarks">')
conc_marker='      <div class="coordinate-benchmark" id="concurrency-benchmarks">'
end=html.index(conc_marker,start) if conc_marker in html[start:] else html.index('    </section>',start)
path.write_text(html[:start]+section+html[end:],encoding='utf8',newline='\n')
