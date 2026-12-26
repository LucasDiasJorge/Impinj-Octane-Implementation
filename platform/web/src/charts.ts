import { h, s, type Child } from "./dom.js";
import { axis, count } from "./format.js";

const HEIGHT = 240;
const MARGIN = { top: 12, right: 8, bottom: 28 };
/** Largura estimada de um caractere na fonte mais larga do kit, no tamanho do eixo. */
const CHARACTER = 7;
const GAP = 2;
const MAX_BAR = 22;
const CORNER = 4;
const MIN_WIDTH = 280;
/** Abaixo desta largura por ponto, colunas lado a lado viram riscos: a mesma série sai como área. */
const MIN_SLOT = 9;

/** Uma cor de destaque para o que importa e um neutro para o contexto; verde e laranja ficam para estado. */
export interface Series {
  label: string;
  tone: "accent" | "neutral";
}

export interface Column {
  /** Texto do eixo. */
  tick: string;
  /** Título da dica, com a data completa. */
  title: string;
  values: number[];
}

export interface ColumnChart {
  /** Identifica o gráfico entre atualizações, para manter o cursor de quem está lendo. */
  id: string;
  label: string;
  series: Series[];
  columns: Column[];
  stacked?: boolean;
  /** Área com linha, para séries contínuas. Cada série parte do zero; nada é empilhado. */
  area?: boolean;
  format?: (value: number) => string;
  /** Só números inteiros no eixo. */
  whole?: boolean;
}

const focused = new Map<string, string>();

/** Colunas ou áreas, com dica por mouse, toque e teclado. Acompanha a largura do painel. */
export function columnChart(chart: ColumnChart): HTMLElement {
  const plot = h("div", {
    class: "chart", tabindex: 0, role: "group", "data-key": `chart-${chart.id}`,
    "aria-label": `${chart.label}. Use as setas para percorrer, ou abra a tabela.`,
  });

  let width = 0;
  new ResizeObserver(([entry]) => {
    const available = Math.max(MIN_WIDTH, Math.floor(entry?.contentRect.width ?? 0));
    if (available !== width) {
      width = available;
      draw(plot, chart, width);
    }
  }).observe(plot);

  return h("div", {}, chart.series.length > 1 && legend(chart.series), plot);
}

function legend(series: Series[]): HTMLElement {
  return h("div", { class: "legend" }, ...series.map(item =>
    h("span", {}, h("span", { class: `swatch is-${item.tone}` }), item.label)));
}

function draw(plot: HTMLElement, chart: ColumnChart, width: number): void {
  const { columns, series, stacked = false, format = count } = chart;
  const plotHeight = HEIGHT - MARGIN.top - MARGIN.bottom;
  const total = (column: Column) => column.values.reduce((sum, value) => sum + value, 0);
  const ticks = niceTicks(Math.max(0, ...columns.map(column => stacked ? total(column) : Math.max(...column.values))), chart.whole ?? true);
  const top = ticks[ticks.length - 1] ?? 1;
  const tickText = ticks.map(chart.format ?? axis);
  const left = Math.ceil(Math.max(...tickText.map(text => text.length)) * CHARACTER) + 14;
  const plotWidth = width - left - MARGIN.right;
  const slot = plotWidth / columns.length;
  const perSlot = stacked ? 1 : series.length;
  const barWidth = Math.min(MAX_BAR, Math.max(1, (slot - GAP * 2) / perSlot - (perSlot > 1 ? GAP : 0)));
  const groupWidth = barWidth * perSlot + GAP * (perSlot - 1);
  const y = (value: number) => MARGIN.top + plotHeight * (1 - value / top);
  const x = (index: number) => left + slot * index + (slot - groupWidth) / 2;

  const center = (index: number) => left + slot * (index + 0.5);
  const asArea = chart.area === true || (!stacked && slot < MIN_SLOT);

  const svg = s("svg", { viewBox: `0 0 ${width} ${HEIGHT}`, width, height: HEIGHT, "aria-hidden": "true" });

  for (const [index, tick] of ticks.entries()) {
    svg.append(
      s("line", { class: tick === 0 ? "axis" : "grid", x1: left, x2: width - MARGIN.right, y1: y(tick), y2: y(tick) }),
      s("text", { class: "tick", x: left - 8, y: y(tick) + 4, "text-anchor": "end" }, tickText[index]));
  }

  const longest = Math.max(...columns.map(column => column.tick.length));
  const every = Math.max(1, Math.ceil((longest * CHARACTER + 14) / slot));
  columns.forEach((column, index) => {
    if (index % every === 0) {
      svg.append(s("text", { class: "tick", x: center(index), y: HEIGHT - 8, "text-anchor": "middle" }, column.tick));
    }
  });

  const tooltip = h("div", { class: "chart-tip is-beside", hidden: true, role: "status" });
  const highlight = asArea
    ? drawAreas(svg, chart, center, y)
    : drawColumns();

  function drawColumns(): (index: number | null) => void {
    const groups = columns.map(columnGroup);
    return index => groups.forEach((group, position) => group.classList.toggle("is-dimmed", index !== null && position !== index));
  }

  function columnGroup(column: Column, index: number): SVGGElement {
    const group = s("g", { class: "column" });
    let base = y(0);

    column.values.forEach((value, position) => {
      const tone = series[position]?.tone ?? "accent";
      if (value <= 0) {
        return;
      }
      if (!stacked) {
        const height = Math.max(1, y(0) - y(value));
        group.append(bar(x(index) + position * (barWidth + GAP), y(0) - height, barWidth, height, tone, true));
        return;
      }
      const below = column.values.slice(0, position).reduce((sum, item) => sum + item, 0);
      const bottom = below > 0 ? base - GAP : base;
      const upper = Math.min(y(below + value), bottom - 1);
      const last = column.values.slice(position + 1).every(item => item <= 0);
      group.append(bar(x(index), upper, barWidth, bottom - upper, tone, last));
      base = upper;
    });

    svg.append(group);
    return group;
  }

  let selected: number | null = null;
  const select = (index: number | null) => {
    selected = index;
    highlight(index);
    const column = index === null ? undefined : columns[index];
    tooltip.hidden = !column;

    if (!column || index === null) {
      focused.delete(chart.id);
      return;
    }
    focused.set(chart.id, column.title);
    tooltip.replaceChildren(
      h("div", { class: "chart-tip-title" }, column.title),
      ...series.map((item, position) => tipRow(format(column.values[position] ?? 0), item.label, item.tone)));
    placeBeside(tooltip, center(index), width);
  };

  const indexAt = (event: PointerEvent) => {
    const offset = event.clientX - svg.getBoundingClientRect().left - left;
    return offset < 0 || offset >= plotWidth ? null : Math.floor(offset / slot);
  };
  plot.onpointermove = event => select(indexAt(event));
  plot.onpointerdown = event => select(indexAt(event));
  plot.onpointerleave = () => select(null);
  plot.onblur = () => select(null);
  plot.onkeydown = event => {
    const step = event.key === "ArrowRight" ? 1 : event.key === "ArrowLeft" ? -1 : 0;
    if (step !== 0) {
      event.preventDefault();
      select(Math.min(columns.length - 1, Math.max(0, (selected ?? (step > 0 ? -1 : columns.length)) + step)));
    }
  };

  plot.replaceChildren(svg, tooltip);

  // A atualização periódica redesenha o gráfico; mantém a leitura de quem está com o cursor nele.
  const previous = columns.findIndex(column => column.title === focused.get(chart.id));
  if (previous >= 0) {
    select(previous);
  }
}

/** Uma área por série, a de contexto por baixo, e a guia vertical com os pontos do instante escolhido. */
function drawAreas(
  svg: SVGSVGElement, { id, columns, series }: ColumnChart, x: (index: number) => number, y: (value: number) => number,
): (index: number | null) => void {
  const base = y(0);
  const guide = s("line", { class: "guide", y1: MARGIN.top, y2: base, visibility: "hidden" });
  const dots: SVGCircleElement[] = [];
  svg.append(guide);

  for (const [position, { tone }] of [...series.entries()].reverse()) {
    const points = columns.map((column, index): Point => [x(index), y(column.values[position] ?? 0)]);
    const line = smoothPath(points);
    const first = points[0];
    const last = points[points.length - 1];
    if (!first || !last) {
      continue;
    }
    const fill = `fill-${id}-${position}`;
    svg.append(
      s("linearGradient", { id: fill, class: `fade is-${tone}`, x1: 0, x2: 0, y1: 0, y2: 1 },
        s("stop", { offset: "0" }), s("stop", { offset: "1", "stop-opacity": 0 })),
      s("path", { class: "area", d: `${line} L${last[0]},${base} L${first[0]},${base} Z`, fill: `url(#${fill})` }),
      s("path", { class: `line is-${tone}`, d: line }));
    dots[position] = s("circle", { class: `dot-mark is-${tone}`, r: 4.5, visibility: "hidden" });
  }
  svg.append(...dots.filter(Boolean));

  return index => {
    const visibility = index === null ? "hidden" : "visible";
    guide.setAttribute("visibility", visibility);
    dots.forEach((dot, position) => {
      dot.setAttribute("visibility", visibility);
      if (index !== null) {
        dot.setAttribute("cx", String(x(index)));
        dot.setAttribute("cy", String(y(columns[index]?.values[position] ?? 0)));
      }
    });
    if (index !== null) {
      guide.setAttribute("x1", String(x(index)));
      guide.setAttribute("x2", String(x(index)));
    }
  };
}

type Point = [x: number, y: number];

/** Curva cúbica monótona: suaviza sem passar do valor de nenhum ponto. */
function smoothPath(points: Point[]): string {
  const slopes = points.slice(1).map(([px, py], index) => {
    const [x0, y0] = points[index]!;
    return (py - y0) / (px - x0);
  });
  const tangents = points.map((_, index) => {
    const before = slopes[index - 1] ?? slopes[index] ?? 0;
    const after = slopes[index] ?? before;
    return before * after <= 0 ? 0 : 2 * before * after / (before + after);
  });
  return points.map(([px, py], index) => {
    if (index === 0) {
      return `M${px},${py}`;
    }
    const [x0, y0] = points[index - 1]!;
    const third = (px - x0) / 3;
    return `C${x0 + third},${y0 + tangents[index - 1]! * third} ${px - third},${py - tangents[index]! * third} ${px},${py}`;
  }).join(" ");
}

function tipRow(value: string, label: string, tone?: Series["tone"]): HTMLElement {
  return h("div", { class: "chart-tip-row" }, tone && h("span", { class: `swatch is-${tone}` }), h("strong", {}, value), label);
}

/** Ao lado do ponto, para não cobrir o valor que ela explica. */
function placeBeside(tooltip: HTMLElement, center: number, width: number): void {
  const space = 16;
  const right = center + space + tooltip.offsetWidth <= width;
  tooltip.style.left = `${Math.max(0, right ? center + space : center - space - tooltip.offsetWidth)}px`;
}

function placeTip(tooltip: HTMLElement, center: number, width: number): void {
  const half = tooltip.offsetWidth / 2;
  tooltip.style.left = `${Math.min(Math.max(center, half), Math.max(half, width - half))}px`;
}

function bar(x: number, y: number, width: number, height: number, tone: Series["tone"], rounded: boolean): SVGPathElement {
  const radius = rounded ? Math.min(CORNER, width / 2, height) : 0;
  const d = `M${x},${y + height} V${y + radius} Q${x},${y} ${x + radius},${y} `
    + `H${x + width - radius} Q${x + width},${y} ${x + width},${y + radius} V${y + height} Z`;
  return s("path", { d, class: `bar is-${tone}` });
}

function niceTicks(max: number, whole: boolean): number[] {
  if (max <= 0) {
    return [0, 1];
  }
  const rough = max / 4;
  const magnitude = 10 ** Math.floor(Math.log10(rough));
  const nice = ([1, 2, 5, 10].find(factor => factor * magnitude >= rough) ?? 10) * magnitude;
  const step = whole ? Math.max(1, nice) : nice;
  return Array.from({ length: Math.ceil(max / step - 1e-9) + 1 }, (_, index) => index * step);
}

export interface HeatCell {
  value: number;
  title: string;
  detail: string;
}

/** Mapa de calor: um tom só, do vazio ao destaque. As linhas são os dias; as 24 colunas, as horas. */
export function heatMap(label: string, columns: string[], rows: { label: string; cells: HeatCell[] }[]): HTMLElement {
  const max = Math.max(...rows.flatMap(row => row.cells.map(cell => cell.value)));
  const level = (value: number) => value <= 0 || max <= 0 ? 0 : Math.max(1, Math.ceil(value / max * 4));
  const tooltip = h("div", { class: "chart-tip", hidden: true, role: "status" });
  const grid = h("div", { class: "heat-grid" });
  const cells: { element: HTMLElement; data: HeatCell }[] = [];

  grid.append(h("span", {}), ...columns.map((column, index) =>
    h("span", { class: "heat-hour" }, index % 3 === 0 ? column : "")));

  for (const row of rows) {
    grid.append(h("span", { class: "heat-day" }, row.label));
    for (const data of row.cells) {
      const element = h("i", { class: "ghb-cell", "data-l": level(data.value), "data-cell": cells.length });
      cells.push({ element, data });
      grid.append(element);
    }
  }

  const holder = h("div", {
    class: "ghb heat", tabindex: 0, role: "group", "data-key": `heat-${label}`,
    "aria-label": `${label}. Use as setas para percorrer, ou abra a tabela.`,
  }, h("div", { class: "heat-scroll" }, grid), tooltip);

  let selected: number | null = null;
  const select = (index: number | null) => {
    if (selected !== null) {
      cells[selected]?.element.classList.remove("is-on");
    }
    selected = index;
    const cell = index === null ? undefined : cells[index];
    tooltip.hidden = !cell;
    if (cell) {
      cell.element.classList.add("is-on");
      tooltip.replaceChildren(h("div", { class: "chart-tip-title" }, cell.data.title), h("div", {}, cell.data.detail));
      const box = holder.getBoundingClientRect();
      const target = cell.element.getBoundingClientRect();
      tooltip.style.top = `${target.top - box.top - tooltip.offsetHeight - 6}px`;
      placeTip(tooltip, target.left - box.left + target.width / 2, box.width);
    }
  };
  const follow = (event: PointerEvent) => {
    const index = event.target instanceof HTMLElement ? event.target.dataset["cell"] : undefined;
    select(index === undefined ? null : Number(index));
  };

  holder.addEventListener("pointermove", follow);
  holder.addEventListener("pointerdown", follow);
  holder.addEventListener("pointerleave", () => select(null));
  holder.addEventListener("blur", () => select(null));
  holder.addEventListener("keydown", event => {
    const steps: Record<string, number> = { ArrowRight: 1, ArrowLeft: -1, ArrowDown: columns.length, ArrowUp: -columns.length };
    const step = steps[event.key];
    if (step !== undefined) {
      event.preventDefault();
      const next = selected === null ? 0 : selected + step;
      if (next >= 0 && next < cells.length) {
        select(next);
      }
    }
  });

  return h("div", {}, holder,
    h("div", { class: "heat-scale ghb", "aria-hidden": "true" }, "menos",
      ...[0, 1, 2, 3, 4].map(step => h("i", { class: "ghb-cell", "data-l": step })), "mais"));
}

/** Tendência em miniatura, sem eixo: o valor exato está ao lado. */
export function sparkline(values: number[], width = 96, height = 24): Child {
  if (values.length < 2) {
    return "–";
  }
  const max = Math.max(1, ...values);
  const line = smoothPath(values.map((value, index): Point =>
    [(index / (values.length - 1)) * width, height - 2 - (value / max) * (height - 4)]));
  return s("svg", { class: "sparkline", viewBox: `0 0 ${width} ${height}`, width, height, "aria-hidden": "true" },
    s("path", { class: "area", d: `${line} L${width},${height} L0,${height} Z` }), s("path", { class: "line", d: line }));
}

const SIGNAL_LEVELS = [-Infinity, -67, -59, -51];

/** Força do sinal em quatro barras. O valor em dBm fica ao lado: a barra só ajuda a comparar. */
export function signal(rssiDbm: number | undefined): HTMLElement {
  const level = rssiDbm === undefined ? 0 : SIGNAL_LEVELS.filter(limit => rssiDbm >= limit).length;
  return h("span", { class: "signal", "data-level": level, "aria-hidden": "true" }, h("i", {}), h("i", {}), h("i", {}), h("i", {}));
}

/** Barra de proporção para dentro de uma tabela. */
export function meter(fraction: number): HTMLElement {
  return h("span", { class: "meter", "aria-hidden": "true" }, h("span", { style: `width: ${Math.min(100, Math.max(0, fraction * 100))}%` }));
}
