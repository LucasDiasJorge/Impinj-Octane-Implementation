import { need, openDialog, toast } from "../../sinapse/sinapse.js";
import { api } from "../api.js";
import { append, badge, empty, h, icon, iconButton, run, type Icon } from "../dom.js";
import { dateTime, decibels, duration, eventType, scheme } from "../format.js";
import type { PlatformEvent, TagDetail, TagIdentity } from "../types.js";
import { startRule } from "./rules.js";

/** O que muda de uma tag para outra é o fim do código: ele fica em destaque e o começo recua. */
const EPC_TAIL = 8;

export function epcText(epc: string): HTMLElement {
  return h("span", { class: "epc" }, epc.length > EPC_TAIL && h("span", { class: "epc-head" }, epc.slice(0, -EPC_TAIL)), epc.slice(-EPC_TAIL));
}

/** EPC que abre a ficha da tag. Curto, mostra só o fim do código. */
export function epcLink(epc: string, short = false): HTMLElement {
  return h("button", {
    type: "button", class: "epc-link", title: short ? epc : undefined, "aria-label": short ? `Tag ${epc}` : undefined,
    "data-key": `epc-${epc}`, onclick: () => showTag(epc),
  }, short && epc.length > EPC_TAIL ? h("span", { class: "epc" }, h("span", { class: "epc-head" }, "…"), epc.slice(-EPC_TAIL)) : epcText(epc));
}

export function showTag(epc: string): void {
  void run(() => openTag(epc));
}

const EVENT_STYLE: Record<string, { icon: Icon; tone: string }> = {
  "tag.entered": { icon: "enter", tone: "accent" },
  "tag.moved": { icon: "move", tone: "accent" },
  "tag.departed": { icon: "exit", tone: "idle" },
  "reader.online": { icon: "waves", tone: "ok" },
  "reader.offline": { icon: "waves", tone: "danger" },
  "insight.raised": { icon: "bulb", tone: "warn" },
};

export function eventIcon(type: string): HTMLElement {
  const { icon: name, tone } = EVENT_STYLE[type] ?? { icon: "info", tone: "idle" };
  return h("span", { class: `tile is-${tone}` }, icon(name));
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
  const choice = await openDialog<"ignore">({
    title: "Tag",
    actions: [{ label: "Criar regra para ela", value: "ignore" }, { label: "Fechar", value: null }],
    onOpen: dialog => {
      dialog.classList.add("is-drawer");
      append(need(".dialog-body", dialog), tagDetail(tag));
    },
  });
  if (choice === "ignore") {
    startRule(epc);
  }
}

/** Fora de HTTPS e de localhost o navegador não deixa copiar: melhor não oferecer. */
function copyButton(text: string): HTMLElement | false {
  return navigator.clipboard !== undefined && iconButton("copy", "Copiar o EPC", () => void run(async () => {
    await navigator.clipboard.writeText(text);
    toast("EPC copiado.", { type: "ok" });
  }));
}

function tagDetail({ identity, tid, chip, presence, history }: TagDetail): HTMLElement[] {
  const fields: [string, string | undefined][] = [
    ["Desde", presence && dateTime(presence.enteredAt)],
    ["Sinal", presence?.rssiDbm === undefined ? undefined : decibels(presence.rssiDbm)],
    ["Sai após", presence && `${duration(presence.timeoutSeconds)} sem leitura (aprendido desta tag)`],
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
    h("div", { class: "tag-head" },
      h("div", { class: "row" }, h("div", { class: "grow tag-code" }, epcText(identity.epc)), copyButton(identity.epc)),
      presence ? badge("ok", `Presente em ${presence.zone}`) : badge("idle", "Ausente")),
    h("dl", { class: "ws-status" }, ...fields.filter(([, value]) => value).flatMap(([label, value]) =>
      [h("dt", {}, label), h("dd", {}, value)])),
    h("h3", { class: "sub" }, "Percurso"),
    history.length === 0
      ? empty("clock", "Sem eventos", "Esta tag nunca gerou um evento.", null, true)
      : h("ol", { class: "timeline" }, ...history.map(event => h("li", {},
          eventIcon(event.type),
          h("div", { class: "grow" },
            h("div", {}, h("b", {}, eventType(event.type)), event.zone && ` ${place(event)}`),
            h("div", { class: "small muted" }, [dateTime(event.occurredAt), detail(event)].filter(text => text !== "–").join(" · ")))))),
  ];
}
