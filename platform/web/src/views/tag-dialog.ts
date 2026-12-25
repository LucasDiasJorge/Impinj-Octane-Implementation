import { need, openDialog } from "../../sinapse/sinapse.js";
import { api } from "../api.js";
import { append, empty, h, run, table } from "../dom.js";
import { dateTime, duration, eventType, scheme } from "../format.js";
import type { PlatformEvent, TagDetail, TagIdentity } from "../types.js";

/** EPC que abre a ficha da tag. */
export function epcLink(epc: string): HTMLElement {
  return h("button", { type: "button", class: "epc-link", "data-key": `epc-${epc}`, onclick: () => void run(() => openTag(epc)) }, epc);
}

export function describeItem(identity: TagIdentity): string {
  return identity.gtin ? `GTIN ${identity.gtin}` : identity.sscc ? `SSCC ${identity.sscc}` : scheme(identity.scheme);
}

export function place(event: PlatformEvent): string {
  return event.type === "tag.moved" ? `${event.previousZone} → ${event.zone}` : (event.zone ?? "–");
}

const REASONS: Record<string, string> = {
  ignored: "passou a ser ignorada",
  "reader-removed": "o leitor foi removido",
  reconfigured: "a zona foi renomeada",
};

export function detail(event: PlatformEvent): string {
  const parts = [
    event.flow,
    event.dwellSeconds !== undefined && `ficou ${duration(event.dwellSeconds)}`,
    event.reason && (REASONS[event.reason] ?? (event.type === "reader.offline" && event.reason)),
    event.insight?.message,
  ];
  return parts.filter(Boolean).join(", ") || "–";
}

async function openTag(epc: string): Promise<void> {
  const tag = await api.tag(epc);
  void openDialog({
    title: epc,
    wide: true,
    onOpen: dialog => append(need(".dialog-body", dialog), tagDetail(tag)),
  });
}

function tagDetail({ identity, tid, chip, presence, history }: TagDetail): HTMLElement[] {
  const fields: [string, string | undefined][] = [
    ["Situação", presence ? `Presente em ${presence.zone} desde ${dateTime(presence.enteredAt)}` : "Ausente"],
    ["Saída após", presence && `${duration(presence.timeoutSeconds)} sem leitura (aprendido desta tag)`],
    ["Tipo", scheme(identity.scheme)],
    ["GTIN", identity.gtin],
    ["SSCC", identity.sscc],
    ["Número de série", identity.serial],
    ["Empresa GS1", identity.companyPrefix],
    ["URI", identity.uri],
    ["TID", tid],
    ["Chip", chip],
  ];

  return [
    h("dl", { class: "ws-status" }, ...fields.filter(([, value]) => value).flatMap(([label, value]) =>
      [h("dt", {}, label), h("dd", {}, value)])),
    h("h3", { class: "sub" }, "Histórico"),
    history.length === 0
      ? empty("clock", "Sem eventos", "Esta tag nunca gerou um evento.", null, true)
      : table([{ label: "Quando" }, { label: "Evento" }, { label: "Onde" }, { label: "Detalhe" }], history.map(event => h("tr", {},
          h("td", { class: "nowrap" }, dateTime(event.occurredAt)),
          h("td", { class: "nowrap" }, eventType(event.type)),
          h("td", { class: "nowrap" }, place(event)),
          h("td", {}, detail(event)))), "Histórico da tag"),
  ];
}
