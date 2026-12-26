import { confirmDialog, toast, type Params } from "../../sinapse/sinapse.js";
import { api, ApiError } from "../api.js";
import { badge, button, empty, h, icon, loading, mount, pageHead, panel, run, table, type Child } from "../dom.js";
import { check, field, numberInput, options, textInput } from "../fields.js";
import { count, dateTime, percent, plural, scheme, schemeNames } from "../format.js";
import { LIVE_INTERVAL, type Live } from "../screen.js";
import type { IgnoreRule, RuleAction, RuleInput, RuleMatch, RulePreview, RuleView } from "../types.js";

const PREVIEW_DELAY = 400;

/** EPC que veio da ficha de uma tag, para a próxima regra nova. */
let suggestedEpc = "";

export function startRule(epc: string): void {
  suggestedEpc = epc;
  location.hash = "#/filtro/nova";
}

export function rulesScreen(view: HTMLElement): Live {
  const notice = h("div", {});
  const list = h("div", {}, loading());
  // Sem regras, o convite da lista vazia já é o botão.
  const create = h("div", { hidden: true }, h("a", { class: "btn btn-primary", href: "#/filtro/nova" }, "Nova regra"));

  view.append(h("div", { class: "page" },
    pageHead("Filtro de ignore", "Regras avaliadas a cada leitura, antes de qualquer evento. Uma regra que permite sempre vence uma que ignora.", create),
    notice, list));

  let allowList: boolean | undefined;
  const refresh = async () => {
    allowList ??= (await api.settings()).filter.defaultAction === "ignore";
    const rules = await api.rules();
    create.hidden = rules.length === 0;

    mount(notice, allowList, () => [allowList && h("div", { class: "callout" },
      h("b", {}, "Modo lista de permissão. "), "Toda tag é ignorada, menos as que uma regra permite. ",
      h("a", { href: "#/configuracoes/geral" }, "Mudar isso"))]);

    mount(list, rules, () => rules.length === 0
      ? [empty("filter", "Nenhuma regra ainda", "Crie uma para descartar tags que não interessam, como crachás e etiquetas do próprio local.",
          h("a", { class: "btn", href: "#/filtro/nova" }, "Criar a primeira regra"))]
      : [table([
          { label: "Regra" }, { label: "Condições" }, { label: "Efeito" },
          { label: "Leituras pegas", numeric: true }, { label: "Última vez" }, { label: "Ações", hidden: true },
        ], rules.map(rule => row(rule, refresh)), "Regras do filtro")]);
  };
  return { every: LIVE_INTERVAL, refresh };
}

function effect(rule: IgnoreRule): HTMLElement {
  if (!rule.enabled) {
    return badge("idle", "Desligada");
  }
  if (rule.mode === "monitor") {
    return badge("warn", "Só monitora");
  }
  return rule.action === "allow" ? badge("ok", "Permite") : badge("accent", "Ignora");
}

function row({ rule, hits }: RuleView, refresh: () => Promise<void>): HTMLTableRowElement {
  const toggle = () => void run(async () => {
    await api.updateRule(rule.id, { ...rule, enabled: !rule.enabled });
    toast(rule.enabled ? `“${rule.name}” foi desligada.` : `“${rule.name}” está valendo.`, { type: "ok" });
    await refresh();
  });

  return h("tr", {},
    h("td", {}, h("a", { href: `#/filtro/${rule.id}` }, rule.name),
      rule.origin.startsWith("insight:") && h("div", { class: "small muted" }, "Sugerida por um insight")),
    h("td", {}, describe(rule.match), rule.expiresAt && h("div", { class: "small muted" }, `Até ${dateTime(rule.expiresAt)}`)),
    h("td", { class: "nowrap" }, effect(rule)),
    h("td", { class: "num" }, count(hits.reads)),
    h("td", { class: "nowrap" }, hits.lastHitAt ? dateTime(hits.lastHitAt) : "–"),
    h("td", { class: "nowrap row-actions" },
      button(rule.enabled ? "Desligar" : "Ligar", toggle, { class: "btn btn-ghost btn-sm", "data-key": `toggle-${rule.id}` }),
      button("Apagar", () => void run(async () => {
        if (await remove(rule)) {
          await refresh();
        }
      }), { class: "btn btn-ghost btn-danger btn-sm", "data-key": `delete-${rule.id}` })));
}

/** As leituras que passarem enquanto a regra não existe viram evento, então pergunta antes. */
async function remove(rule: IgnoreRule): Promise<boolean> {
  const confirmed = await confirmDialog("As tags que ela ignora voltam a gerar eventos. As leituras já descartadas continuam descartadas.",
    { title: `Apagar a regra “${rule.name}”?`, okLabel: "Apagar", danger: true });
  if (confirmed) {
    await api.deleteRule(rule.id);
    toast("Regra apagada.", { type: "ok" });
  }
  return confirmed;
}

function describe(match: RuleMatch): string {
  const parts = [
    match.epcs && (match.epcs.length === 1 ? `EPC ${match.epcs[0]}` : `${match.epcs.length} EPCs específicos`),
    match.epcPrefix && `EPC começa com ${match.epcPrefix}`,
    match.epcRegex && `EPC casa com /${match.epcRegex}/`,
    match.tidPrefix && `TID começa com ${match.tidPrefix}`,
    match.companyPrefixes && `empresa GS1 ${match.companyPrefixes.join(" ou ")}`,
    match.schemes && match.schemes.map(scheme).join(" ou "),
    match.readerIds && `leitor ${match.readerIds.join(" ou ")}`,
    match.antennas && `antena ${match.antennas.join(" ou ")}`,
    match.rssiBelowDbm !== undefined && `sinal abaixo de ${match.rssiBelowDbm} dBm`,
  ];
  return parts.filter(Boolean).join(" e ");
}

/** O formulário guarda listas como texto, do jeito que a pessoa digita. */
interface Draft {
  name: string;
  action: RuleAction;
  mode: RuleInput["mode"];
  epcs: string;
  epcPrefix: string;
  epcRegex: string;
  tidPrefix: string;
  companyPrefixes: string;
  antennas: string;
  schemes: Set<string>;
  readerIds: Set<string>;
  rssiBelowDbm?: number;
  expiresAt: string;
}

function toDraft(rule: IgnoreRule | null): Draft {
  const match = rule?.match ?? {};
  return {
    name: rule?.name ?? "",
    action: rule?.action ?? "ignore",
    mode: rule?.mode ?? "enforce",
    epcs: match.epcs?.join("\n") ?? "",
    epcPrefix: match.epcPrefix ?? "",
    epcRegex: match.epcRegex ?? "",
    tidPrefix: match.tidPrefix ?? "",
    companyPrefixes: match.companyPrefixes?.join(", ") ?? "",
    antennas: match.antennas?.join(", ") ?? "",
    schemes: new Set(match.schemes),
    readerIds: new Set(match.readerIds),
    rssiBelowDbm: match.rssiBelowDbm,
    expiresAt: rule?.expiresAt ? toLocalInput(rule.expiresAt) : "",
  };
}

function toInput(draft: Draft, rule: IgnoreRule | null): RuleInput {
  const text = (value: string) => value.trim() || undefined;
  const list = (value: string) => {
    const items = value.split(/[\n,;]+/).map(item => item.trim()).filter(Boolean);
    return items.length > 0 ? items : undefined;
  };
  const set = (value: Set<string>) => value.size > 0 ? [...value] : undefined;

  return {
    name: draft.name.trim(),
    action: draft.action,
    mode: draft.mode,
    enabled: rule?.enabled ?? true,
    note: rule?.note,
    expiresAt: draft.expiresAt ? new Date(draft.expiresAt).toISOString() : undefined,
    match: {
      epcs: list(draft.epcs),
      epcPrefix: text(draft.epcPrefix),
      epcRegex: text(draft.epcRegex),
      tidPrefix: text(draft.tidPrefix),
      companyPrefixes: list(draft.companyPrefixes),
      schemes: set(draft.schemes),
      readerIds: set(draft.readerIds),
      antennas: list(draft.antennas)?.map(Number),
      rssiBelowDbm: draft.rssiBelowDbm,
    },
  };
}

/** Criar (#/filtro/nova) ou editar (#/filtro/<id>) uma regra. */
export function ruleScreen(view: HTMLElement, params: Params): null {
  const id = params["id"] === "nova" ? null : params["id"];
  const page = h("div", { class: "page page-narrow" }, loading());
  view.append(page);

  void run(async () => {
    const [rules, overview] = await Promise.all([id ? api.rules() : [], api.overview()]);
    const rule = rules.find(item => item.rule.id === id)?.rule ?? null;

    if (id && !rule) {
      page.replaceChildren(empty("filter", "Esta regra não existe mais", "Ela pode ter sido apagada em outra janela.",
        h("a", { class: "btn", href: "#/filtro" }, "Ver as regras")));
      return;
    }
    page.replaceChildren(...ruleForm(rule, overview.readers.map(reader => reader.id)));
  });
  return null;
}

function ruleForm(rule: IgnoreRule | null, readers: string[]): HTMLElement[] {
  const draft = toDraft(rule);
  if (!rule && suggestedEpc) {
    draft.epcs = suggestedEpc;
    draft.name = `Tag ${suggestedEpc.slice(-8)}`;
    suggestedEpc = "";
  }
  const preview = h("div", { class: "callout callout-info", role: "status" });
  const problem = h("div", { class: "callout callout-danger", role: "alert", hidden: true });
  let timer = 0;
  let request = 0;

  const updatePreview = async () => {
    const current = ++request;
    const input = toInput(draft, rule);
    const content = await describePreview(input);
    if (current === request) {
      preview.replaceChildren(...content);
    }
  };
  const changed = () => {
    window.clearTimeout(timer);
    timer = window.setTimeout(() => void updatePreview(), PREVIEW_DELAY);
  };
  const bind = <K extends keyof Draft>(key: K) => (value: Draft[K]) => {
    draft[key] = value;
    changed();
  };
  const toggle = (set: Set<string>, value: string) => (checked: boolean) => {
    checked ? set.add(value) : set.delete(value);
    changed();
  };

  const save = async () => {
    try {
      const input = toInput(draft, rule);
      await (rule ? api.updateRule(rule.id, input) : api.createRule(input));
    } catch (error) {
      if (!(error instanceof ApiError) || error.status !== 400) {
        throw error;
      }
      problem.textContent = error.message;
      problem.hidden = false;
      problem.scrollIntoView({ block: "nearest" });
      return;
    }
    toast("Regra salva. Ela já está valendo.", { type: "ok" });
    location.hash = "#/filtro";
  };

  const advanced = Boolean(draft.epcRegex || draft.tidPrefix || draft.antennas || draft.schemes.size || draft.readerIds.size || draft.expiresAt);
  const epcs = h("textarea", { rows: 3, class: "mono", spellcheck: "false", oninput: () => bind("epcs")(epcs.value) });
  epcs.value = draft.epcs;

  const name = textInput(draft.name, bind("name"), { maxlength: 120, placeholder: "Ex.: Crachás da portaria" });
  const form = h("form", { novalidate: true, onsubmit: (event: Event) => { event.preventDefault(); void run(save); } },
    panel("O que ela faz", null, [],
      field({ label: "Nome" }, name),
      options<RuleAction>("Efeito", draft.action, [
        { value: "ignore", label: "Ignorar a tag", hint: "As leituras dela não viram evento nem contam presença." },
        { value: "allow", label: "Permitir sempre", hint: "Exceção: vence qualquer regra que ignore a mesma tag." },
      ], bind("action")),
      options<RuleInput["mode"]>("Modo", draft.mode, [
        { value: "enforce", label: "Valendo", hint: "Age em cada leitura a partir de agora." },
        { value: "monitor", label: "Só monitorar", hint: "Conta o que pegaria, sem descartar nada." },
      ], bind("mode"))),
    panel("Quando a tag combinar com tudo isto", "Preencha pelo menos uma condição.", [],
      h("div", { class: "field-grid" },
        field({ label: "EPC começa com" }, textInput(draft.epcPrefix, bind("epcPrefix"), { class: "mono", placeholder: "E28011" })),
        field({ label: "Prefixo de empresa GS1" }, textInput(draft.companyPrefixes, bind("companyPrefixes"), { inputmode: "numeric", placeholder: "7891234, 4012345" })),
        field({ label: "Sinal abaixo de" }, numberInput(draft.rssiBelowDbm, bind("rssiBelowDbm"), "dBm", { min: -100, max: 0, placeholder: "-70" }))),
      field({ label: "EPCs específicos, um por linha" }, epcs),
      h("details", { class: "more", open: advanced },
        h("summary", {}, "Mais condições"),
        h("div", { class: "field-grid" },
          field({ label: "Antenas" }, textInput(draft.antennas, bind("antennas"), { inputmode: "numeric", placeholder: "1, 2" })),
          field({ label: "TID começa com" }, textInput(draft.tidPrefix, bind("tidPrefix"), { class: "mono" })),
          field({ label: "EPC casa com a expressão regular" }, textInput(draft.epcRegex, bind("epcRegex"), { class: "mono", placeholder: "^3035.*00$" })),
          field({ label: "Vale até" }, textInput(draft.expiresAt, bind("expiresAt"), { type: "datetime-local" }))),
        readers.length > 0 && checks("Leitor", readers.map(reader =>
          check(reader, draft.readerIds.has(reader), toggle(draft.readerIds, reader)))),
        checks("Tipo de código", Object.keys(schemeNames).map(value =>
          check(scheme(value), draft.schemes.has(value), toggle(draft.schemes, value)))))),
    preview, problem,
    h("div", { class: "form-actions" },
      h("button", { type: "submit", class: "btn btn-primary" }, "Salvar regra"),
      h("a", { class: "btn btn-ghost", href: "#/filtro" }, "Cancelar"),
      h("span", { class: "spacer" }),
      rule && button("Apagar regra", () => void run(async () => {
        if (await remove(rule)) {
          location.hash = "#/filtro";
        }
      }), { class: "btn btn-danger" })));

  void updatePreview();
  window.setTimeout(() => name.focus());
  return [
    h("a", { class: "back-link", href: "#/filtro" }, spanIcon(), "Filtro de ignore"),
    pageHead(rule ? "Editar regra" : "Nova regra", rule ? rule.name : "Veja embaixo o que ela pegaria antes de salvar."),
    form,
  ];
}

function spanIcon(): HTMLElement {
  return h("span", { class: "nav-icon" }, icon("back"));
}

function checks(label: string, items: Child[]): HTMLElement {
  return h("fieldset", { class: "checks" }, h("legend", {}, label), ...items);
}

async function describePreview(input: RuleInput): Promise<(Node | string)[]> {
  if (Object.values(input.match).every(value => value === undefined)) {
    return ["Preencha uma condição para ver o que a regra pegaria."];
  }

  let preview: RulePreview;
  try {
    preview = await api.previewRule(input);
  } catch (error) {
    return [error instanceof Error ? error.message : String(error)];
  }

  if (preview.readsAnalyzed === 0) {
    return ["Ainda não há leituras para simular."];
  }

  const share = percent(preview.readsMatched / preview.readsAnalyzed);
  const verb = input.action === "allow" ? "permitiria" : "ignoraria";
  const present = preview.presentTagsAffected > 0
    ? ` ${plural(preview.presentTagsAffected, "delas está presente", "delas estão presentes")} agora.` : "";

  return [
    h("b", {}, `Nas leituras recentes, ${verb} ${count(preview.tagsMatched)} de ${plural(preview.tagsAnalyzed, "tag", "tags")}`),
    `, ou ${share} das leituras.${present}`,
    ...(preview.warning ? [h("p", { class: "note-warn" }, preview.warning)] : []),
    ...(preview.sampleEpcs.length > 0 ? [h("p", { class: "mono small" }, preview.sampleEpcs.slice(0, 3).join("  "))] : []),
  ];
}

function toLocalInput(iso: string): string {
  const date = new Date(iso);
  return new Date(date.getTime() - date.getTimezoneOffset() * 60_000).toISOString().slice(0, 16);
}
