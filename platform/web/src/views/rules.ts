import { api } from "../api.js";
import { button, byId, emptyState, h, mount, run, table, toast } from "../dom.js";
import { count, dateTime, percent, plural, scheme, schemeNames } from "../format.js";
import type { IgnoreRule, ReaderStatus, RuleInput, RuleMatch, RulePreview, RuleView } from "../types.js";

const PREVIEW_DELAY = 400;

let editing: IgnoreRule | null = null;
let previewTimer = 0;
let previewRequest = 0;
let onChanged: () => void = () => undefined;

export function setupRules(refresh: () => void): void {
  onChanged = refresh;
  const form = byId<HTMLFormElement>("rule-form");

  byId("rule-schemes").append(...Object.keys(schemeNames).map(value =>
    h("label", {}, h("input", { type: "checkbox", name: "schemes", value }), scheme(value))));

  byId("rule-new").addEventListener("click", () => openForm(null));
  byId("rule-cancel").addEventListener("click", closeForm);
  form.addEventListener("input", schedulePreview);
  form.addEventListener("submit", event => {
    event.preventDefault();
    void run(save);
  });
}

export function renderRules(rules: RuleView[], readers: ReaderStatus[]): void {
  const select = byId<HTMLSelectElement>("rule-reader");
  if (select.options.length !== readers.length + 1) {
    select.replaceChildren(h("option", { value: "" }, "Qualquer leitor"), ...readers.map(reader => h("option", { value: reader.id }, reader.id)));
  }

  mount(byId("rules"), rules, () => rules.length === 0
    ? [emptyState("Nenhuma regra ainda", "Crie uma regra para descartar tags que não interessam, ou aceite uma sugestão nos Insights.")]
    : [table([
        { label: "Regra" }, { label: "Condições" }, { label: "Efeito" },
        { label: "Leituras pegas", numeric: true }, { label: "Última vez" }, { label: "" },
      ], rules.map(row), "Regras do filtro")]);
}

function row({ rule, hits }: RuleView): HTMLTableRowElement {
  const effect = !rule.enabled ? "Desligada"
    : rule.mode === "monitor" ? "Só monitora"
      : rule.action === "allow" ? "Permite" : "Ignora";

  return h("tr", { class: rule.enabled ? undefined : "disabled" },
    h("td", {}, h("strong", {}, rule.name),
      rule.origin.startsWith("insight:") && h("span", { class: "tag" }, "Sugerida pela plataforma")),
    h("td", { class: "conditions" }, describe(rule.match), rule.expiresAt && h("div", { class: "hint" }, `Até ${dateTime(rule.expiresAt)}`)),
    h("td", {}, effect),
    h("td", { class: "numeric" }, count(hits.reads)),
    h("td", {}, hits.lastHitAt ? dateTime(hits.lastHitAt) : "–"),
    h("td", { class: "row-actions" },
      button(rule.enabled ? "Desligar" : "Ligar", () => void run(async () => {
        await api.updateRule(rule.id, { ...rule, enabled: !rule.enabled });
        onChanged();
      }), { class: "button quiet", "data-key": `toggle-${rule.id}` }),
      button("Editar", () => openForm(rule), { class: "button quiet", "data-key": `edit-${rule.id}` }),
      button("Apagar", () => void run(() => remove(rule)), { class: "button quiet", "data-key": `delete-${rule.id}` })));
}

async function remove(rule: IgnoreRule): Promise<void> {
  if (window.confirm(`Apagar a regra "${rule.name}"? As tags que ela ignora voltam a gerar eventos.`)) {
    await api.deleteRule(rule.id);
    onChanged();
  }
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

function openForm(rule: IgnoreRule | null): void {
  const form = byId<HTMLFormElement>("rule-form");
  const match = rule?.match ?? {};
  editing = rule;
  form.reset();

  byId("rule-form-title").textContent = rule ? "Editar regra" : "Nova regra";
  setValue(form, "name", rule?.name);
  setValue(form, "action", rule?.action ?? "ignore");
  setValue(form, "mode", rule?.mode ?? "enforce");
  setValue(form, "epcs", match.epcs?.join("\n"));
  setValue(form, "epcPrefix", match.epcPrefix);
  setValue(form, "epcRegex", match.epcRegex);
  setValue(form, "tidPrefix", match.tidPrefix);
  setValue(form, "companyPrefixes", match.companyPrefixes?.join(", "));
  setValue(form, "readerId", match.readerIds?.[0]);
  setValue(form, "antennas", match.antennas?.join(", "));
  setValue(form, "rssiBelowDbm", match.rssiBelowDbm);
  setValue(form, "expiresAt", rule?.expiresAt && toLocalInput(rule.expiresAt));

  for (const box of form.querySelectorAll<HTMLInputElement>("input[name=schemes]")) {
    box.checked = match.schemes?.includes(box.value) ?? false;
  }

  byId<HTMLDetailsElement>("rule-advanced").open =
    Boolean(match.epcRegex || match.tidPrefix || match.schemes || match.readerIds || match.antennas || rule?.expiresAt);
  form.hidden = false;
  form.querySelector<HTMLInputElement>("[name=name]")?.focus();
  void updatePreview();
}

function closeForm(): void {
  editing = null;
  byId("rule-form").hidden = true;
}

async function save(): Promise<void> {
  const input = readForm();
  if (editing) {
    await api.updateRule(editing.id, { ...input, enabled: editing.enabled, note: editing.note });
  } else {
    await api.createRule(input);
  }
  closeForm();
  toast("Regra salva. Ela já está valendo.");
  onChanged();
}

function schedulePreview(): void {
  window.clearTimeout(previewTimer);
  previewTimer = window.setTimeout(() => void updatePreview(), PREVIEW_DELAY);
}

async function updatePreview(): Promise<void> {
  const target = byId("rule-preview");
  const input = readForm();
  const current = ++previewRequest;

  if (Object.values(input.match).every(value => value === undefined)) {
    target.replaceChildren("Preencha uma condição para ver o que a regra pegaria.");
    return;
  }

  try {
    const preview = await api.previewRule(input);
    if (current === previewRequest) {
      target.replaceChildren(...describePreview(preview, input));
    }
  } catch (error) {
    if (current === previewRequest) {
      target.replaceChildren(error instanceof Error ? error.message : String(error));
    }
  }
}

function describePreview(preview: RulePreview, input: RuleInput): (Node | string)[] {
  if (preview.readsAnalyzed === 0) {
    return ["Ainda não há leituras para simular."];
  }

  const share = percent(preview.readsMatched / preview.readsAnalyzed);
  const verb = input.action === "allow" ? "permitiria" : "ignoraria";
  const present = preview.presentTagsAffected > 0
    ? ` ${plural(preview.presentTagsAffected, "delas está presente", "delas estão presentes")} agora.` : "";

  return [
    h("strong", {}, `Nas leituras recentes, ${verb} ${count(preview.tagsMatched)} de ${plural(preview.tagsAnalyzed, "tag", "tags")}`),
    `, ou ${share} das leituras.${present}`,
    ...(preview.warning ? [h("p", { class: "preview-warning" }, preview.warning)] : []),
    ...(preview.sampleEpcs.length > 0 ? [h("p", { class: "epc" }, preview.sampleEpcs.slice(0, 3).join("  "))] : []),
  ];
}

function readForm(): RuleInput {
  const data = new FormData(byId<HTMLFormElement>("rule-form"));
  const text = (name: string) => String(data.get(name) ?? "").trim() || undefined;
  const list = (name: string) => {
    const items = text(name)?.split(/[\n,;]+/).map(item => item.trim()).filter(Boolean);
    return items && items.length > 0 ? items : undefined;
  };
  const schemes = data.getAll("schemes").map(String);
  const reader = text("readerId");
  const rssi = text("rssiBelowDbm");
  const expiresAt = text("expiresAt");

  return {
    name: text("name") ?? "",
    action: text("action") as RuleInput["action"],
    mode: text("mode") as RuleInput["mode"],
    enabled: true,
    expiresAt: expiresAt && new Date(expiresAt).toISOString(),
    match: {
      epcs: list("epcs"),
      epcPrefix: text("epcPrefix"),
      epcRegex: text("epcRegex"),
      tidPrefix: text("tidPrefix"),
      companyPrefixes: list("companyPrefixes"),
      schemes: schemes.length > 0 ? schemes : undefined,
      readerIds: reader ? [reader] : undefined,
      antennas: list("antennas")?.map(Number),
      rssiBelowDbm: rssi === undefined ? undefined : Number(rssi),
    },
  };
}

function setValue(form: HTMLFormElement, name: string, value: string | number | undefined): void {
  const field = form.elements.namedItem(name);
  if (field instanceof HTMLInputElement || field instanceof HTMLSelectElement || field instanceof HTMLTextAreaElement) {
    field.value = value === undefined ? "" : String(value);
  }
}

function toLocalInput(iso: string): string {
  const date = new Date(iso);
  return new Date(date.getTime() - date.getTimezoneOffset() * 60_000).toISOString().slice(0, 16);
}
