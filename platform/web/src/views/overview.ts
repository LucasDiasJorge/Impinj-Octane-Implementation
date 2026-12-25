import { toast } from "../../sinapse/sinapse.js";
import { api } from "../api.js";
import { columnChart, signal, sparkline } from "../charts.js";
import { badge, button, empty, h, kpi, loading, mount, pageHead, panel, run, table, type Tone } from "../dom.js";
import { ago, capitalize, count, decibels, eventType, fullDay, percent, plural, time } from "../format.js";
import { LIVE_INTERVAL, type Live } from "../screen.js";
import type { AntennaHealth, EdgeView, Insight, Overview, PlatformEvent, ReaderState, ReaderStatus } from "../types.js";
import { edgeSummary } from "./edge.js";
import { severityTile } from "./insights.js";
import { epcLink, eventIcon, place } from "./tag-dialog.js";
import { zoneField } from "./zone-field.js";

const MAX_INSIGHTS = 4;
const FEED_SIZE = 12;

let showTable = false;

export function overviewScreen(view: HTMLElement): Live {
  const lead = h("span", {}, fullDay(new Date().toISOString()));
  const alerts = h("div", { role: "status" });
  const kpis = h("div", { class: "wk-kpis" });
  const traffic = h("div", {}, loading());
  const zones = zoneField();
  const insights = h("div", { class: "is-first" });
  const feed = h("div", {});
  const readers = h("div", { class: "stack-panels" });

  view.append(h("div", { class: "page" },
    pageHead("Painel", lead),
    alerts, kpis, zones.element,
    h("div", { class: "bento" },
      h("div", { class: "stack-panels" }, traffic, readers),
      h("div", { class: "stack-panels" }, insights, feed))));

  let last: Overview | null = null;
  const drawTraffic = () => last && renderTraffic(traffic, last, () => {
    showTable = !showTable;
    drawTraffic();
  });

  const refresh = async () => {
    const [overview, found, analytics, tags, events] = await Promise.all([
      api.overview(), api.insights(), api.analytics(24), api.tags(), api.events("", "", FEED_SIZE),
    ]);
    last = overview;
    renderAlerts(alerts, overview, refresh);
    renderKpis(kpis, overview);
    zones.update({ tags, antennas: overview.antennas, analytics, now: overview.now });
    drawTraffic();
    renderInsights(insights, found, overview.now);
    renderFeed(feed, events.events, overview.now);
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
      h("b", {}, `${reader.id} está fora do ar. `), reader.lastError && `${capitalize(reader.lastError.replace(/\.$/, ""))}. `,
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
    kpi("Leituras por minuto", count(perMinute), "média do último minuto", "", sparkline(complete.map(point => point.total), 72, 28)),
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
  // O intervalo em curso ainda está enchendo: desenhado, pareceria uma queda.
  const points = traffic.points.slice(0, -1);

  mount(container, [points, showTable], () => [
    panel("Leituras recebidas", `Por intervalo de ${interval}`, [
      button(showTable ? "Ver gráfico" : "Ver tabela", toggle, { class: "btn btn-ghost btn-sm", "data-key": "traffic-table" }),
    ], showTable
      ? h("div", { class: "table-limit" }, table(
          [{ label: "Início" }, { label: "Aceitas", numeric: true }, { label: "Ignoradas", numeric: true }],
          points.toReversed().map(point => h("tr", {},
            h("td", {}, time(point.at)),
            h("td", { class: "num" }, count(point.accepted)),
            h("td", { class: "num" }, count(point.ignored)))),
          "Leituras por intervalo"))
      : columnChart({
          id: "traffic",
          label: "Leituras aceitas e ignoradas ao longo do tempo",
          area: true,
          series: [{ label: "Aceitas", tone: "accent" }, { label: "Ignoradas pelo filtro", tone: "neutral" }],
          columns: points.map(point => ({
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
            severityTile(insight.finding.severity),
            h("div", { class: "grow" },
              h("a", { class: "mini-title", href: "#/insights", title: insight.finding.title }, insight.finding.title),
              h("div", { class: "mini-meta" }, ago(insight.raisedAt, now))))))),
  ]);
}

/** Os últimos eventos, na frase de quem está olhando. */
function renderFeed(container: HTMLElement, events: PlatformEvent[], now: string): void {
  const known = new Set([...container.querySelectorAll<HTMLElement>("[data-event]")].map(item => item.dataset["event"]));

  mount(container, [events.map(event => event.id), now], () => [
    panel("Acontecendo agora", null, [h("a", { class: "small", href: "#/eventos" }, "Ver eventos")],
      events.length === 0
        ? empty("list", "Nenhum evento ainda", "Entradas, mudanças de zona e saídas aparecem aqui.", null, true)
        : h("ol", { class: "feed" }, ...events.map(event => h("li", {
            "data-event": event.id, class: known.size > 0 && !known.has(event.id) ? "is-new" : undefined,
          }, eventIcon(event.type),
            h("div", { class: "grow" },
              h("div", { class: "feed-title" }, event.tag ? epcLink(event.tag.epc, true) : (event.insight?.title ?? event.readerId ?? "–")),
              h("div", { class: "mini-meta" }, describeEvent(event))),
            h("span", { class: "mini-meta" }, ago(event.occurredAt, now)))))),
  ]);
}

/** Na mudança de zona, as duas zonas já contam a história. */
function describeEvent(event: PlatformEvent): string {
  return event.type === "tag.moved" ? place(event) : [eventType(event.type), event.zone].filter(Boolean).join(" · ");
}

const READER_STATES: Record<ReaderState, { tone: Tone; label: string }> = {
  online: { tone: "ok", label: "Conectado" },
  offline: { tone: "danger", label: "Fora do ar" },
  connecting: { tone: "idle", label: "Conectando" },
};

export function readerBadge(state: ReaderState): HTMLElement {
  return badge(READER_STATES[state].tone, READER_STATES[state].label);
}

function renderReaders(container: HTMLElement, { readers, edges, antennas, now }: Overview): void {
  mount(container, [readers.map(({ id, state }) => [id, state]), edges, antennas, now], () => readers.length === 0
    ? [panel("Leitores", null, [], empty("settings", "Nenhum leitor ainda", "Cadastre o primeiro para as leituras começarem a chegar.",
        h("a", { class: "btn btn-primary", href: "#/configuracoes/leitores" }, "Cadastrar leitor")))]
    : readers.map(reader => readerPanel(reader, edges.find(edge => edge.readerId === reader.id), antennas.filter(antenna => antenna.readerId === reader.id), now)));
}

function readerPanel(reader: ReaderStatus, edge: EdgeView | undefined, antennas: AntennaHealth[], now: string): HTMLElement {
  const rows = antennas.map(antenna => h("tr", {},
    h("td", { class: "nowrap" }, h("b", {}, `Antena ${antenna.antenna}`), h("div", { class: "small muted" }, antenna.zone)),
    h("td", {}, sparkline(antenna.trend.slice(0, -1))),
    h("td", { class: "num" }, count(antenna.reads)),
    h("td", { class: "num" }, h("span", { class: "with-signal" }, signal(antenna.meanRssiDbm), decibels(antenna.meanRssiDbm))),
    h("td", { class: "num" }, antenna.ghostRatio === undefined ? "–" : percent(antenna.ghostRatio)),
    h("td", { class: "num" }, percent(antenna.ignoredShare)),
    h("td", { class: "nowrap" }, ago(antenna.lastReadAt, now))));

  return panel(reader.id, edge ? edgeSummary(edge, now) : reader.source, [readerBadge(reader.state)],
    rows.length === 0
      ? h("p", { class: "muted small" }, "Nenhuma leitura deste leitor ainda.")
      : table([
          { label: "Antena" }, { label: "Tendência" }, { label: "Leituras", numeric: true },
          { label: "Sinal médio", numeric: true }, { label: "Fantasmas", numeric: true },
          { label: "Ignoradas", numeric: true }, { label: "Última leitura" },
        ], rows, `Antenas de ${reader.id}`));
}
