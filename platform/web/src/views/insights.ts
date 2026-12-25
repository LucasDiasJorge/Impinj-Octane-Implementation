import { toast } from "../../sinapse/sinapse.js";
import { api } from "../api.js";
import { badge, button, empty, h, icon, loading, mount, pageHead, pills, run, table, type Icon, type Tone } from "../dom.js";
import { ago, dateTime, insightKind, plural } from "../format.js";
import { LIVE_INTERVAL, type Live } from "../screen.js";
import type { Insight, InsightSeverity, InsightStatus } from "../types.js";

const SEVERITY: Record<InsightSeverity, { tone: Tone; label: string }> = {
  critical: { tone: "danger", label: "Crítico" },
  warning: { tone: "warn", label: "Atenção" },
  info: { tone: "accent", label: "Sugestão" },
};

const STATUS: Record<InsightStatus, { tone: Tone; label: string }> = {
  active: { tone: "warn", label: "Ativo" },
  applied: { tone: "ok", label: "Regra aplicada" },
  dismissed: { tone: "idle", label: "Silenciado" },
  resolved: { tone: "ok", label: "Resolvido" },
};

export function severityLabel(severity: InsightSeverity): string {
  return SEVERITY[severity].label;
}

export function statusLabel(status: InsightStatus): string {
  return STATUS[status].label;
}

export function severityBadge(severity: InsightSeverity): HTMLElement {
  return badge(SEVERITY[severity].tone, SEVERITY[severity].label);
}

const SEVERITY_ICON: Record<InsightSeverity, Icon> = { critical: "alert", warning: "alert", info: "bulb" };

/** A gravidade num bloco com ícone; o nome vai junto para quem não vê a cor. */
export function severityTile(severity: InsightSeverity): HTMLElement {
  return h("span", { class: `tile is-${SEVERITY[severity].tone}`, title: SEVERITY[severity].label },
    icon(SEVERITY_ICON[severity]), h("span", { class: "sr-only" }, SEVERITY[severity].label));
}

export function statusBadge(status: InsightStatus): HTMLElement {
  return badge(STATUS[status].tone, STATUS[status].label);
}

type Tab = "ativos" | "encerrados";

let tab: Tab = "ativos";

export function insightsScreen(view: HTMLElement): Live {
  const filter = h("div", { class: "toolbar" });
  const list = h("div", {}, loading());
  let insights: Insight[] = [];

  view.append(h("div", { class: "page page-narrow" },
    pageHead("Insights", "O que a plataforma percebeu comparando cada antena, tag e zona com o próprio histórico."),
    filter, list));

  const draw = () => {
    const active = insights.filter(insight => insight.status === "active");
    const closed = insights.filter(insight => insight.status !== "active");

    mount(filter, [tab, active.length, closed.length], () => [pills<Tab>("Situação", [
      { value: "ativos", label: "Ativos", count: String(active.length) },
      { value: "encerrados", label: "Encerrados", count: String(closed.length) },
    ], tab, value => {
      tab = value;
      draw();
    })]);

    const shown = tab === "ativos" ? active : closed;
    const now = new Date().toISOString();
    mount(list, [tab, shown.map(({ id, status, finding }) => [id, status, finding])], () => tab === "ativos"
      ? renderActive(shown, now, refresh)
      : renderClosed(shown));
  };

  const refresh = async () => {
    insights = await api.insights();
    draw();
  };
  return { every: LIVE_INTERVAL, refresh };
}

function renderActive(insights: Insight[], now: string, refresh: () => Promise<void>): HTMLElement[] {
  if (insights.length === 0) {
    return [empty("check", "Nada pedindo atenção", "Quando algo fugir do padrão, aparece aqui com o que fazer.",
      h("a", { class: "btn", href: "#/relatorios/ocorrencias" }, "Ver o que já aconteceu"))];
  }
  return insights.map(insight => insightCard(insight, now, refresh));
}

function insightCard({ id, finding, raisedAt }: Insight, now: string, refresh: () => Promise<void>): HTMLElement {
  const act = (action: () => Promise<unknown>, message: string) => () => void run(async () => {
    await action();
    toast(message, { type: "ok" });
    await refresh();
  });

  return h("article", { class: "panel insight" },
    severityTile(finding.severity),
    h("div", { class: "insight-body" },
      h("div", { class: "insight-meta" }, severityBadge(finding.severity), h("span", {}, insightKind(finding.kind)), h("span", {}, ago(raisedAt, now))),
      h("h2", {}, finding.title),
      h("p", {}, finding.message),
      h("p", { class: "advice" }, h("b", {}, "O que fazer: "), finding.recommendation),
      h("div", { class: "row row-wrap" },
        finding.suggestedRule && button("Aplicar regra sugerida",
          act(() => api.applyInsight(id), "Regra criada. Ela já está valendo."), { "data-key": `apply-${id}` }),
        button("Silenciar", act(() => api.dismissInsight(id), "Insight silenciado por um tempo."), {
          class: "btn btn-ghost", "data-key": `dismiss-${id}`, title: "Some da lista e só volta se o problema continuar depois do prazo",
        }))));
}

function renderClosed(insights: Insight[]): HTMLElement[] {
  if (insights.length === 0) {
    return [empty("clock", "Nenhum insight encerrado", "Os que forem resolvidos, silenciados ou aplicados ficam aqui.")];
  }
  return [
    table([{ label: "Insight" }, { label: "Situação" }, { label: "Atualizado" }], insights.map(insight => h("tr", {},
      h("td", {}, insight.finding.title, h("div", { class: "small muted" }, insight.finding.message)),
      h("td", { class: "nowrap" }, statusBadge(insight.status)),
      h("td", { class: "nowrap" }, dateTime(insight.updatedAt)))), "Insights encerrados"),
    h("p", { class: "small muted" }, `${plural(insights.length, "encerrado recente", "encerrados recentes")}. O histórico completo está em `,
      h("a", { href: "#/relatorios/ocorrencias" }, "Relatórios, Ocorrências"), "."),
  ];
}
