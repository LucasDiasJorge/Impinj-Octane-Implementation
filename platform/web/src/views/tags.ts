import { api } from "../api.js";
import { byId, emptyState, h, mount, run, table } from "../dom.js";
import { count, dateTime, decibels, duration, eventNames, eventType, percent, plural, scheme, since } from "../format.js";
import type { PlatformEvent, TagDetail, TagIdentity, TagView } from "../types.js";

const MAX_ROWS = 200;

let lastTags: TagView[] = [];

export function setupTags(): void {
  byId("tag-search").addEventListener("input", () => renderTags(lastTags));
  byId("tag-dialog-close").addEventListener("click", () => byId<HTMLDialogElement>("tag-dialog").close());
}

export function setupEvents(refresh: () => void): void {
  const select = byId<HTMLSelectElement>("event-type");
  select.append(...Object.entries(eventNames).map(([value, label]) => h("option", { value }, label)));
  select.addEventListener("change", refresh);
}

export function selectedEventType(): string {
  return byId<HTMLSelectElement>("event-type").value;
}

export function renderTags(tags: TagView[]): void {
  lastTags = tags;
  const query = byId<HTMLInputElement>("tag-search").value.trim().toUpperCase();
  const compactQuery = query.replaceAll(" ", "");
  const matches = tags.filter(({ presence, identity }) => query === ""
    || presence.epc.includes(compactQuery)
    || presence.zone.toUpperCase().includes(query)
    || (identity.gtin ?? "").includes(compactQuery));
  const visible = matches.slice(0, MAX_ROWS);
  const now = new Date().toISOString();

  byId("tag-count").textContent = matches.length > MAX_ROWS
    ? `Mostrando ${MAX_ROWS} de ${count(matches.length)}`
    : plural(matches.length, "tag", "tags");

  mount(byId("tags"), [visible, query], () => visible.length === 0
    ? [query
        ? emptyState("Nenhuma tag encontrada", "Busque por EPC, GTIN ou zona.")
        : emptyState("Nenhuma tag presente", "As tags aparecem aqui assim que a plataforma confirma a presença delas.")]
    : [table([
        { label: "EPC" }, { label: "Item" }, { label: "Zona" }, { label: "Presente há", numeric: true },
        { label: "Sinal", numeric: true }, { label: "Leituras", numeric: true }, { label: "Confiança", numeric: true },
      ], visible.map(({ presence, identity }) => h("tr", {},
        h("td", {}, epcLink(presence.epc)),
        h("td", {}, item(identity)),
        h("td", {}, presence.zone),
        h("td", { class: "numeric" }, since(presence.enteredAt, now)),
        h("td", { class: "numeric" }, decibels(presence.rssiDbm)),
        h("td", { class: "numeric" }, count(presence.readCount)),
        h("td", { class: "numeric" }, percent(presence.confidence)))), "Tags presentes")]);
}

export function renderEvents(events: PlatformEvent[]): void {
  mount(byId("events"), events.map(event => event.id), () => events.length === 0
    ? [emptyState("Nenhum evento", "Entradas, mudanças de zona e saídas aparecem aqui.")]
    : [table([{ label: "Quando" }, { label: "Evento" }, { label: "O quê" }, { label: "Onde" }, { label: "Detalhe" }],
        events.map(eventRow), "Eventos recentes")]);
}

function eventRow(event: PlatformEvent): HTMLTableRowElement {
  return h("tr", {},
    h("td", { class: "nowrap" }, dateTime(event.occurredAt)),
    h("td", { class: "nowrap" }, eventType(event.type)),
    h("td", {}, event.tag ? epcLink(event.tag.epc) : (event.insight?.title ?? event.readerId ?? "–")),
    h("td", { class: "nowrap" }, place(event)),
    h("td", {}, detail(event)));
}

function place(event: PlatformEvent): string {
  return event.type === "tag.moved" ? `${event.previousZone} → ${event.zone}` : (event.zone ?? "–");
}

function detail(event: PlatformEvent): string {
  const parts = [
    event.flow,
    event.dwellSeconds !== undefined && `ficou ${duration(event.dwellSeconds)}`,
    event.reason === "ignored" && "passou a ser ignorada",
    event.type === "reader.offline" && event.reason,
    event.insight?.message,
  ];
  return parts.filter(Boolean).join(", ") || "–";
}

function item(identity: TagIdentity): string {
  return identity.gtin ? `GTIN ${identity.gtin}` : identity.sscc ? `SSCC ${identity.sscc}` : scheme(identity.scheme);
}

function epcLink(epc: string): HTMLElement {
  return h("button", { type: "button", class: "epc link", "data-key": `epc-${epc}`, onclick: () => void run(() => openTag(epc)) }, epc);
}

async function openTag(epc: string): Promise<void> {
  const detailData = await api.tag(epc);
  byId("tag-dialog-title").textContent = epc;
  byId("tag-dialog-body").replaceChildren(...tagDetail(detailData));
  const dialog = byId<HTMLDialogElement>("tag-dialog");
  if (!dialog.open) {
    dialog.showModal();
  }
}

function tagDetail({ identity, tid, chip, presence, history }: TagDetail): HTMLElement[] {
  const fields: [string, string | undefined][] = [
    ["Tipo", scheme(identity.scheme)],
    ["GTIN", identity.gtin],
    ["SSCC", identity.sscc],
    ["Número de série", identity.serial],
    ["Empresa GS1", identity.companyPrefix],
    ["URI", identity.uri],
    ["TID", tid],
    ["Chip", chip],
    ["Situação", presence ? `Presente em ${presence.zone} desde ${dateTime(presence.enteredAt)}` : "Ausente"],
    ["Saída após", presence && `${duration(presence.timeoutSeconds)} sem leitura (aprendido desta tag)`],
  ];

  return [
    h("dl", { class: "fields" }, ...fields.filter(([, value]) => value).map(([label, value]) =>
      h("div", {}, h("dt", {}, label), h("dd", {}, value)))),
    h("h3", {}, "Histórico"),
    history.length === 0
      ? emptyState("Sem eventos", "Esta tag nunca gerou um evento.")
      : table([{ label: "Quando" }, { label: "Evento" }, { label: "Onde" }, { label: "Detalhe" }], history.map(event => h("tr", {},
          h("td", { class: "nowrap" }, dateTime(event.occurredAt)),
          h("td", { class: "nowrap" }, eventType(event.type)),
          h("td", { class: "nowrap" }, place(event)),
          h("td", {}, detail(event)))), "Histórico da tag"),
  ];
}
