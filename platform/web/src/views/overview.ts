import { toast } from "../../sinapse/sinapse.js";
import { api } from "../api.js";
import { columnChart, sparkline } from "../charts.js";
import { badge, button, empty, h, kpi, loading, mount, pageHead, panel, run, table, type Child, type Tone } from "../dom.js";
import { ago, count, decibels, duration, fullDay, hour, percent, plural, time } from "../format.js";
import { LIVE_INTERVAL, type Live } from "../screen.js";
import type { Analytics, AntennaHealth, Insight, Overview, ReaderState, ReaderStatus } from "../types.js";
import { severityBadge } from "./insights.js";

const MAX_INSIGHTS = 4;

let showTable = false;

export function overviewScreen(view: HTMLElement): Live {
  const lead = h("span", {}, fullDay(new Date().toISOString()));
  const alerts = h("div", { role: "status" });
  const kpis = h("div", { class: "wk-kpis" });
  const traffic = h("div", {}, loading());
  const insights = h("div", {});
  const activity = h("div", {});
  const readers = h("div", {});

  view.append(h("div", { class: "page" },
    pageHead("Painel", lead),
    alerts, kpis, traffic,
    h("div", { class: "wk-cols" }, insights, activity),
    readers));

  let last: Overview | null = null;
  const drawTraffic = () => last && renderTraffic(traffic, last, () => {
    showTable = !showTable;
    drawTraffic();
  });

  const refresh = async () => {
    const [overview, found, analytics] = await Promise.all([api.overview(), api.insights(), api.analytics(24)]);
    last = overview;
    renderAlerts(alerts, overview, refresh);
    renderKpis(kpis, overview);
    drawTraffic();
    renderInsights(insights, found, overview.now);
    renderActivity(activity, analytics);
    renderReaders(readers, overview);
  };
  return { every: LIVE_INTERVAL, refresh };
}

/** Só o que pede ação agora; sem problema, a área some. */
function renderAlerts(container: HTMLElement, { readers, delivery }: Overview, refresh: () => Promise<void>): void {
  const offline = readers.filter(reader => reader.state === "offline");
  const failing = delivery.enabled && delivery.consecutiveFailures > 0;

  const retry = () => void run(async () => {
    const { count: retried } = await api.retryRejected();
    toast(`${plural(retried, "evento voltou", "eventos voltaram")} para a fila.`, { type: "ok" });
    await refresh();
  });

  mount(container, [offline.map(({ id, lastError }) => [id, lastError]), failing && delivery, delivery.rejected], () => [
    ...offline.map(reader => h("div", { class: "callout callout-danger" },
      h("b", {}, `${reader.id} está fora do ar. `), reader.lastError ?? "", " ",
      h("a", { href: "#/configuracoes/leitores" }, "Conferir o leitor"))),
    failing && h("div", { class: "callout callout-danger" },
      h("b", {}, "A API externa não está respondendo. "),
      `${plural(delivery.pending, "evento espera", "eventos esperam")} em disco e saem quando ela voltar. ${delivery.lastError ?? ""} `,
      h("a", { href: "#/configuracoes/entrega" }, "Conferir a entrega")),
    delivery.rejected > 0 && h("div", { class: "callout row row-wrap" },
      h("span", { class: "grow" }, h("b", {}, `${plural(delivery.rejected, "evento recusado", "eventos recusados")}. `),
        "A API externa não aceitou o conteúdo. Depois de corrigir do lado dela, reenvie."),
      button("Reenviar recusados", retry, { class: "btn btn-sm", "data-key": "retry" })),
  ]);
}

function renderKpis(container: HTMLElement, { totals, traffic, delivery }: Overview): void {
  const complete = traffic.points.slice(0, -1);
  const lastMinute = complete.slice(-Math.max(1, Math.round(60 / traffic.bucketSeconds)));
  const perMinute = lastMinute.reduce((sum, point) => sum + point.total, 0)
    * 60 / (lastMinute.length * traffic.bucketSeconds);
  const ignoredShare = totals.reads === 0 ? 0 : totals.ignoredReads / totals.reads;

  mount(container, [totals, perMinute, delivery], () => [
    kpi("Tags presentes", count(totals.presentTags), plural(totals.ghostTags, "relance descartado", "relances descartados")),
    kpi("Leituras por minuto", count(perMinute), "média do último minuto"),
    kpi("Ruído eliminado", percent(totals.noiseReduction, 1),
      `${plural(totals.reads, "leitura virou", "leituras viraram")} ${plural(totals.tagEvents, "evento", "eventos")}`),
    kpi("Ignoradas pelo filtro", percent(ignoredShare), plural(totals.ignoredReads, "leitura", "leituras")),
    deliveryKpi(delivery),
  ]);
}

function deliveryKpi(delivery: Overview["delivery"]): HTMLElement {
  if (!delivery.enabled) {
    return kpi("Entrega à API externa", "Desligada", h("a", { href: "#/configuracoes/entrega" }, "Configurar a entrega"));
  }
  if (delivery.consecutiveFailures > 0) {
    return kpi("Entrega à API externa", "Falhando", `${count(delivery.pending)} na fila`, "down");
  }
  return kpi("Entrega à API externa", "Em dia", `${plural(delivery.delivered, "entregue", "entregues")}, ${count(delivery.pending)} na fila`, "up");
}

function renderTraffic(container: HTMLElement, { traffic }: Overview, toggle: () => void): void {
  const interval = traffic.bucketSeconds === 60 ? "minuto" : `${traffic.bucketSeconds} s`;

  mount(container, [traffic, showTable], () => [
    panel("Leituras recebidas", `Por intervalo de ${interval}`, [
      button(showTable ? "Ver gráfico" : "Ver tabela", toggle, { class: "btn btn-ghost btn-sm", "data-key": "traffic-table" }),
    ], showTable
      ? h("div", { class: "table-limit" }, table(
          [{ label: "Início" }, { label: "Aceitas", numeric: true }, { label: "Ignoradas", numeric: true }],
          traffic.points.toReversed().map(point => h("tr", {},
            h("td", {}, time(point.at)),
            h("td", { class: "num" }, count(point.accepted)),
            h("td", { class: "num" }, count(point.ignored)))),
          "Leituras por intervalo"))
      : columnChart({
          id: "traffic",
          label: "Leituras aceitas e ignoradas ao longo do tempo",
          stacked: true,
          series: [{ label: "Aceitas", tone: "accent" }, { label: "Ignoradas pelo filtro", tone: "neutral" }],
          columns: traffic.points.map(point => ({
            tick: time(point.at), title: time(point.at), values: [point.accepted, point.ignored],
          })),
        })),
  ]);
}

function renderInsights(container: HTMLElement, insights: Insight[], now: string): void {
  const active = insights.filter(insight => insight.status === "active");

  mount(container, active.map(({ id, finding }) => [id, finding.title]), () => [
    panel("Pedindo atenção", null, [active.length > 0 && h("a", { class: "small", href: "#/insights" }, `Ver ${plural(active.length, "insight", "insights")}`)],
      active.length === 0
        ? empty("check", "Tudo normal por aqui", "A plataforma compara cada antena, tag e zona com o próprio histórico e avisa quando algo foge do padrão.", null, true)
        : h("div", { class: "mini-list" }, ...active.slice(0, MAX_INSIGHTS).map(insight => h("div", { class: "mini" },
            h("div", { class: "grow" },
              h("a", { class: "mini-title", href: "#/insights", title: insight.finding.title }, insight.finding.title),
              h("div", { class: "mini-meta" }, ago(insight.raisedAt, now))),
            severityBadge(insight.finding.severity))))),
  ]);
}

function renderActivity(container: HTMLElement, analytics: Analytics): void {
  mount(container, analytics, () => {
    const peak = analytics.peakHour;
    const body: Child = analytics.zones.length === 0
      ? empty("tag", "Nenhuma entrada ainda", "O resumo aparece assim que a primeira tag for confirmada.", null, true)
      : table([
          { label: "Zona" }, { label: "Chegadas", numeric: true },
          { label: "Permanência", numeric: true }, { label: "90% até", numeric: true },
        ], analytics.zones.map(zone => h("tr", {},
          h("td", { class: "nowrap" }, zone.zone),
          h("td", { class: "num" }, count(zone.arrivals)),
          h("td", { class: "num" }, duration(zone.medianDwellSeconds)),
          h("td", { class: "num" }, duration(zone.p90DwellSeconds)))), "Atividade por zona");

    return [panel("Últimas 24 horas",
      peak && `${plural(analytics.entries, "entrada", "entradas")}, com pico às ${hour(peak.hour)}`,
      [h("a", { class: "small", href: "#/relatorios/movimento" }, "Ver relatório")], body)];
  });
}

const READER_STATES: Record<ReaderState, { tone: Tone; label: string }> = {
  online: { tone: "ok", label: "Conectado" },
  offline: { tone: "danger", label: "Fora do ar" },
  connecting: { tone: "idle", label: "Conectando" },
};

export function readerBadge(state: ReaderState): HTMLElement {
  return badge(READER_STATES[state].tone, READER_STATES[state].label);
}

function renderReaders(container: HTMLElement, { readers, antennas, now }: Overview): void {
  mount(container, [readers.map(({ id, state }) => [id, state]), antennas, now], () => readers.length === 0
    ? [panel("Leitores", null, [], empty("settings", "Nenhum leitor ainda", "Cadastre o primeiro para as leituras começarem a chegar.",
        h("a", { class: "btn btn-primary", href: "#/configuracoes/leitores" }, "Cadastrar leitor")))]
    : readers.map(reader => readerPanel(reader, antennas.filter(antenna => antenna.readerId === reader.id), now)));
}

function readerPanel(reader: ReaderStatus, antennas: AntennaHealth[], now: string): HTMLElement {
  const rows = antennas.map(antenna => h("tr", {},
    h("td", { class: "nowrap" }, `Antena ${antenna.antenna}`),
    h("td", {}, antenna.zone),
    h("td", {}, sparkline(antenna.trend.slice(0, -1))),
    h("td", { class: "num" }, count(antenna.reads)),
    h("td", { class: "num" }, decibels(antenna.meanRssiDbm)),
    h("td", { class: "num" }, antenna.ghostRatio === undefined ? "–" : percent(antenna.ghostRatio)),
    h("td", { class: "num" }, percent(antenna.ignoredShare)),
    h("td", {}, ago(antenna.lastReadAt, now))));

  return panel(reader.id, reader.source, [readerBadge(reader.state)],
    rows.length === 0
      ? h("p", { class: "muted small" }, "Nenhuma leitura deste leitor ainda.")
      : table([
          { label: "Antena" }, { label: "Zona" }, { label: "Tendência" }, { label: "Leituras", numeric: true },
          { label: "Sinal médio", numeric: true }, { label: "Fantasmas", numeric: true },
          { label: "Ignoradas", numeric: true }, { label: "Última leitura" },
        ], rows, `Antenas de ${reader.id}`));
}
