import { api } from "../api.js";
import { button, byId, emptyState, h, mount, run, table, toast } from "../dom.js";
import { ago, count, decibels, duration, hour, percent, plural } from "../format.js";
import { icon, type Tone } from "../icons.js";
import type { Analytics, AntennaHealth, Insight, Overview, ReaderStatus } from "../types.js";
import { renderTraffic, sparkline } from "./traffic-chart.js";

const SEVERITY: Record<Insight["finding"]["severity"], { tone: Tone; label: string }> = {
  critical: { tone: "critical", label: "Crítico" },
  warning: { tone: "warning", label: "Atenção" },
  info: { tone: "info", label: "Sugestão" },
};

const CLOSED: Record<string, string> = { applied: "Regra aplicada", dismissed: "Silenciado", resolved: "Resolvido" };

export function renderOverview(overview: Overview, insights: Insight[], analytics: Analytics, refresh: () => void): void {
  renderKpis(overview);
  renderTraffic(byId("traffic"), overview.traffic);
  renderInsights(insights, overview.now, refresh);
  renderReaders(overview);
  renderActivity(analytics);
}

function renderKpis({ totals, traffic, delivery, now }: Overview): void {
  const complete = traffic.points.slice(0, -1);
  const lastMinute = complete.slice(-Math.max(1, Math.round(60 / traffic.bucketSeconds)));
  const perMinute = lastMinute.reduce((sum, point) => sum + point.total, 0)
    * 60 / (lastMinute.length * traffic.bucketSeconds);
  const ignoredShare = totals.reads === 0 ? 0 : totals.ignoredReads / totals.reads;

  mount(byId("kpis"), [totals, perMinute, delivery], () => [
    tile("Tags presentes", count(totals.presentTags), `${plural(totals.ghostTags, "leitura de relance descartada", "leituras de relance descartadas")}`, "hero"),
    tile("Leituras por minuto", count(perMinute), "Média do último minuto"),
    tile("Ruído eliminado", percent(totals.noiseReduction, 1),
      `${plural(totals.reads, "leitura virou", "leituras viraram")} ${plural(totals.tagEvents, "evento", "eventos")}`),
    tile("Ignoradas pelo filtro", percent(ignoredShare), plural(totals.ignoredReads, "leitura", "leituras")),
    deliveryTile(delivery, now),
  ]);
}

function tile(label: string, value: string, hint: string, modifier = ""): HTMLElement {
  return h("div", { class: `tile ${modifier}` },
    h("span", { class: "tile-label" }, label), h("span", { class: "tile-value" }, value), h("span", { class: "tile-hint" }, hint));
}

function deliveryTile(delivery: Overview["delivery"], now: string): HTMLElement {
  let tone: Tone = "good";
  let label = "Em dia";
  let hint = `${plural(delivery.delivered, "evento entregue", "eventos entregues")}, ${count(delivery.pending)} na fila`;

  if (!delivery.enabled) {
    tone = "idle";
    label = "Desligada";
    hint = "Configure Delivery:Url para enviar";
  } else if (delivery.consecutiveFailures > 0) {
    tone = "critical";
    label = "Falhando";
    hint = `${count(delivery.pending)} na fila. ${delivery.lastError ?? ""}`;
  } else if (delivery.rejected > 0) {
    tone = "warning";
    label = plural(delivery.rejected, "recusado", "recusados");
    hint = "A API externa não aceitou o conteúdo";
  }

  const retry = delivery.rejected > 0 && button("Reenviar recusados", () => void run(async () => {
    const { count: retried } = await api.retryRejected();
    toast(`${plural(retried, "evento voltou", "eventos voltaram")} para a fila.`);
  }), { class: "button quiet", "data-key": "retry" });

  return h("div", { class: "tile", title: delivery.lastSuccessAt ? `Última entrega: ${ago(delivery.lastSuccessAt, now)}` : undefined },
    h("span", { class: "tile-label" }, "Entrega à API externa"),
    h("span", { class: "tile-value status" }, icon(tone), label),
    h("span", { class: "tile-hint" }, hint), retry);
}

function renderInsights(insights: Insight[], now: string, refresh: () => void): void {
  const active = insights.filter(insight => insight.status === "active");
  const closed = insights.filter(insight => insight.status !== "active").slice(0, 5);
  const view = [...active, ...closed].map(({ id, status, finding }) => [id, status, finding]);

  mount(byId("insights"), view, () => [
    h("div", { class: "panel-heading" }, h("div", {},
      h("h2", {}, "Insights"),
      h("p", {}, active.length === 0 ? "Nada pedindo atenção" : plural(active.length, "ativo", "ativos")))),
    active.length === 0 && emptyState("Tudo normal por aqui",
      "A plataforma compara cada antena, tag e zona com o próprio histórico e avisa quando algo foge do padrão."),
    h("ul", { class: "insight-list" }, ...active.map(insight => insightCard(insight, now, refresh))),
    closed.length > 0 && h("details", { class: "closed" },
      h("summary", {}, "Encerrados recentemente"),
      h("ul", {}, ...closed.map(insight => h("li", {}, insight.finding.title, h("span", {}, CLOSED[insight.status]))))),
  ]);
}

function insightCard(insight: Insight, now: string, refresh: () => void): HTMLElement {
  const { finding, id } = insight;
  const severity = SEVERITY[finding.severity];

  const act = (action: () => Promise<unknown>, message: string) => () => void run(async () => {
    await action();
    toast(message);
    refresh();
  });

  return h("li", { class: "insight" },
    h("div", { class: "insight-meta" }, icon(severity.tone), severity.label, h("span", {}, ago(insight.raisedAt, now))),
    h("h3", {}, finding.title),
    h("p", {}, finding.message),
    h("p", { class: "recommendation" }, finding.recommendation),
    h("div", { class: "actions" },
      finding.suggestedRule && button("Aplicar regra sugerida",
        act(() => api.applyInsight(id), "Regra criada. Ela já está valendo."), { class: "button primary", "data-key": `apply-${id}` }),
      button("Silenciar", act(() => api.dismissInsight(id), "Insight silenciado por um tempo."), { class: "button quiet", "data-key": `dismiss-${id}` })));
}

function readerStatus(reader: ReaderStatus): { tone: Tone; label: string } {
  switch (reader.state) {
    case "online": return { tone: "good", label: "Conectado" };
    case "offline": return { tone: "critical", label: "Fora do ar" };
    case "connecting": return { tone: "idle", label: "Conectando" };
  }
}

function renderReaders({ readers, antennas, now }: Overview): void {
  mount(byId("readers"), [readers.map(({ id, state, lastError }) => [id, state, lastError]), antennas, now], () => [
    h("div", { class: "panel-heading" }, h("div", {}, h("h2", {}, "Leitores e antenas"), h("p", {}, "Janela dos últimos 60 intervalos"))),
    readers.length === 0
      ? emptyState("Nenhum leitor configurado", "Adicione um em Platform:Readers no appsettings.json, ou rode o perfil Demo para ver a plataforma sem hardware.")
      : h("div", {}, ...readers.map(reader => readerBlock(reader, antennas.filter(antenna => antenna.readerId === reader.id), now))),
  ]);
}

function readerBlock(reader: ReaderStatus, antennas: AntennaHealth[], now: string): HTMLElement {
  const status = readerStatus(reader);
  const rows = antennas.map(antenna => h("tr", {},
    h("td", {}, `Antena ${antenna.antenna}`),
    h("td", {}, antenna.zone),
    h("td", {}, sparkline(antenna.trend.slice(0, -1))),
    h("td", { class: "numeric" }, count(antenna.reads)),
    h("td", { class: "numeric" }, decibels(antenna.meanRssiDbm)),
    h("td", { class: "numeric" }, antenna.ghostRatio === undefined ? "–" : percent(antenna.ghostRatio)),
    h("td", { class: "numeric" }, percent(antenna.ignoredShare)),
    h("td", {}, ago(antenna.lastReadAt, now))));

  return h("section", { class: "reader" },
    h("h3", {}, reader.id, h("span", { class: "status" }, icon(status.tone), status.label), h("span", { class: "source" }, reader.source)),
    reader.state === "offline" && reader.lastError && h("p", { class: "reader-error" }, reader.lastError),
    rows.length > 0 && table([
      { label: "Antena" }, { label: "Zona" }, { label: "Tendência" }, { label: "Leituras", numeric: true },
      { label: "Sinal médio", numeric: true }, { label: "Fantasmas", numeric: true },
      { label: "Ignoradas", numeric: true }, { label: "Última leitura" },
    ], rows, `Antenas de ${reader.id}`));
}

function renderActivity(analytics: Analytics): void {
  mount(byId("activity"), analytics, () => {
    const peak = analytics.peakHour;
    const zones = analytics.zones.map(zone => h("tr", {},
      h("td", {}, zone.zone),
      h("td", { class: "numeric" }, count(zone.arrivals)),
      h("td", { class: "numeric" }, duration(zone.medianDwellSeconds)),
      h("td", { class: "numeric" }, duration(zone.p90DwellSeconds))));

    return [
      h("div", { class: "panel-heading" }, h("div", {}, h("h2", {}, "Movimento nas últimas 24 horas"),
        h("p", {}, peak
          ? `${plural(analytics.entries, "entrada", "entradas")}. Pico às ${hour(peak.hour)}, com ${count(peak.entries)}.`
          : "Nenhuma entrada ainda"))),
      zones.length > 0 && table([
        { label: "Zona" }, { label: "Chegadas", numeric: true },
        { label: "Permanência típica", numeric: true }, { label: "90% ficam até", numeric: true },
      ], zones, "Atividade por zona"),
      analytics.flows.length > 0 && h("dl", { class: "flows" }, ...analytics.flows.map(flow =>
        h("div", {}, h("dt", {}, flow.flow), h("dd", {}, count(flow.count))))),
    ];
  });
}
