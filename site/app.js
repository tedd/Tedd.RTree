document.querySelectorAll("[data-copy-target]").forEach((button) => {
  button.addEventListener("click", async () => {
    const source = document.getElementById(button.dataset.copyTarget);
    if (!source) return;

    const original = button.textContent;
    try {
      await navigator.clipboard.writeText(source.textContent.trim());
      button.textContent = "Copied";
    } catch {
      const selection = window.getSelection();
      selection?.removeAllRanges();
      const range = document.createRange();
      range.selectNodeContents(source);
      selection?.addRange(range);
      button.textContent = "Selected";
    }
    window.setTimeout(() => { button.textContent = original; }, 1800);
  });
});

const fixtureSelect = document.getElementById("comparison-fixture");
function capabilityClaim(data, size, distribution) {
  const selected = data.results.filter((row) => row.size === size && row.distribution === distribution);
  const time = (library, operation) => selected.find((row) => row.library === library && row.operation === operation).medianUs;
  const queryWinners = data.capabilities.indexes.filter((row) => !row.insertAfterBuild && time("candidate", "queries") < time(row.id, "queries"));
  const bothWinners = queryWinners.filter((row) => time("candidate", "build") < time(row.id, "build"));
  const winners = bothWinners.length ? bothWinners : queryWinners;
  const fixture = `${size.toLocaleString("en-GB")} ${distribution} 2D rectangles`;
  if (!winners.length) return `${fixture}: compare the measured times above. Tedd.RTree supports individual inserts, removals and moves after bulk loading.`;
  const names = winners.map((row) => row.label.replace(/ \((Rust|C#)\)$/, ""));
  const libraries = names.length === 1 ? names[0] : `${names.slice(0, -1).join(", ")} and ${names.at(-1)}`;
  const metric = bothWinners.length ? "construction and 64-query medians" : "64-query medians";
  return `${fixture}: Tedd.RTree has lower measured ${metric} than ${libraries}, while supporting individual inserts, removals and moves after bulk loading. Those compared indexes do not accept new inserts after construction.`;
}
if (fixtureSelect) {
  const dataRequest = fetch("assets/spatial-comparison.json", { cache: "no-cache" }).then((response) => {
    if (!response.ok) throw new Error("Comparison data unavailable");
    return response.json();
  });
  // The initial charts and complete table are static and remain readable if loading fails.
  dataRequest.catch(() => { fixtureSelect.disabled = true; });
  fixtureSelect.addEventListener("change", async () => {
    try {
      const data = await dataRequest;
      const [sizeText, distribution] = fixtureSelect.value.split("/");
      const size = Number(sizeText);
      document.querySelectorAll(".package-chart").forEach((chart) => {
        const operation = chart.dataset.operation;
        const rows = data.results.filter((row) => row.size === size && row.distribution === distribution && row.operation === operation).sort((a, b) => a.medianUs - b.medianUs);
        const units = operation === "build" ? size : 64;
        const peak = units / rows[0].medianUs;
        chart.querySelector("[data-fixture]").textContent = `${size.toLocaleString("en-GB")} ${distribution.toLowerCase()} rectangles`;
        const container = chart.querySelector(".package-chart-rows");
        container.replaceChildren(...rows.map((row) => {
          const own = row.library === "candidate";
          const rate = units / row.medianUs;
          const element = document.createElement("div");
          element.className = `bar-row${own ? " comparison-ours" : ""}`;
          const name = document.createElement("span");
          name.textContent = row.label;
          const track = document.createElement("div");
          track.className = "bar-track";
          const bar = document.createElement("i");
          bar.className = `bar ${own ? "ours" : "other"}`;
          bar.style.width = `${rate / peak * 100}%`;
          track.append(bar);
          const value = document.createElement("b");
          value.textContent = rate < 0.001 ? rate.toPrecision(3) : rate.toFixed(3);
          element.append(name, track, value);
          return element;
        }));
      });
      document.getElementById("comparison-capability-claim").textContent = capabilityClaim(data, size, distribution);
    } catch {
      fixtureSelect.disabled = true;
    }
  });
}

document.querySelectorAll("[data-tab-panel]").forEach((panel) => {
  const tabs = [...panel.querySelectorAll(".view-tab[data-view]")];
  const views = [...panel.querySelectorAll("[data-panel]")];
  const activate = (view) => {
    tabs.forEach((tab) => {
      const active = tab.dataset.view === view;
      tab.setAttribute("aria-selected", active ? "true" : "false");
      tab.tabIndex = active ? 0 : -1;
    });
    views.forEach((node) => { node.hidden = node.dataset.panel !== view; });
  };
  tabs.forEach((tab, index) => {
    tab.addEventListener("click", () => activate(tab.dataset.view));
    tab.addEventListener("keydown", (event) => {
      if (event.key !== "ArrowLeft" && event.key !== "ArrowRight") return;
      event.preventDefault();
      const next = tabs[(index + (event.key === "ArrowRight" ? 1 : tabs.length - 1)) % tabs.length];
      activate(next.dataset.view);
      next.focus();
    });
  });
});

function renderGenericLineGraph(container, description, rows) {
  if (!container || !rows.length) return;
  const ns = "http://www.w3.org/2000/svg";
  const el = (tag, attrs = {}, text = "") => {
    const node = document.createElementNS(ns, tag);
    for (const [k, v] of Object.entries(attrs)) node.setAttribute(k, String(v));
    if (text) node.textContent = text;
    return node;
  };
  const vals = rows.flatMap((r) => [r.old, r.current]);
  const loExp = Math.floor(Math.log10(Math.min(...vals)));
  const hiExp = Math.max(loExp + 1, Math.ceil(Math.log10(Math.max(...vals))));
  const w = 920, h = 260, padL = 100, padR = 88, padT = 26, padB = 38;
  const pw = w - padL - padR, ph = h - padT - padB;
  const xs = rows.map((_, i) => padL + (rows.length === 1 ? pw * 0.5 : i * pw / (rows.length - 1)));
  const yPos = (v) => padT + ph * (1 - (Math.log10(Math.max(v, 1e-9)) - loExp) / (hiExp - loExp));
  const fmtUs = (v) => (v >= 1000 ? `${(v / 1000).toFixed(3)} ms` : `${v.toFixed(1)} µs`);
  const fmtTick = (v) => (v >= 1000 ? `${v / 1000} ms` : `${v} µs`);

  const svg = el("svg", { class: "line-svg", viewBox: `0 0 ${w} ${h}`, role: "img", "aria-label": `${description} timing comparison` });
  for (let exp = loExp; exp <= hiExp; exp++) {
    const tv = 10 ** exp;
    const y = yPos(tv);
    svg.append(el("line", { class: "grid-line", x1: padL, y1: y.toFixed(1), x2: w - padR, y2: y.toFixed(1) }));
    svg.append(el("text", { x: padL - 8, y: (y + 4).toFixed(1), "text-anchor": "end" }, fmtTick(tv)));
  }
  svg.append(el("line", { class: "axis-line", x1: padL, y1: padT + ph, x2: w - padR, y2: padT + ph }));
  rows.forEach((r, i) => svg.append(el("text", { x: xs[i].toFixed(1), y: h - 12, "text-anchor": "middle" }, r.label)));

  svg.append(el("polyline", { class: "series-line", points: rows.map((r, i) => `${xs[i].toFixed(1)},${yPos(r.old).toFixed(1)}`).join(" "), stroke: "#7b8f94", "stroke-width": 2, "stroke-dasharray": "5 3" }));
  svg.append(el("polyline", { class: "series-line", points: rows.map((r, i) => `${xs[i].toFixed(1)},${yPos(r.current).toFixed(1)}`).join(" "), stroke: "#0d8a7e", "stroke-width": 3 }));

  rows.forEach((r, i) => {
    const x = xs[i], yo = yPos(r.old), yn = yPos(r.current);
    const ratio = (r.old / r.current).toFixed(2);
    const cOld = el("circle", { cx: x.toFixed(1), cy: yo.toFixed(1), r: 3.8, fill: "#7b8f94" });
    cOld.append(el("title", {}, `1.0.12 (C#) · ${r.label}: ${fmtUs(r.old)}`));
    const cNew = el("circle", { cx: x.toFixed(1), cy: yn.toFixed(1), r: 4.8, fill: "#0d8a7e" });
    cNew.append(el("title", {}, `Current (C#) · ${r.label}: ${fmtUs(r.current)} (${ratio}×)`));
    svg.append(cOld, cNew);
    const topY = Math.min(yo, yn) - 10;
    const botY = Math.max(yo, yn) + 15;
    if (yn <= yo) {
      svg.append(el("text", { class: "point-label ours", x: x.toFixed(1), y: topY.toFixed(1), "text-anchor": "middle" }, `${fmtUs(r.current)} (${ratio}×)`));
      svg.append(el("text", { class: "point-label", x: x.toFixed(1), y: botY.toFixed(1), "text-anchor": "middle" }, fmtUs(r.old)));
    } else {
      svg.append(el("text", { class: "point-label", x: x.toFixed(1), y: topY.toFixed(1), "text-anchor": "middle" }, fmtUs(r.old)));
      svg.append(el("text", { class: "point-label ours", x: x.toFixed(1), y: botY.toFixed(1), "text-anchor": "middle" }, `${fmtUs(r.current)} (${ratio}×)`));
    }
  });

  const title = container.querySelector("#generic-graph-title");
  if (title) title.textContent = description;
  const oldSvg = container.querySelector("svg.line-svg");
  if (oldSvg) oldSvg.replaceWith(svg);
}

const genericControls = document.querySelector(".generic-controls");
if (genericControls) {
  const dimension = document.getElementById("generic-dimension");
  const coordinate = document.getElementById("generic-coordinate");
  const mode = document.getElementById("generic-mode");
  const fixture = document.getElementById("generic-fixture");
  const request = fetch("assets/generic-packed.json", { cache: "no-cache" }).then((response) => {
    if (!response.ok) throw new Error("Generic comparison unavailable");
    return response.json();
  });
  request.catch(() => genericControls.querySelectorAll("select").forEach((select) => { select.disabled = true; }));
  genericControls.addEventListener("change", async () => {
    try {
      const data = await request;
      const wrapper = mode.value !== "plain";
      if (wrapper) fixture.value = "10000/uniform";
      fixture.disabled = wrapper;
      const [n, distribution] = fixture.value.split("/");
      const size = Number(n);
      const description = `${dimension.value}D ${coordinate.value} · ${size.toLocaleString("en-GB")} ${distribution} entries · ${mode.value}`;
      const selected = data.results.filter((row) => row.dimension === Number(dimension.value) && row.coordinate === coordinate.value && row.mode === mode.value && row.size === size && row.distribution === distribution);
      document.getElementById("generic-caption").textContent = description;
      document.querySelectorAll(".generic-chart").forEach((chart) => {
        const operation = chart.dataset.operation;
        const rows = selected.filter((row) => row.operation === operation).sort((a, b) => a.medianUs - b.medianUs);
        const units = operation === "build" ? size : 64;
        const peak = units / rows[0].medianUs;
        chart.querySelector("[data-generic-fixture]").textContent = description;
        chart.querySelector(".generic-chart-rows").replaceChildren(...rows.map((row) => {
          const current = row.stage === "candidate";
          const element = document.createElement("div"); element.className = `bar-row${current ? " comparison-ours" : ""}`;
          const label = document.createElement("span"); label.textContent = current ? "Current (C#)" : "1.0.12 (C#)";
          const track = document.createElement("div"); track.className = "bar-track";
          const bar = document.createElement("i"); bar.className = `bar ${current ? "ours" : "other"}`;
          const rate = units / row.medianUs; bar.style.width = `${rate / peak * 100}%`; track.append(bar);
          const number = document.createElement("b"); number.textContent = rate.toFixed(3);
          element.append(label, track, number); return element;
        }));
      });
      const operations = ["build", "queries", "mutation", "mutated"].filter((operation) => selected.some((row) => row.operation === operation));
      const operationLabels = { build: "Bulk build", queries: "64 queries", mutation: "1,000 updates", mutated: "64 queries after updates" };
      const graphRows = [];
      document.getElementById("generic-timings").replaceChildren(...operations.map((operation) => {
        const old = selected.find((row) => row.stage === "control" && row.operation === operation).medianUs;
        const current = selected.find((row) => row.stage === "candidate" && row.operation === operation).medianUs;
        graphRows.push({ label: operationLabels[operation], old, current });
        const milliseconds = operation === "build" || operation === "mutation";
        const scale = milliseconds ? 1000 : 1; const unit = milliseconds ? "ms" : "µs";
        const tr = document.createElement("tr"); const th = document.createElement("th"); th.scope = "row"; th.textContent = operationLabels[operation]; tr.append(th);
        for (const [value, className] of [[`${(old / scale).toFixed(3)} ${unit}`, ""], [`${(current / scale).toFixed(3)} ${unit}`, "comparison-ours"], [`${(old / current).toFixed(2)}×`, ""]]) {
          const td = document.createElement("td"); td.className = className; td.textContent = value; tr.append(td);
        }
        return tr;
      }));
      renderGenericLineGraph(document.getElementById("generic-graph"), description, graphRows);
    } catch {
      genericControls.querySelectorAll("select").forEach((select) => { select.disabled = true; });
    }
  });
}
