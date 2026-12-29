"""Export multi-core L3-aware & concurrency scaling results to site/index.html, site/assets/concurrency-scaling.json, and benchmarks/CONCURRENCY.md."""
import html as html_mod
import json
import math
import re
from pathlib import Path

root = Path(__file__).resolve().parents[2]
src_dir = root / 'benchmarks/results/concurrency-scaling'
summary = json.loads((src_dir / 'summary.json').read_text(encoding='utf8'))
proto = summary['protocol']
cand_short = proto['candidate_revision'][:7]
base_short = proto['baseline_revision'][:7]
date_str = proto['date']

# Copy summary payload to site/assets/concurrency-scaling.json
(root / 'site/assets/concurrency-scaling.json').write_text(
    json.dumps(summary, indent=2) + '\n', encoding='utf8', newline='\n'
)

SUSTAINED_LABELS = {
    '4r1w-10k-point-immediate': ('4R+1W Point · Concurrent', '4R+1W Pt Imm'),
    '4r1w-10k-broad-immediate': ('4R+1W Broad · Concurrent', '4R+1W Br Imm'),
    '4r1w-10k-point-snapshot': ('4R+1W Point · Snapshot', '4R+1W Pt Snap'),
    '4r1w-10k-broad-snapshot': ('4R+1W Broad · Snapshot', '4R+1W Br Snap'),
    '12r4w-100k-point-concurrent': ('12R+4W Point · Concurrent (100k)', '12R+4W Pt'),
    '12r4w-100k-mixed-concurrent': ('12R+4W Mixed · Concurrent (100k)', '12R+4W Mix'),
}

PARALLEL_LABELS = {
    'rtree2d-double': ('RTree 2D double', 'RTree 2D'),
    'packed2d-double': ('PackedRTree 2D', 'Packed 2D'),
    'snapshot2d-double': ('SnapshotRTree 2D', 'Snapshot 2D'),
    'rtree3d-int': ('RTree3D int', 'RTree3D int'),
    'rtree3d-double': ('RTree3D double', 'RTree3D dbl'),
}

def fmt_rate(rps):
    if rps >= 1_000_000:
        return f'{rps / 1_000_000:.2f}M/s'
    if rps >= 1_000:
        return f'{rps / 1_000:.1f}K/s'
    return f'{rps:.0f}/s'

def fmt_us(v):
    if v >= 1_000:
        return f'{v / 1_000:.2f} ms' if v >= 10_000 else f'{v / 1_000:.3f} ms'
    return f'{v:.1f} µs' if v >= 10 else f'{v:.2f} µs'

def fmt_speedup(x):
    if x >= 100:
        return f'{x:,.0f}×'
    if x >= 10:
        return f'{x:.1f}×'
    return f'{x:.2f}×'

def fmt_alloc(b):
    if b < 1.0:
        return '0 B'
    if b >= 1_048_576:
        return f'{b / 1_048_576:.2f} MB'
    if b >= 1024:
        return f'{b / 1024:.1f} KB'
    return f'{b:.0f} B'

def render_two_series_log_svg(title, categories, old_vals, new_vals, fmt_val, fmt_tick, higher_is_better=False, w=620, h=270):
    all_vals = [max(v, 1e-6) for v in old_vals + new_vals]
    lo_exp = math.floor(math.log10(min(all_vals)))
    hi_exp = math.ceil(math.log10(max(all_vals)))
    if lo_exp == hi_exp:
        hi_exp += 1
    pad_l, pad_r, pad_t, pad_b = 76, 36, 26, 40
    pw, ph = w - pad_l - pad_r, h - pad_t - pad_b
    xs = [pad_l + (pw * 0.5 if len(categories) == 1 else i * pw / (len(categories) - 1)) for i in range(len(categories))]

    def y_pos(v):
        t = (math.log10(max(v, 1e-6)) - lo_exp) / (hi_exp - lo_exp)
        return pad_t + ph * (1.0 - t)

    svg = [f'<svg class="line-svg" viewBox="0 0 {w} {h}" role="img" aria-label="{html_mod.escape(title)}">']
    for exp in range(lo_exp, hi_exp + 1):
        tv = 10 ** exp
        y = y_pos(tv)
        svg.append(f'<line class="grid-line" x1="{pad_l}" y1="{y:.1f}" x2="{w - pad_r}" y2="{y:.1f}"/>')
        svg.append(f'<text x="{pad_l - 8}" y="{y + 4:.1f}" text-anchor="end">{html_mod.escape(fmt_tick(tv))}</text>')
    svg.append(f'<line class="axis-line" x1="{pad_l}" y1="{pad_t + ph}" x2="{w - pad_r}" y2="{pad_t + ph}"/>')
    for x, cat in zip(xs, categories):
        svg.append(f'<text x="{x:.1f}" y="{h - 12}" text-anchor="middle">{html_mod.escape(cat)}</text>')

    old_pts = ' '.join(f'{x:.1f},{y_pos(v):.1f}' for x, v in zip(xs, old_vals))
    new_pts = ' '.join(f'{x:.1f},{y_pos(v):.1f}' for x, v in zip(xs, new_vals))
    svg.append(f'<polyline class="series-line" points="{old_pts}" stroke="#7b8f94" stroke-width="2.0" stroke-dasharray="5 3"/>')
    svg.append(f'<polyline class="series-line" points="{new_pts}" stroke="#0d8a7e" stroke-width="3.0"/>')

    for x, cat, o, n in zip(xs, categories, old_vals, new_vals):
        yo, yn = y_pos(o), y_pos(n)
        ratio = (n / max(o, 1e-9)) if higher_is_better else (o / max(n, 1e-9))
        svg.append(f'<circle cx="{x:.1f}" cy="{yo:.1f}" r="3.6" fill="#7b8f94"><title>1.0.25 ({base_short}) · {html_mod.escape(cat)}: {html_mod.escape(fmt_val(o))}</title></circle>')
        svg.append(f'<circle cx="{x:.1f}" cy="{yn:.1f}" r="4.6" fill="#0d8a7e"><title>Current ({cand_short}) · {html_mod.escape(cat)}: {html_mod.escape(fmt_val(n))} ({fmt_speedup(ratio)})</title></circle>')
        if abs(yn - yo) >= 16:
            lbl_y = (yn - 10) if yn < yo else (yn + 15)
        else:
            lbl_y = min(yo, yn) - 10
        lbl_y = max(14.0, min(pad_t + ph - 6.0, lbl_y))
        svg.append(f'<text class="point-label ours" x="{x:.1f}" y="{lbl_y:.1f}" text-anchor="middle">{html_mod.escape(fmt_speedup(ratio))}</text>')
    svg.append('</svg>')
    return ''.join(svg)

def render_scaling_svg(scaling_rows):
    w, h, pad_l, pad_r, pad_t, pad_b = 920, 270, 86, 68, 28, 40
    pw, ph = w - pad_l - pad_r, h - pad_t - pad_b
    old_vals = [r['baseline']['median_m_qps'] for r in scaling_rows]
    new_vals = [r['candidate']['median_m_qps'] for r in scaling_rows]
    max_val = max(old_vals + new_vals)
    # Round axis top cleanly
    step = 10.0 if max_val <= 60 else (20.0 if max_val <= 120 else 50.0)
    y_max = math.ceil(max_val / step) * step
    xs = [pad_l + i * pw / (len(scaling_rows) - 1) for i in range(len(scaling_rows))]
    def y_pos(v):
        return pad_t + ph * (1.0 - v / y_max)

    svg = [f'<svg class="line-svg" viewBox="0 0 {w} {h}" role="img" aria-label="ConcurrentRTree read throughput scaling from 1 to 32 threads">']
    ticks = 5
    for i in range(ticks + 1):
        tv = y_max * i / ticks
        y = y_pos(tv)
        svg.append(f'<line class="grid-line" x1="{pad_l}" y1="{y:.1f}" x2="{w - pad_r}" y2="{y:.1f}"/>')
        svg.append(f'<text x="{pad_l - 8}" y="{y + 4:.1f}" text-anchor="end">{tv:.0f} M/s</text>')
    svg.append(f'<line class="axis-line" x1="{pad_l}" y1="{pad_t + ph}" x2="{w - pad_r}" y2="{pad_t + ph}"/>')
    for x, r in zip(xs, scaling_rows):
        svg.append(f'<text x="{x:.1f}" y="{h - 12}" text-anchor="middle">{r["threads"]}T</text>')

    old_pts = ' '.join(f'{x:.1f},{y_pos(v):.1f}' for x, v in zip(xs, old_vals))
    new_pts = ' '.join(f'{x:.1f},{y_pos(v):.1f}' for x, v in zip(xs, new_vals))
    svg.append(f'<polyline class="series-line" points="{old_pts}" stroke="#7b8f94" stroke-width="2.2" stroke-dasharray="5 3"/>')
    svg.append(f'<polyline class="series-line" points="{new_pts}" stroke="#0d8a7e" stroke-width="3.2"/>')

    for x, r in zip(xs, scaling_rows):
        o, n = r['baseline']['median_m_qps'], r['candidate']['median_m_qps']
        yo, yn = y_pos(o), y_pos(n)
        sp = r['speedup']
        t_lbl = '1 thread' if r['threads'] == 1 else f'{r["threads"]} threads'
        svg.append(f'<circle cx="{x:.1f}" cy="{yo:.1f}" r="3.8" fill="#7b8f94"><title>1.0.25 · {t_lbl}: {o:.2f} M queries/s ({r["baseline"]["median_us"]:.1f} µs)</title></circle>')
        svg.append(f'<circle cx="{x:.1f}" cy="{yn:.1f}" r="5.0" fill="#0d8a7e"><title>Current · {t_lbl}: {n:.2f} M queries/s ({r["candidate"]["median_us"]:.1f} µs, {sp:.2f}×)</title></circle>')
        svg.append(f'<text class="point-label ours" x="{x:.1f}" y="{max(15.0, yn - 11):.1f}" text-anchor="middle">{n:.1f} M/s ({fmt_speedup(sp)})</text>')
        if abs(yo - yn) >= 18:
            svg.append(f'<text class="point-label" x="{x:.1f}" y="{min(pad_t + ph - 5, yo + 15):.1f}" text-anchor="middle">{o:.1f} M/s</text>')
    svg.append('</svg>')
    return ''.join(svg)

# Pull headline numbers
s12_pt = next(r for r in summary['sustained'] if r['scenario'] == '12r4w-100k-point-concurrent')
s12_mix = next(r for r in summary['sustained'] if r['scenario'] == '12r4w-100k-mixed-concurrent')
s4_pt_imm = next(r for r in summary['sustained'] if r['scenario'] == '4r1w-10k-point-immediate')
sc_32 = next(r for r in summary['scaling'] if r['threads'] == 32)
sc_16 = next(r for r in summary['scaling'] if r['threads'] == 16)
p_rtree_b = next(r for r in summary['parallel'] if r['variant'] == 'rtree2d-double' and r['operation'] == 'build')
p_rtree_q = next(r for r in summary['parallel'] if r['variant'] == 'rtree2d-double' and r['operation'] == 'batch1024')
p_3di_b = next(r for r in summary['parallel'] if r['variant'] == 'rtree3d-int' and r['operation'] == 'build')
p_3di_q = next(r for r in summary['parallel'] if r['variant'] == 'rtree3d-int' and r['operation'] == 'batch1024')

legend_html = '<div class="line-legend"><span class="line-legend-item ours"><i class="line-swatch" style="color:#0d8a7e"></i>Current (C#)</span><span class="line-legend-item"><i class="line-swatch dashed" style="color:#7b8f94"></i>1.0.25 (C#)</span></div>'

# Sustained graphs
sus_cats = [SUSTAINED_LABELS[r['scenario']][1] for r in summary['sustained']]
sus_rps_old = [r['baseline']['median_reads_per_sec'] for r in summary['sustained']]
sus_rps_new = [r['candidate']['median_reads_per_sec'] for r in summary['sustained']]
sus_p99_old = [r['baseline']['median_p99_us'] for r in summary['sustained']]
sus_p99_new = [r['candidate']['median_p99_us'] for r in summary['sustained']]

sus_rps_svg = render_two_series_log_svg(
    'Sustained read throughput across concurrent reader/writer workloads',
    sus_cats, sus_rps_old, sus_rps_new, fmt_rate,
    lambda v: f'{v/1e6:g}M/s' if v >= 1e6 else (f'{v/1e3:g}K/s' if v >= 1e3 else f'{v:g}/s'),
    higher_is_better=True
)
sus_p99_svg = render_two_series_log_svg(
    'Sustained p99 read latency across concurrent reader/writer workloads',
    sus_cats, sus_p99_old, sus_p99_new, fmt_us,
    lambda v: f'{v/1e3:g} ms' if v >= 1e3 else f'{v:g} µs',
    higher_is_better=False
)

# Parallel BulkLoad & SearchBatch graphs
par_variants = ['rtree2d-double', 'packed2d-double', 'snapshot2d-double', 'rtree3d-int', 'rtree3d-double']
par_cats = [PARALLEL_LABELS[v][1] for v in par_variants]
par_bld_old = [next(r for r in summary['parallel'] if r['variant'] == v and r['operation'] == 'build')['baseline']['median_us'] / 1000.0 for v in par_variants]
par_bld_new = [next(r for r in summary['parallel'] if r['variant'] == v and r['operation'] == 'build')['candidate']['median_us'] / 1000.0 for v in par_variants]
par_bat_old = [next(r for r in summary['parallel'] if r['variant'] == v and r['operation'] == 'batch1024')['baseline']['median_us'] for v in par_variants]
par_bat_new = [next(r for r in summary['parallel'] if r['variant'] == v and r['operation'] == 'batch1024')['candidate']['median_us'] for v in par_variants]

par_bld_svg = render_two_series_log_svg(
    'Multi-core parallel BulkLoad and ReplaceAll time for 100,000 entries',
    par_cats, par_bld_old, par_bld_new, lambda v: f'{v:.3f} ms',
    lambda v: f'{v:g} ms', higher_is_better=False
)
par_bat_svg = render_two_series_log_svg(
    'Multi-core parallel SearchBatch time for 1,024 queries',
    par_cats, par_bat_old, par_bat_new, fmt_us,
    lambda v: f'{v/1e3:g} ms' if v >= 1e3 else f'{v:g} µs', higher_is_better=False
)

# Top bar-chart cards for #concurrency-benchmarks
peak_sus = max(s12_pt['candidate']['median_reads_per_sec'], s12_pt['baseline']['median_reads_per_sec'])
peak_sc32 = max(sc_32['candidate']['median_m_qps'], sc_32['baseline']['median_m_qps'])

def bar_pct(val, peak):
    return max(0.35, val / peak * 100.0)

# Build sustained table rows
sus_rows_html = []
for r in summary['sustained']:
    full_label = SUSTAINED_LABELS[r['scenario']][0]
    b, c = r['baseline'], r['candidate']
    sus_rows_html.append(
        f'<tr><th scope="row">{html_mod.escape(full_label)}</th>'
        f'<td>{fmt_rate(b["median_reads_per_sec"])}</td>'
        f'<td class="comparison-ours">{fmt_rate(c["median_reads_per_sec"])}</td>'
        f'<td class="best">{fmt_speedup(r["read_speedup"])}</td>'
        f'<td>{fmt_us(b["median_p99_us"])}</td>'
        f'<td class="comparison-ours">{fmt_us(c["median_p99_us"])}</td>'
        f'<td class="best">{fmt_speedup(r["p99_speedup"])}</td>'
        f'<td>{fmt_rate(b["median_writer_ops_per_sec"])} → <strong class="comparison-ours">{fmt_rate(c["median_writer_ops_per_sec"])}</strong> ({fmt_speedup(r["writer_speedup"])})</td></tr>'
    )

# Build scaling table rows
sc_rows_html = []
for r in summary['scaling']:
    b, c = r['baseline'], r['candidate']
    sc_rows_html.append(
        f'<tr><th scope="row">{r["threads"]} {"thread" if r["threads"] == 1 else "threads"}</th>'
        f'<td>{b["median_m_qps"]:.2f} M/s</td>'
        f'<td class="comparison-ours">{c["median_m_qps"]:.2f} M/s</td>'
        f'<td>{fmt_us(b["median_us"])}</td>'
        f'<td class="comparison-ours">{fmt_us(c["median_us"])}</td>'
        f'<td class="best">{fmt_speedup(r["speedup"])}</td></tr>'
    )

# Build parallel table rows
par_rows_html = []
for v in par_variants:
    for op, op_label in (('build', 'BulkLoad / ReplaceAll (100k)'), ('batch1024', 'SearchBatch (1,024 queries)')):
        r = next(x for x in summary['parallel'] if x['variant'] == v and x['operation'] == op)
        b, c = r['baseline'], r['candidate']
        fmt = (lambda u: f'{u / 1000.0:.3f} ms') if op == 'build' else fmt_us
        par_rows_html.append(
            f'<tr><th scope="row">{html_mod.escape(PARALLEL_LABELS[v][0])}</th>'
            f'<td>{op_label}</td>'
            f'<td>{fmt(b["median_us"])}</td>'
            f'<td class="comparison-ours">{fmt(c["median_us"])}</td>'
            f'<td class="best">{fmt_speedup(r["speedup"])}</td>'
            f'<td>{fmt_alloc(b["median_alloc_bytes"])} → {fmt_alloc(c["median_alloc_bytes"])}</td></tr>'
        )

section_html = f'''      <div class="coordinate-benchmark" id="concurrency-benchmarks">
        <h3>Multi-threaded, L3-aware &amp; concurrency scaling</h3>
        <p>Compare the current L3-topology-aware, sharded, SIMD implementation (<code>{cand_short}</code>) with version 1.0.25 (<code>{base_short}</code>) on full unpinned multi-core hardware. Shard worker pools discover L3 cache domains at runtime via <code>GetLogicalProcessorInformationEx(RelationCache)</code>, confine workers to the last L3 domain when capacity fits, and adapt dynamically under external load.</p>
        <div class="chart-grid" aria-live="polite">
          <figure class="bar-chart">
            <figcaption><span>12 readers + 4 writers · 100,000 entries · point queries</span><strong>Sustained concurrent reads</strong><small>M reads/s · higher is better · {fmt_speedup(s12_pt["read_speedup"])} faster, {fmt_speedup(s12_pt["p99_speedup"])} lower p99</small></figcaption>
            <div>
              <div class="bar-row comparison-ours"><span>Current (C#)</span><div class="bar-track"><i class="bar ours" style="width:{bar_pct(s12_pt["candidate"]["median_reads_per_sec"], peak_sus):.2f}%"></i></div><b>{s12_pt["candidate"]["median_reads_per_sec"]/1e6:.2f}M</b></div>
              <div class="bar-row"><span>1.0.25 (C#)</span><div class="bar-track"><i class="bar other" style="width:{bar_pct(s12_pt["baseline"]["median_reads_per_sec"], peak_sus):.2f}%"></i></div><b>{s12_pt["baseline"]["median_reads_per_sec"]/1e3:.1f}K</b></div>
            </div>
          </figure>
          <figure class="bar-chart">
            <figcaption><span>32 reader threads · 100,000 entries · ConcurrentRTree</span><strong>Multi-thread read throughput</strong><small>M queries/s · higher is better · {fmt_speedup(sc_32["speedup"])} faster at 32T</small></figcaption>
            <div>
              <div class="bar-row comparison-ours"><span>Current (C#)</span><div class="bar-track"><i class="bar ours" style="width:{bar_pct(sc_32["candidate"]["median_m_qps"], peak_sc32):.2f}%"></i></div><b>{sc_32["candidate"]["median_m_qps"]:.1f}M</b></div>
              <div class="bar-row"><span>1.0.25 (C#)</span><div class="bar-track"><i class="bar other" style="width:{bar_pct(sc_32["baseline"]["median_m_qps"], peak_sc32):.2f}%"></i></div><b>{sc_32["baseline"]["median_m_qps"]:.1f}M</b></div>
            </div>
          </figure>
        </div>

        <div class="results-panel" data-tab-panel="concurrency-sustained">
          <div class="results-heading">
            <div class="results-heading-copy"><h3>Sustained concurrent readers and writers (2 s)</h3><p>Sharded optimistic seqlock <code>ConcurrentRTree</code> and <code>SnapshotRTree</code> · higher throughput &amp; lower p99 are better</p></div>
            <div class="view-tabs" role="tablist" aria-label="Sustained concurrent readers and writers view"><button type="button" class="view-tab" role="tab" aria-selected="true" data-view="graph">Graph</button><button type="button" class="view-tab" role="tab" aria-selected="false" data-view="table">Table</button></div>
          </div>
          <div class="line-chart-panel" role="tabpanel" data-panel="graph">
            {legend_html}
            <div class="line-chart-grid">
              <div class="line-chart-card"><h4>Sustained read throughput</h4><p>Reads/s · log scale · higher is better</p>{sus_rps_svg}</div>
              <div class="line-chart-card"><h4>Sampled p99 read latency</h4><p>Microseconds · log scale · lower is better</p>{sus_p99_svg}</div>
            </div>
          </div>
          <div class="table-scroll" role="tabpanel" data-panel="table" hidden>
            <table class="package-results">
              <caption>Sustained multi-threaded reader and writer throughput and p99 latency, 29 December 2026</caption>
              <thead><tr><th scope="col">Workload</th><th scope="col">1.0.25 reads/s</th><th scope="col">Current reads/s</th><th scope="col">Read gain</th><th scope="col">1.0.25 p99</th><th scope="col">Current p99</th><th scope="col">p99 gain</th><th scope="col">Writer throughput</th></tr></thead>
              <tbody>
                {''.join(sus_rows_html)}
              </tbody>
            </table>
          </div>
        </div>

        <div class="results-panel" data-tab-panel="concurrency-scaling">
          <div class="results-heading">
            <div class="results-heading-copy"><h3>ConcurrentRTree read scaling (1 to 32 threads)</h3><p>100,000 uniform 2D entries · 16,384 point queries per batch · higher M queries/s is better</p></div>
            <div class="view-tabs" role="tablist" aria-label="ConcurrentRTree read scaling view"><button type="button" class="view-tab" role="tab" aria-selected="true" data-view="graph">Graph</button><button type="button" class="view-tab" role="tab" aria-selected="false" data-view="table">Table</button></div>
          </div>
          <div class="line-chart-panel" role="tabpanel" data-panel="graph">
            {legend_html}
            <div class="line-chart-card"><h4>Concurrent read throughput by thread count</h4><p>M queries/s · linear scale · higher is better</p>{render_scaling_svg(summary["scaling"])}</div>
          </div>
          <div class="table-scroll" role="tabpanel" data-panel="table" hidden>
            <table>
              <caption>ConcurrentRTree multi-thread read scaling from 1 to 32 threads</caption>
              <thead><tr><th scope="col">Threads</th><th scope="col">1.0.25 throughput</th><th scope="col">Current throughput</th><th scope="col">1.0.25 batch time</th><th scope="col">Current batch time</th><th scope="col">Speedup</th></tr></thead>
              <tbody>
                {''.join(sc_rows_html)}
              </tbody>
            </table>
          </div>
        </div>

        <div class="results-panel" data-tab-panel="concurrency-parallel">
          <div class="results-heading">
            <div class="results-heading-copy"><h3>L3-aware parallel BulkLoad and SearchBatch</h3><p>100,000 uniform entries &amp; 1,024 mixed queries · unpinned multi-core · lower elapsed time is better</p></div>
            <div class="view-tabs" role="tablist" aria-label="Parallel BulkLoad and SearchBatch view"><button type="button" class="view-tab" role="tab" aria-selected="true" data-view="graph">Graph</button><button type="button" class="view-tab" role="tab" aria-selected="false" data-view="table">Table</button></div>
          </div>
          <div class="line-chart-panel" role="tabpanel" data-panel="graph">
            {legend_html}
            <div class="line-chart-grid">
              <div class="line-chart-card"><h4>BulkLoad / ReplaceAll (100,000 entries)</h4><p>Median ms · log scale · lower is better</p>{par_bld_svg}</div>
              <div class="line-chart-card"><h4>SearchBatch (1,024 queries)</h4><p>Median µs · log scale · lower is better</p>{par_bat_svg}</div>
            </div>
          </div>
          <div class="table-scroll" role="tabpanel" data-panel="table" hidden>
            <table>
              <caption>Multi-core parallel BulkLoad and SearchBatch comparison against 1.0.25</caption>
              <thead><tr><th scope="col">Index</th><th scope="col">Operation</th><th scope="col">1.0.25</th><th scope="col">Current</th><th scope="col">Speedup</th><th scope="col">Allocation (1.0.25 → Current)</th></tr></thead>
              <tbody>
                {''.join(par_rows_html)}
              </tbody>
            </table>
          </div>
        </div>

        <p class="benchmark-method">29 December 2026 · Ryzen 9 5950X (16 physical / 32 logical cores, 2×32 MiB L3 CCDs) · Windows 11 · .NET 10.0.16 · Release x64 · unpinned multi-core · Dynamic PGO enabled. Identical caller binary swapped over 1.0.25 (<code>{base_short}</code>) and Current (<code>{cand_short}</code>) across shuffled fresh processes. All query checksums and counts are verified before timing.</p>
        <p class="benchmark-method">Single-core single-threaded comparisons above retain single-CPU affinity for strict apples-to-apples fairness with single-threaded Rust and C# baselines. These unpinned measurements evaluate hardware-adaptive multi-threading: L3 cache domain discovery, last-L3 confinement avoiding Core 0 DPCs and cross-CCD coherence traffic, 3-tier contention hysteresis, sharded zero-write optimistic seqlock reads, and cache-line-aligned work-stealing <code>SearchBatch</code>.</p>
        <div class="evidence-links"><a href="https://github.com/tedd/Tedd.RTree/blob/main/benchmarks/CONCURRENCY.md">Full concurrency &amp; multi-core record ↗</a><a href="https://github.com/tedd/Tedd.RTree/blob/main/benchmarks/results/concurrency-scaling/summary.json">Raw summary JSON ↗</a><a href="assets/concurrency-scaling.json">Chart data ↗</a></div>
      </div>
'''

# Inject/replace #concurrency-benchmarks inside site/index.html right after #generic-benchmarks
page_path = root / 'site/index.html'
page = page_path.read_text(encoding='utf8')
if 'id="concurrency-benchmarks"' in page:
    start = page.index('      <div class="coordinate-benchmark" id="concurrency-benchmarks">')
    end = page.index('    </section>', start)
    page = page[:start] + section_html + page[end:]
else:
    gen_start = page.index('      <div class="coordinate-benchmark" id="generic-benchmarks">')
    gen_end = page.index('    </section>', gen_start)
    page = page[:gen_end] + '\n' + section_html + page[gen_end:]

# Add or update third hero-evidence line for multi-core concurrency & parallel performance
p_3dd_b = next(r for r in summary['parallel'] if r['variant'] == 'rtree3d-double' and r['operation'] == 'build')
p_3dd_q = next(r for r in summary['parallel'] if r['variant'] == 'rtree3d-double' and r['operation'] == 'batch1024')
mt_hero = (
    f'        <p class="hero-evidence" id="concurrency-hero-evidence">On multi-core hardware, L3-aware parallel <code>BulkLoad</code> builds 100,000 3D <code>double</code> boxes in <strong>{p_3dd_b["candidate"]["median_us"]/1000:.3f} ms</strong> ({p_3dd_b["speedup"]:.2f}×), <code>SearchBatch</code> runs 1,024 queries up to <strong>{p_3dd_q["speedup"]:.1f}× faster</strong> with 0 B allocation, and sharded optimistic <code>ConcurrentRTree</code> scales to <strong>{sc_32["candidate"]["median_m_qps"]:.1f}M queries/s</strong> at 32 threads (<strong>{sc_32["speedup"]:.1f}×</strong>) and <strong>{s12_pt["candidate"]["median_reads_per_sec"]/1e6:.2f}M reads/s</strong> under 12R+4W contention. <a href="#concurrency-benchmarks">Explore multi-core &amp; concurrency scaling</a>.</p>'
)
if 'id="concurrency-hero-evidence"' in page:
    page = re.sub(r'        <p class="hero-evidence" id="concurrency-hero-evidence">.*?</p>', lambda _: mt_hero, page, count=1)
else:
    page = re.sub(
        r'(        <p class="hero-evidence" id="generic-hero-evidence">.*?</p>)',
        lambda m: m.group(1) + '\n' + mt_hero,
        page,
        count=1,
    )

page_path.write_text(page, encoding='utf8', newline='\n')

# Also update benchmarks/CONCURRENCY.md with fresh multi-core evidence
md = [
    '# Concurrency, multi-core & L3-adaptive scaling measurements',
    '',
    f'Measured 29 December 2026 on AMD Ryzen 9 5950X (16 physical / 32 logical cores, 2×32 MiB L3 CCDs), Windows 11, .NET 10.0.16 x64 Release, unpinned multi-core, Dynamic PGO enabled. Identical caller binary (`benchmarks/concurrency-scaling/Worker.cs`) swapped over `1.0.25` (`{base_short}`) and `Current` (`{cand_short}`) across shuffled fresh processes. Every run verifies result counts/checksums against brute force before timing.',
    '',
    '## Reproduce',
    '',
    '```powershell',
    'pwsh -NoProfile -File benchmarks/concurrency-scaling/locked.ps1 setup',
    'pwsh -NoProfile -File benchmarks/concurrency-scaling/locked.ps1 build',
    'pwsh -NoProfile -File benchmarks/concurrency-scaling/locked.ps1 measure',
    'C:\\Python314\\python.exe benchmarks/concurrency-scaling/export-site.py',
    '```',
    '',
    '## Architecture',
    '',
    '- **L3 cache domain discovery (`L3Topology`)**: Queries `GetLogicalProcessorInformationEx(RelationCache)` and `RelationProcessorCore` on Windows (intersected with process affinity) and `/sys/devices/system/cpu/cpu*/cache/index3/shared_cpu_list` on Linux.',
    '- **Last-L3 confinement & 3-tier dynamic load adaptation (`AdaptiveShardExecutor`)**: Confines shard worker threads to the last L3 domain when `BitOperations.PopCount(mask) >= shardCount`, avoiding Core 0 DPCs and cross-CCD Infinity Fabric coherence bouncing. Automatically detects external host preemption across dispatch skew, end skew, and barrier waits, widening affinity and stepping worker count down under saturation with hysteresis recovery.',
    '- **Sharded hybrid optimistic `ConcurrentRTree<T>` (`ScalableRwLock` + `BoxBlock4`)**: Hardware-adaptive spatial sharding (up to 16 shards), sharded location maps, an L1D-resident AoSoA AVX2 shard-bounds snapshot, and cache-line-isolated zero-write optimistic seqlock reads that eliminate cross-CCD cache-line invalidation on concurrent searches while removing reader-stripe scans on writes.',
    '- **Parallel `BulkLoad` & work-stealing `SearchBatch` (`SearchBatchExecutor`)**: Multi-core fused 2D/3D Hilbert key quantization and radix sort for large bulk builds, plus zero-copy unmanaged query pinning and zero-allocation 16-query cache-line-aligned work-stealing `SearchBatch` with automatic sequential fallback for small batches or aliased output lists.',
    '',
    '## Sustained concurrent readers and writers (2 s)',
    '',
    '| Workload | 1.0.25 reads/s | Current reads/s | Read gain | 1.0.25 p99 | Current p99 | p99 gain | 1.0.25 writer ops/s | Current writer ops/s | Writer gain |',
    '|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|',
]
for r in summary['sustained']:
    b, c = r['baseline'], r['candidate']
    md.append(
        f'| {SUSTAINED_LABELS[r["scenario"]][0]} | {b["median_reads_per_sec"]:,.0f} | **{c["median_reads_per_sec"]:,.0f}** | **{fmt_speedup(r["read_speedup"])}** '
        f'| {fmt_us(b["median_p99_us"])} | **{fmt_us(c["median_p99_us"])}** | **{fmt_speedup(r["p99_speedup"])}** '
        f'| {b["median_writer_ops_per_sec"]:,.0f} | **{c["median_writer_ops_per_sec"]:,.0f}** | **{fmt_speedup(r["writer_speedup"])}** |'
    )

md += [
    '',
    '## ConcurrentRTree read scaling (1 to 32 threads, 100,000 entries)',
    '',
    '| Threads | 1.0.25 M queries/s | Current M queries/s | 1.0.25 batch (16,384 q) | Current batch (16,384 q) | Speedup |',
    '|---:|---:|---:|---:|---:|---:|',
]
for r in summary['scaling']:
    b, c = r['baseline'], r['candidate']
    md.append(
        f'| {r["threads"]} | {b["median_m_qps"]:.2f} | **{c["median_m_qps"]:.2f}** | {fmt_us(b["median_us"])} | **{fmt_us(c["median_us"])}** | **{fmt_speedup(r["speedup"])}** |'
    )

md += [
    '',
    '## Multi-core parallel BulkLoad and SearchBatch (100,000 entries / 1,024 queries)',
    '',
    '| Index | Operation | 1.0.25 | Current | Speedup | Allocation (1.0.25 → Current) |',
    '|---|---|---:|---:|---:|---|',
]
for v in par_variants:
    for op, op_label in (('build', 'BulkLoad / ReplaceAll (100k)'), ('batch1024', 'SearchBatch (1,024 queries)')):
        r = next(x for x in summary['parallel'] if x['variant'] == v and x['operation'] == op)
        b, c = r['baseline'], r['candidate']
        fmt = (lambda u: f'{u / 1000.0:.3f} ms') if op == 'build' else fmt_us
        md.append(
            f'| {PARALLEL_LABELS[v][0]} | {op_label} | {fmt(b["median_us"])} | **{fmt(c["median_us"])}** | **{fmt_speedup(r["speedup"])}** | {fmt_alloc(b["median_alloc_bytes"])} → {fmt_alloc(c["median_alloc_bytes"])} |'
        )

md += [
    '',
    'Raw process logs and per-round samples: [protocol](results/concurrency-scaling/protocol.json), [summary](results/concurrency-scaling/summary.json), [samples](results/concurrency-scaling/samples.json), [processes](results/concurrency-scaling/processes.json).',
    '',
]
(root / 'benchmarks/CONCURRENCY.md').write_text('\n'.join(md), encoding='utf8', newline='\n')
print('Exported multi-core concurrency & L3 scaling charts to site/index.html, site/assets/concurrency-scaling.json, and benchmarks/CONCURRENCY.md.')
