import { columnChart, heatMap, meter, sparkline, type Column } from "../charts.js";
import { badge, empty, h, kpi, pills, replace, type Child } from "../dom.js";
import {
  capitalize, count, day, dateTime, decibels, decimal, duration, fullDay, fullMoment, hour, insightKind, percent, plural, scheme, span, weekdays,
} from "../format.js";
import type { Period, ReportName, Reports, ZoneDwell } from "../report-types.js";
import { sheetPanel, type SheetColumn } from "../sheet.js";
import { severityBadge, severityLabel, statusBadge, statusLabel } from "./insights.js";
import { epcLink } from "./tag-dialog.js";

type Renderer<N extends ReportName> = (report: Reports[N], suffix: string) => Child[];

/** O período anterior só serve de comparação se o histórico guardado o cobre por inteiro. */
function hasPrevious({ from, to, historyStart }: Period): boolean {
  const start = Date.parse(from);
  return historyStart !== undefined && Date.parse(historyStart) <= start - (Date.parse(to) - start);
}

/** Variação sobre o período anterior, sem julgar se subir é bom. */
function change(period: Period, current: number, previous: number): string {
  if (!hasPrevious(period)) {
    return "sem histórico para comparar";
  }
  if (previous === 0) {
    return "nenhuma no período anterior";
  }
  const ratio = current / previous - 1;
  if (Math.abs(ratio) < 0.005) {
    return "igual ao período anterior";
  }
  return `${ratio > 0 ? "↑" : "↓"} ${count(Math.round(Math.abs(ratio) * 100))}% sobre o período anterior`;
}

function ticks({ bucket }: Period): (at: string) => Pick<Column, "tick" | "title"> {
  return bucket === "hour"
    ? at => ({ tick: hour(at), title: `${day(at)}, ${hour(at)}` })
    : at => ({ tick: day(at), title: fullDay(at) });
}

function startColumn<T extends { at: string }>({ bucket }: Period): SheetColumn<T> {
  return { label: bucket === "hour" ? "Hora" : "Dia", nowrap: true, value: row => bucket === "hour" ? fullMoment(row.at) : fullMoment(row.at).slice(0, 10) };
}

const some = <T>(rows: T[], used: (row: T) => boolean): T[] => rows.some(used) ? rows : [];

function movement({ period, totals, previous, points, zones }: Reports["movement"], suffix: string): Child[] {
  const label = ticks(period);
  return [
    h("div", { class: "wk-kpis" },
      kpi("Entradas", count(totals.entries), change(period, totals.entries, previous.entries)),
      kpi("Saídas", count(totals.exits), change(period, totals.exits, previous.exits)),
      kpi("Mudanças de zona", count(totals.moves), change(period, totals.moves, previous.moves)),
      kpi("Tags distintas", count(totals.distinctTags), change(period, totals.distinctTags, previous.distinctTags))),
    sheetPanel({
      name: "movimento", title: "Entradas e saídas", hint: "A distância entre as duas mostra o que ficou no local.",
      rows: some(points, point => point.entries + point.moves + point.exits > 0),
      empty: "Nenhuma tag entrou ou saiu. Tente um período maior.",
      columns: [
        startColumn(period),
        { label: "Entradas", numeric: true, value: row => row.entries },
        { label: "Mudanças de zona", numeric: true, value: row => row.moves },
        { label: "Saídas", numeric: true, value: row => row.exits },
      ],
      chart: () => columnChart({
        id: "movement", label: "Entradas e saídas ao longo do período",
        series: [{ label: "Entradas", tone: "accent" }, { label: "Saídas", tone: "neutral" }],
        columns: points.map(point => ({ ...label(point.at), values: [point.entries, point.exits] })),
      }),
    }, suffix),
    sheetPanel({
      name: "zonas", title: "Por zona", rows: zones, empty: "Nenhuma zona teve movimento.",
      columns: [
        { label: "Zona", value: row => row.zone },
        { label: "Chegadas", numeric: true, value: row => row.arrivals },
        { label: "Saídas", numeric: true, value: row => row.exits },
        { label: "Tags distintas", numeric: true, value: row => row.distinctTags },
      ],
    }, suffix),
  ];
}

type FlowRow = Reports["flows"]["flows"][number];

let selectedFlow = "";

function flows({ period, flows: rows }: Reports["flows"], suffix: string): Child[] {
  if (rows.length === 0) {
    return [empty("forward", "Nenhum fluxo neste período", "Um fluxo dá nome à passagem de uma zona para outra, como da doca interna para a externa.",
      h("a", { class: "btn", href: "#/configuracoes/zonas" }, "Configurar fluxos"))];
  }

  const label = ticks(period);
  return [
    h("div", { class: "wk-kpis" }, ...rows.slice(0, 4).map(flow => kpi(flow.flow, count(flow.total), change(period, flow.total, flow.previous)))),
    chooser("Fluxo", rows, flow => flow.flow, flow => flow.total, () => selectedFlow, value => { selectedFlow = value; }, flow => sheetPanel({
      name: "fluxo", title: `${flow.flow} ao longo do período`, rows: flow.points, empty: "",
      columns: [startColumn(period), { label: "Passagens", numeric: true, value: row => row.count }],
      chart: () => columnChart({
        id: "flow", label: `Passagens de ${flow.flow} ao longo do período`, series: [{ label: "passagens", tone: "accent" }],
        columns: flow.points.map(point => ({ ...label(point.at), values: [point.count] })),
      }),
    }, `${flow.flow}-${suffix}`)),
    sheetPanel({
      name: "fluxos", title: "Comparação entre fluxos", rows, empty: "",
      columns: [
        { label: "Fluxo", value: row => row.flow },
        { label: "Tendência", cell: row => sparkline(row.points.map(point => point.count)) },
        { label: "Passagens", numeric: true, value: row => row.total },
        ...hasPrevious(period) ? [{ label: "Período anterior", numeric: true, value: (row: FlowRow) => row.previous }] : [],
        { label: "Tags distintas", numeric: true, value: row => row.distinctTags },
      ],
    }, suffix),
  ];
}

/** Um gráfico por vez, com pílulas para trocar de zona ou de fluxo. */
function chooser<T>(
  title: string, items: T[], name: (item: T) => string, amount: (item: T) => number,
  selected: () => string, select: (value: string) => void, build: (item: T) => HTMLElement,
): HTMLElement {
  const holder = h("div", {});
  const draw = () => {
    const current = items.find(item => name(item) === selected()) ?? items[0];
    replace(holder, [
      items.length > 1 && current && h("div", { class: "toolbar-row block" }, pills(title,
        items.map(item => ({ value: name(item), label: name(item), count: count(amount(item)) })), name(current), value => {
          select(value);
          draw();
        })),
      current && build(current),
    ]);
  };
  draw();
  return holder;
}

function rangeLabels(bounds: number[]): string[] {
  return [...bounds.map((bound, index) => index === 0 ? `até ${span(bound)}` : `${span(bounds[index - 1] ?? 0)} a ${span(bound)}`),
    `mais de ${span(bounds.at(-1) ?? 0)}`];
}

let dwellZone = "";

function dwell({ bounds, zones, longest }: Reports["dwell"], suffix: string): Child[] {
  const labels = rangeLabels(bounds);
  return [
    zones.length === 0 && empty("clock", "Nenhuma permanência encerrada", "Uma permanência entra na conta quando a tag sai da zona ou muda para outra. Tente um período maior."),
    chooser("Zona", zones, zone => zone.zone, zone => zone.count, () => dwellZone, value => { dwellZone = value; }, zone => histogram(zone, labels, suffix)),
    zones.length > 0 && sheetPanel({
      name: "permanencia", title: "Comparação entre zonas", rows: zones, empty: "",
      columns: [
        { label: "Zona", value: row => row.zone },
        { label: "Permanências", numeric: true, value: row => row.count },
        { label: "Típica (mediana)", unit: "s", numeric: true, value: row => row.medianSeconds, cell: row => duration(row.medianSeconds) },
        { label: "90% ficam até", unit: "s", numeric: true, value: row => row.p90Seconds, cell: row => duration(row.p90Seconds) },
        { label: "Maior", unit: "s", numeric: true, value: row => row.maxSeconds, cell: row => duration(row.maxSeconds) },
      ],
    }, suffix),
    longest.length > 0 && sheetPanel({
      name: "mais-longas", title: "Permanências mais longas", rows: longest, empty: "",
      columns: [
        { label: "EPC", value: row => row.epc, cell: row => epcLink(row.epc) },
        { label: "GTIN", value: row => row.gtin },
        { label: "Zona", nowrap: true, value: row => row.zone },
        { label: "Ficou", unit: "s", numeric: true, value: row => row.seconds, cell: row => duration(row.seconds) },
        { label: "Até", nowrap: true, value: row => fullMoment(row.endedAt) },
      ],
    }, suffix),
  ];
}

function histogram(zone: ZoneDwell, labels: string[], suffix: string): HTMLElement {
  const rows = zone.histogram.map((amount, index) => ({ label: labels[index] ?? "", amount }));
  return sheetPanel({
    name: "faixas", title: `Quanto tempo ficam em ${zone.zone}`, hint: `Mediana de ${duration(zone.medianSeconds)}; 90% saem em até ${duration(zone.p90Seconds)}.`,
    rows, empty: "",
    columns: [
      { label: "Faixa", value: row => row.label },
      { label: "Permanências", numeric: true, value: row => row.amount },
      { label: "Parte do total", unit: "%", numeric: true, value: row => row.amount / zone.count * 100, cell: row => percent(row.amount / zone.count) },
    ],
    chart: () => columnChart({
      id: "dwell", label: `Permanências em ${zone.zone} por faixa de tempo`, series: [{ label: "permanências", tone: "accent" }],
      columns: rows.map(row => ({ tick: row.label, title: row.label, values: [row.amount] })),
    }),
  }, `${zone.zone}-${suffix}`);
}

function products({ totalProducts, products: rows, companies }: Reports["products"], suffix: string): Child[] {
  const present = rows.reduce((sum, row) => sum + row.present, 0);
  const tags = companies.reduce((sum, row) => sum + row.distinctTags, 0);
  return [
    h("div", { class: "wk-kpis" },
      kpi("Produtos diferentes", count(totalProducts), totalProducts > rows.length ? `mostrando os ${count(rows.length)} com mais entradas` : "por GTIN ou tipo de código"),
      kpi("Tags distintas", count(tags), "itens individuais"),
      kpi("Presentes agora", count(present), "dos produtos deste relatório")),
    sheetPanel({
      name: "produtos", title: "Produtos", rows, empty: "Nenhuma tag entrou. Tente um período maior.",
      columns: [
        { label: "Produto", nowrap: true, value: row => row.gtin ? `GTIN ${row.gtin}` : scheme(row.scheme) },
        { label: "Empresa GS1", value: row => row.companyPrefix },
        { label: "Entradas", numeric: true, value: row => row.entries },
        { label: "Tags distintas", numeric: true, value: row => row.distinctTags },
        { label: "Presentes agora", numeric: true, value: row => row.present },
        { label: "Visto por último", nowrap: true, value: row => fullMoment(row.lastSeen) },
      ],
    }, suffix),
    companies.length > 0 && sheetPanel({
      name: "empresas", title: "Empresas", hint: "Pelo prefixo GS1 gravado na tag.", rows: companies, empty: "",
      columns: [
        { label: "Prefixo GS1", value: row => row.companyPrefix ?? "Sem prefixo" },
        { label: "Entradas", numeric: true, value: row => row.entries },
        { label: "Tags distintas", numeric: true, value: row => row.distinctTags },
      ],
    }, suffix),
  ];
}

function peaks({ entries, occurrences, cells }: Reports["peaks"], suffix: string): Child[] {
  const top = cells.reduce((best, cell) => cell.average > best.average ? cell : best, { weekday: 0, hour: 0, entries: 0, average: 0 });
  const hours = Array.from({ length: 24 }, (_, index) => index);
  const byHour = hours.map(value => cells.filter(cell => cell.hour === value).reduce((sum, cell) => sum + cell.entries, 0));
  const busiest = byHour.indexOf(Math.max(...byHour));
  const clock = (value: number) => `${String(value).padStart(2, "0")}h`;
  const find = (weekday: number, value: number) => cells.find(cell => cell.weekday === weekday && cell.hour === value);

  return [
    h("div", { class: "wk-kpis" },
      kpi("Entradas", count(entries), "no período"),
      kpi("Pico da semana", entries > 0 ? `${capitalize(weekdays[top.weekday] ?? "")}, ${clock(top.hour)}` : "–", entries > 0 ? `${decimal(top.average)} entradas em média` : "sem movimento"),
      kpi("Hora mais cheia", entries > 0 ? clock(busiest) : "–", entries > 0 ? `${count(byHour[busiest] ?? 0)} entradas somando os dias` : "sem movimento")),
    sheetPanel({
      name: "horarios", title: "Entradas por dia e hora", hint: "Média por dia da semana dentro do período. Quanto mais forte a cor, mais entradas.",
      rows: cells.filter(cell => cell.entries > 0).toSorted((left, right) => right.average - left.average),
      empty: "Nenhuma tag entrou. Tente um período maior.",
      columns: [
        { label: "Dia", value: row => weekdays[row.weekday] },
        { label: "Hora", value: row => clock(row.hour) },
        { label: "Entradas", numeric: true, value: row => row.entries },
        { label: "Média", numeric: true, value: row => row.average, cell: row => decimal(row.average) },
      ],
      chart: () => heatMap("Entradas por dia da semana e hora", hours.map(clock), weekdays.map((name, weekday) => ({
        label: name,
        cells: hours.map(value => {
          const cell = find(weekday, value);
          return {
            value: cell?.average ?? 0,
            title: `${name}, ${clock(value)} às ${clock((value + 1) % 24)}`,
            detail: occurrences[weekday] === 0 ? "Este dia não está no período"
              : `${plural(cell?.entries ?? 0, "entrada", "entradas")}, ${decimal(cell?.average ?? 0)} em média`,
          };
        }),
      }))),
    }, suffix),
  ];
}

function availability(value: number | undefined): Child {
  if (value === undefined) {
    return "–";
  }
  return h("span", { class: "with-meter" }, meter(value), percent(value, 1));
}

function readers({ readers: rows, outages, antennas }: Reports["readers"], suffix: string): Child[] {
  const known = rows.reduce((sum, row) => sum + row.knownSeconds, 0);
  const down = rows.reduce((sum, row) => sum + row.downSeconds, 0);
  const falls = rows.reduce((sum, row) => sum + row.outages, 0);
  const reads = antennas.reduce((sum, row) => sum + row.reads, 0);

  return [
    h("div", { class: "wk-kpis" },
      kpi("Tempo no ar", known > 0 ? percent(1 - down / known, 1) : "–", known > 0 ? `média de ${plural(rows.length, "leitor", "leitores")}` : "sem registro no período",
        known === 0 ? "" : down === 0 ? "up" : down / known > 0.01 ? "down" : ""),
      kpi("Quedas", count(falls), falls === 0 ? "nenhuma no período" : `${duration(down)} fora do ar ao todo`, falls === 0 ? "" : "down"),
      kpi("Leituras", count(reads), `em ${plural(antennas.length, "antena", "antenas")}`)),
    sheetPanel({
      name: "leitores", title: "Tempo no ar", rows, empty: "Nenhum leitor cadastrado.",
      columns: [
        { label: "Leitor", value: row => row.readerId },
        { label: "No ar", unit: "%", value: row => row.availability === undefined ? undefined : row.availability * 100, cell: row => availability(row.availability) },
        { label: "Quedas", numeric: true, value: row => row.outages },
        { label: "Fora do ar", unit: "s", numeric: true, value: row => row.downSeconds, cell: row => row.downSeconds === 0 ? "–" : duration(row.downSeconds) },
        { label: "Maior queda", unit: "s", numeric: true, value: row => row.longestOutageSeconds, cell: row => row.longestOutageSeconds === 0 ? "–" : duration(row.longestOutageSeconds) },
      ],
    }, suffix),
    sheetPanel({
      name: "antenas", title: "Antenas", hint: "Fantasma é a tag vista de relance, que nunca se confirmou.", rows: antennas,
      empty: "Nenhuma antena leu nada. A contagem por antena começa quando esta versão entra no ar.",
      columns: [
        { label: "Leitor", nowrap: true, value: row => row.readerId },
        { label: "Antena", numeric: true, value: row => row.antenna },
        { label: "Zona", nowrap: true, value: row => row.zone },
        { label: "Tendência", cell: row => sparkline(row.trend) },
        { label: "Leituras", numeric: true, value: row => row.reads },
        { label: "Ignoradas", unit: "%", numeric: true, value: row => row.reads === 0 ? 0 : row.ignored / row.reads * 100, cell: row => percent(row.reads === 0 ? 0 : row.ignored / row.reads) },
        { label: "Fantasmas", unit: "%", numeric: true, value: row => row.sightings === 0 ? undefined : row.ghosts / row.sightings * 100, cell: row => row.sightings === 0 ? "–" : percent(row.ghosts / row.sightings) },
        { label: "Sinal médio", unit: "dBm", numeric: true, value: row => row.meanRssiDbm, cell: row => decibels(row.meanRssiDbm) },
      ],
    }, suffix),
    outages.length > 0 && sheetPanel({
      name: "quedas", title: "Quedas", rows: outages, empty: "",
      columns: [
        { label: "Leitor", nowrap: true, value: row => row.readerId },
        { label: "Caiu", nowrap: true, value: row => fullMoment(row.start) },
        { label: "Voltou", nowrap: true, value: row => row.end && fullMoment(row.end), cell: row => row.end ? fullMoment(row.end) : badge("danger", "Ainda fora") },
        { label: "Duração", unit: "s", numeric: true, value: row => row.seconds, cell: row => duration(row.seconds) },
        { label: "Motivo", value: row => capitalize(row.reason ?? "") },
      ],
    }, suffix),
  ];
}

function filter({ period, reads, ignored, previousIgnoredShare, points, rules }: Reports["filter"], suffix: string): Child[] {
  const label = ticks(period);
  const share = reads === 0 ? 0 : ignored / reads;
  return [
    h("div", { class: "wk-kpis" },
      kpi("Leituras", count(reads), "recebidas dos leitores"),
      kpi("Ignoradas", count(ignored), "descartadas antes de virar evento"),
      kpi("Parte ignorada", percent(share, 1), hasPrevious(period) ? `${percent(previousIgnoredShare, 1)} no período anterior` : "das leituras do período")),
    sheetPanel({
      name: "filtro", title: "Leituras aceitas e ignoradas", rows: some(points, point => point.accepted + point.ignored > 0),
      empty: "Nenhuma leitura registrada. Esta contagem começa quando esta versão entra no ar.",
      columns: [
        startColumn(period),
        { label: "Aceitas", numeric: true, value: row => row.accepted },
        { label: "Ignoradas", numeric: true, value: row => row.ignored },
      ],
      chart: () => columnChart({
        id: "filter", label: "Leituras aceitas e ignoradas ao longo do período", stacked: true,
        series: [{ label: "Aceitas", tone: "accent" }, { label: "Ignoradas pelo filtro", tone: "neutral" }],
        columns: points.map(point => ({ ...label(point.at), values: [point.accepted, point.ignored] })),
      }),
    }, suffix),
    sheetPanel({
      name: "regras", title: "O que cada regra pegou", hint: "Uma leitura conta na regra que decidiu por ela.", rows: rules,
      empty: "Nenhuma regra pegou leituras.",
      columns: [
        { label: "Regra", value: row => row.name ?? "Regra apagada", cell: row => row.name ? h("a", { href: `#/filtro/${row.ruleId}` }, row.name) : h("span", { class: "muted" }, "Regra apagada") },
        { label: "Efeito", value: row => row.action === undefined ? undefined : row.mode === "monitor" ? "Só monitora" : row.action === "allow" ? "Permite" : "Ignora" },
        { label: "Situação", value: row => row.name === undefined ? undefined : row.enabled ? "Ligada" : "Desligada" },
        { label: "Leituras", numeric: true, value: row => row.reads },
      ],
    }, suffix),
  ];
}

function delivery({ period, delivered, requests, failures, rejected, meanDelaySeconds, points }: Reports["delivery"], suffix: string): Child[] {
  const label = ticks(period);
  const used = points.some(point => point.requests > 0);
  if (!used) {
    return [empty("upload", "Nenhuma entrega neste período", "Os números aparecem quando houver uma API externa configurada e eventos para enviar.",
      h("a", { class: "btn", href: "#/configuracoes/entrega" }, "Configurar a entrega"))];
  }
  return [
    h("div", { class: "wk-kpis" },
      kpi("Eventos entregues", count(delivered), `em ${plural(requests - failures, "envio", "envios")}`),
      kpi("Atraso médio", meanDelaySeconds === undefined ? "–" : duration(meanDelaySeconds), "da leitura até a API aceitar"),
      kpi("Tentativas com falha", count(failures), failures === 0 ? "nenhuma" : `de ${plural(requests, "tentativa", "tentativas")}`, failures === 0 ? "up" : "down"),
      kpi("Eventos recusados", count(rejected), rejected === 0 ? "nenhum" : "a API não aceitou o conteúdo", rejected === 0 ? "up" : "down")),
    sheetPanel({
      name: "entrega", title: "Eventos entregues", rows: points, empty: "",
      columns: [
        startColumn(period),
        { label: "Entregues", numeric: true, value: row => row.delivered },
        { label: "Tentativas", numeric: true, value: row => row.requests },
        { label: "Falhas", numeric: true, value: row => row.failures },
        { label: "Recusados", numeric: true, value: row => row.rejected },
        { label: "Atraso médio", unit: "s", numeric: true, value: row => row.meanDelaySeconds, cell: row => duration(row.meanDelaySeconds) },
      ],
      chart: () => columnChart({
        id: "delivered", label: "Eventos entregues ao longo do período", series: [{ label: "eventos", tone: "accent" }],
        columns: points.map(point => ({ ...label(point.at), values: [point.delivered] })),
      }),
    }, suffix),
    sheetPanel({
      name: "atraso", title: "Atraso médio", hint: "Sobe quando a API externa cai ou responde devagar.", rows: points, empty: "",
      columns: [
        startColumn(period),
        { label: "Atraso médio", unit: "s", numeric: true, value: row => row.meanDelaySeconds, cell: row => duration(row.meanDelaySeconds) },
        { label: "Falhas", numeric: true, value: row => row.failures },
      ],
      chart: () => columnChart({
        id: "delay", label: "Atraso médio ao longo do período", series: [{ label: "de atraso médio", tone: "accent" }], whole: false,
        format: value => value > 0 && value < 1 ? `${decimal(value)} s` : duration(value),
        columns: points.map(point => ({ ...label(point.at), values: [point.meanDelaySeconds ?? 0] })),
      }),
    }, suffix),
  ];
}

function insights({ period, total, previousTotal, kinds, points, occurrences }: Reports["insights"], suffix: string): Child[] {
  if (total === 0) {
    return [empty("check", "Nenhuma ocorrência", "A plataforma não viu nada fora do padrão neste período.")];
  }
  const label = ticks(period);
  const critical = kinds.filter(kind => kind.severity === "critical").reduce((sum, kind) => sum + kind.count, 0);
  const common = kinds[0];
  return [
    h("div", { class: "wk-kpis" },
      kpi("Ocorrências", count(total), change(period, total, previousTotal)),
      kpi("Críticas", count(critical), critical === 0 ? "nenhuma" : "pedem ação rápida", critical === 0 ? "up" : "down"),
      common && kpi("Mais comum", insightKind(common.kind), plural(common.count, "vez", "vezes"))),
    sheetPanel({
      name: "ocorrencias-tempo", title: "Quando aconteceram", rows: points, empty: "",
      columns: [startColumn(period), { label: "Ocorrências", numeric: true, value: row => row.count }],
      chart: () => columnChart({
        id: "insights", label: "Ocorrências ao longo do período", series: [{ label: "ocorrências", tone: "accent" }],
        columns: points.map(point => ({ ...label(point.at), values: [point.count] })),
      }),
    }, suffix),
    sheetPanel({
      name: "tipos", title: "Por tipo", rows: kinds, empty: "",
      columns: [
        { label: "Tipo", value: row => insightKind(row.kind) },
        { label: "Gravidade", nowrap: true, value: row => severityLabel(row.severity), cell: row => severityBadge(row.severity) },
        { label: "Vezes", numeric: true, value: row => row.count },
        { label: "Última", nowrap: true, value: row => fullMoment(row.lastAt) },
      ],
    }, suffix),
    sheetPanel({
      name: "ocorrencias", title: "Lista completa", rows: occurrences, empty: "",
      columns: [
        { label: "Quando", nowrap: true, value: row => fullMoment(row.at), cell: row => dateTime(row.at) },
        { label: "O que houve", value: row => row.title, cell: row => h("div", {}, row.title, h("div", { class: "small muted" }, row.message)) },
        { label: "Gravidade", nowrap: true, value: row => severityLabel(row.severity), cell: row => severityBadge(row.severity) },
        { label: "Situação", nowrap: true, value: row => row.status && statusLabel(row.status), cell: row => row.status ? statusBadge(row.status) : "–" },
      ],
    }, suffix),
  ];
}

export const renderers: { [N in ReportName]: Renderer<N> } = {
  movement, flows, dwell, products, peaks, readers, filter, delivery, insights,
};
