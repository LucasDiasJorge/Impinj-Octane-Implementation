import type { Params } from "../../sinapse/sinapse.js";
import { api, type ReportQuery } from "../api.js";
import { append, empty, h, loading, mount, partHead, pills, type Child } from "../dom.js";
import { field, textInput } from "../fields.js";
import { fullMoment } from "../format.js";
import { describe, fileSuffix, loadSelection, presets, resolve, saveSelection, toLocalInput, type Preset } from "../period.js";
import type { Period, ReportName, Reports } from "../report-types.js";
import type { Live } from "../screen.js";
import { renderers } from "./report-bodies.js";

const REFRESH = 60_000;
const DAY = 86_400_000;

export const reportLinks: { path: string; label: string; name: ReportName; lead: string }[] = [
  { path: "movimento", label: "Movimento", name: "movement", lead: "Quantas tags entraram, mudaram de zona e saíram." },
  { path: "fluxos", label: "Fluxos", name: "flows", lead: "Passagens com significado de negócio, como expedição e recebimento." },
  { path: "permanencia", label: "Permanência", name: "dwell", lead: "Quanto tempo as tags ficam em cada zona." },
  { path: "produtos", label: "Produtos", name: "products", lead: "O que passou, por GTIN e por empresa." },
  { path: "horarios", label: "Horários", name: "peaks", lead: "Em que dia e hora o movimento se concentra." },
  { path: "leitores", label: "Leitores", name: "readers", lead: "Tempo no ar, quedas e rendimento de cada antena." },
  { path: "filtro", label: "Filtro", name: "filter", lead: "Quanto o filtro de ignore descartou, e qual regra fez o trabalho." },
  { path: "entrega", label: "Entrega", name: "delivery", lead: "O que chegou à API externa, com que atraso e o que falhou." },
  { path: "ocorrencias", label: "Ocorrências", name: "insights", lead: "Tudo o que a plataforma avisou no período." },
];

export function reportScreen(view: HTMLElement, params: Params): Live {
  const report = reportLinks.find(link => link.path === params["nome"]) ?? reportLinks[0]!;
  const selection = loadSelection();
  const toolbar = h("div", { class: "toolbar" });
  const summary = h("p", { class: "summary" });
  const body = h("div", {}, loading());

  view.append(h("div", { class: "page" },
    partHead("Relatórios", report.label, report.lead),
    h("div", { class: "split" },
      h("nav", { class: "subnav", "aria-label": "Relatórios" }, ...reportLinks.map(link =>
        h("a", {
          href: `#/relatorios/${link.path}`, class: link === report ? "is-on" : undefined,
          "aria-current": link === report ? "page" : undefined,
        }, link.label))),
      h("div", { class: "split-body" }, toolbar, summary, body))));
  view.querySelector(".subnav .is-on")?.scrollIntoView({ block: "nearest", inline: "center" });

  let request = 0;
  const refresh = async () => {
    const query = resolve(selection);
    if (typeof query === "string") {
      // Sem período válido não há relatório: o anterior na tela pareceria ser deste.
      request++;
      summary.textContent = "";
      mount(body, query, () => [empty("clock", "Confira o período", query)]);
      return;
    }
    const current = ++request;
    const data = await api.report(report.name, query);
    if (current === request) {
      summary.textContent = `${describe(query)}, por ${data.period.bucket === "hour" ? "hora" : "dia"}${historyNote(data.period)}`;
      mount(body, data, () => render(report.name, data, query));
    }
  };

  const change = () => {
    saveSelection(selection);
    drawToolbar();
    void refresh().catch(error => append(summary, [error instanceof Error ? ` ${error.message}` : ""]));
  };
  const choose = (preset: Preset) => {
    if (preset === "outro" && !selection.from) {
      const now = new Date();
      selection.from = toLocalInput(new Date(now.getTime() - 7 * 86_400_000));
      selection.to = toLocalInput(now);
    }
    selection.preset = preset;
    change();
  };
  const drawToolbar = () => mount(toolbar, selection.preset, () => [
    h("div", { class: "toolbar-row" }, pills("Período", presets, selection.preset, choose)),
    selection.preset === "outro" && h("div", { class: "toolbar-row period-fields" },
      field({ label: "De" }, textInput(selection.from, value => { selection.from = value; change(); }, { type: "datetime-local" })),
      field({ label: "Até" }, textInput(selection.to, value => { selection.to = value; change(); }, { type: "datetime-local" }))),
  ]);

  drawToolbar();
  return { every: REFRESH, refresh };
}

/** Avisa quando o começo do período está vazio por falta de histórico, e não de movimento. */
function historyNote({ from, historyStart }: Period): string {
  return historyStart && Date.parse(historyStart) > Date.parse(from) + DAY ? `. O histórico guardado começa em ${fullMoment(historyStart)}` : "";
}

function render<N extends ReportName>(name: N, data: Reports[N], query: ReportQuery): Child[] {
  return renderers[name](data, fileSuffix(query));
}
