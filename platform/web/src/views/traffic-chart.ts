import { h, s } from "../dom.js";
import { count, time } from "../format.js";
import type { Overview, TrafficPoint } from "../types.js";

const HEIGHT = 220;
const MARGIN = { top: 12, right: 8, bottom: 24, left: 48 };
const GAP = 2;
const MAX_BAR = 24;
const CORNER = 4;

type Series = { key: "accepted" | "ignored"; label: string };

const SERIES: Series[] = [
  { key: "accepted", label: "Aceitas" },
  { key: "ignored", label: "Ignoradas pelo filtro" },
];

let showTable = false;
let focused: string | null = null;

export function bucketLabel(seconds: number): string {
  return seconds === 60 ? "minuto" : `${seconds} s`;
}

/** Colunas empilhadas: leituras aceitas e ignoradas ao longo do tempo. */
export function renderTraffic(container: HTMLElement, traffic: Overview["traffic"]): void {
  const heading = h("div", { class: "panel-heading" },
    h("div", {},
      h("h2", {}, "Leituras recebidas"),
      h("p", {}, `Por intervalo de ${bucketLabel(traffic.bucketSeconds)}`)),
    h("button", {
      type: "button", class: "button quiet", "data-key": "traffic-table", "aria-pressed": String(showTable),
      onclick: () => { showTable = !showTable; renderTraffic(container, traffic); },
    }, showTable ? "Ver gráfico" : "Ver tabela"));
  const restoreFocus = document.activeElement instanceof HTMLElement
    && container.contains(document.activeElement) ? document.activeElement.dataset["key"] : undefined;

  container.replaceChildren(heading, showTable ? buildTable(traffic.points) : buildChart(traffic.points, container));

  if (restoreFocus) {
    container.querySelector<HTMLElement>(`[data-key="${restoreFocus}"]`)?.focus({ preventScroll: true });
  }
}

function buildChart(points: TrafficPoint[], container: HTMLElement): HTMLElement {
  const width = Math.max(320, container.clientWidth - 40);
  const plotWidth = width - MARGIN.left - MARGIN.right;
  const plotHeight = HEIGHT - MARGIN.top - MARGIN.bottom;
  const ticks = niceTicks(Math.max(1, ...points.map(point => point.total)));
  const top = ticks[ticks.length - 1] ?? 1;
  const slot = plotWidth / points.length;
  const barWidth = Math.min(MAX_BAR, Math.max(1, slot - GAP));
  const y = (value: number) => MARGIN.top + plotHeight * (1 - value / top);
  const x = (index: number) => MARGIN.left + slot * index + (slot - barWidth) / 2;

  const svg = s("svg", {
    viewBox: `0 0 ${width} ${HEIGHT}`, width, height: HEIGHT, role: "img",
    "aria-label": "Leituras aceitas e ignoradas ao longo do tempo. Use Ver tabela para os valores.",
  });

  for (const tick of ticks) {
    svg.append(
      s("line", { class: tick === 0 ? "axis" : "grid", x1: MARGIN.left, x2: width - MARGIN.right, y1: y(tick), y2: y(tick) }),
      s("text", { class: "tick", x: MARGIN.left - 8, y: y(tick) + 4, "text-anchor": "end" }, count(tick)));
  }

  for (const [index, point] of points.entries()) {
    if (index % 15 === 0) {
      svg.append(s("text", { class: "tick", x: x(index), y: HEIGHT - 6 }, time(point.at)));
    }
  }

  const tooltip = h("div", { class: "tooltip", hidden: true });
  const plot = h("div", { class: "chart", tabindex: 0, "data-key": "traffic-plot", "aria-label": "Use as setas para percorrer os intervalos" }, svg, tooltip);

  const columns = points.map((point, index) => {
    const group = s("g", { class: "column" });
    const acceptedTop = y(point.accepted);
    const base = y(0);

    if (point.accepted > 0) {
      group.append(bar(x(index), acceptedTop, barWidth, base - acceptedTop, "accepted", point.ignored === 0));
    }
    if (point.ignored > 0) {
      const bottom = acceptedTop - (point.accepted > 0 ? GAP : 0);
      const ignoredTop = Math.min(y(point.total), bottom - 1);
      group.append(bar(x(index), ignoredTop, barWidth, bottom - ignoredTop, "ignored", true));
    }
    svg.append(group);
    return group;
  });

  const select = (index: number | null) => {
    columns.forEach((column, position) => column.classList.toggle("dimmed", index !== null && position !== index));
    const point = index === null ? undefined : points[index];
    focused = point?.at ?? null;
    tooltip.hidden = !point;
    if (!point || index === null) {
      return;
    }
    tooltip.replaceChildren(
      h("div", { class: "tooltip-title" }, time(point.at)),
      ...SERIES.map(series => h("div", { class: "tooltip-row" },
        h("span", { class: `line-key ${series.key}` }), h("strong", {}, count(point[series.key])), series.label)));
    const center = x(index) + barWidth / 2;
    tooltip.style.left = `${Math.min(Math.max(center, 90), width - 90)}px`;
  };

  const indexAt = (event: PointerEvent) => {
    const offset = event.clientX - svg.getBoundingClientRect().left - MARGIN.left;
    return offset < 0 || offset >= plotWidth ? null : Math.floor(offset / slot);
  };
  plot.addEventListener("pointermove", event => select(indexAt(event)));
  plot.addEventListener("pointerleave", () => select(null));
  plot.addEventListener("blur", () => select(null));
  plot.addEventListener("keydown", event => {
    const step = event.key === "ArrowRight" ? 1 : event.key === "ArrowLeft" ? -1 : 0;
    if (step !== 0) {
      event.preventDefault();
      const current = points.findIndex(point => point.at === focused);
      select(Math.min(points.length - 1, Math.max(0, (current < 0 ? points.length : current) + step)));
    }
  });

  // A atualização periódica redesenha o gráfico; mantém a leitura de quem está com o cursor nele.
  const previous = points.findIndex(point => point.at === focused);
  if (previous >= 0) {
    select(previous);
  }

  const legend = h("div", { class: "legend" }, ...SERIES.map(series =>
    h("span", {}, h("span", { class: `swatch ${series.key}` }), series.label)));
  return h("div", {}, legend, plot);
}

function bar(x: number, y: number, width: number, height: number, series: string, rounded: boolean): SVGPathElement {
  const radius = rounded ? Math.min(CORNER, width / 2, height) : 0;
  const d = `M${x},${y + height} V${y + radius} Q${x},${y} ${x + radius},${y} `
    + `H${x + width - radius} Q${x + width},${y} ${x + width},${y + radius} V${y + height} Z`;
  return s("path", { d, class: series });
}

function buildTable(points: TrafficPoint[]): HTMLElement {
  const rows = points.toReversed().map(point => h("tr", {},
    h("td", {}, time(point.at)),
    h("td", { class: "numeric" }, count(point.accepted)),
    h("td", { class: "numeric" }, count(point.ignored))));
  return h("div", { class: "table-scroll chart-table" },
    h("table", { "aria-label": "Leituras por intervalo" },
      h("thead", {}, h("tr", {},
        h("th", { scope: "col" }, "Início"),
        h("th", { scope: "col", class: "numeric" }, "Aceitas"),
        h("th", { scope: "col", class: "numeric" }, "Ignoradas"))),
      h("tbody", {}, ...rows)));
}

function niceTicks(max: number): number[] {
  const rough = max / 4;
  const magnitude = 10 ** Math.floor(Math.log10(rough));
  const step = Math.max(1, ([1, 2, 5, 10].find(factor => factor * magnitude >= rough) ?? 10) * magnitude);
  return Array.from({ length: Math.ceil(max / step) + 1 }, (_, index) => index * step);
}

/** Tendência em miniatura, sem eixo: o valor exato está na coluna ao lado. */
export function sparkline(values: number[]): SVGElement {
  const width = 96;
  const height = 24;
  const max = Math.max(1, ...values);
  const path = values
    .map((value, index) => `${index === 0 ? "M" : "L"}${(index / (values.length - 1)) * width},${height - 2 - (value / max) * (height - 4)}`)
    .join(" ");
  return s("svg", { class: "sparkline", viewBox: `0 0 ${width} ${height}`, width, height, "aria-hidden": "true" }, s("path", { d: path }));
}
