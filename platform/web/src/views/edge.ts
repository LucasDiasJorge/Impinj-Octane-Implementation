import { confirmDialog, need, openDialog, toast } from "../../sinapse/sinapse.js";
import { api } from "../api.js";
import { append, badge, button, h, run, type Child } from "../dom.js";
import { field, textInput } from "../fields.js";
import { ago, bytes, dateTime, duration, plural, since } from "../format.js";
import type { EdgeView, ReaderStatus } from "../types.js";

/** Diferença de relógio que a central nem corrige. */
const SMALL_SKEW_SECONDS = 1;

/** Trocar a configuração derruba a conexão com o leitor por alguns segundos; antes disso, não é erro. */
const RECONNECT_SECONDS = 10;

/** Uma linha sobre o edge, para o painel. */
export function edgeSummary(edge: EdgeView, now: string): string {
  switch (edge.state) {
    case "noKey": return "Remoto, falta gerar a chave";
    case "waiting": return "Remoto, esperando o primeiro contato";
    case "lost": return `Remoto, sem contato ${ago(edge.lastContactAt ?? now, now)}`;
    case "connected": return edge.health?.safeMode ? "Remoto, em modo seguro: não está lendo" : edge.storedSince ? `Remoto, enviando o que guardou desde ${dateTime(edge.storedSince)}` : "Remoto, em contato";
  }
}

/** Situação do edge no cadastro do leitor, com a chave dele. */
export function edgeStatus(edge: EdgeView | undefined, reader: ReaderStatus | undefined, now: string, refresh: () => Promise<void>): Child[] {
  if (!edge) {
    return [h("div", { class: "edge-card" }, h("p", {}, "Salve para gerar a chave que liga o edge a este leitor."))];
  }

  const issue = () => void run(async () => {
    if (await issueKey(edge)) {
      await refresh();
    }
  });
  const known = edge.lastContactAt !== undefined;

  return [h("div", { class: "edge-card" },
    h("div", { class: "row row-wrap" },
      h("div", { class: "grow" }, stateBadge(edge, now)),
      button(edge.state === "noKey" ? "Gerar chave" : "Gerar outra chave", issue, {
        class: edge.state === "noKey" ? "btn btn-sm" : "btn btn-ghost btn-sm", "data-key": `key-${edge.readerId}`,
      })),
    h("p", { class: "small muted" }, explain(edge)),
    known && h("dl", { class: "ws-status" }, ...facts(edge, reader, now, refresh).flatMap(([label, value]) => [h("dt", {}, label), h("dd", {}, value)])))];
}

function stateBadge(edge: EdgeView, now: string): HTMLElement {
  switch (edge.state) {
    case "noKey": return badge("warn", "Falta a chave");
    case "waiting": return badge("idle", "Esperando o primeiro contato");
    case "lost": return badge("danger", `Sem contato ${ago(edge.lastContactAt ?? now, now)}`);
    case "connected": return edge.health?.safeMode ? badge("danger", "Modo seguro") : badge("ok", "Em contato");
  }
}

function explain(edge: EdgeView): string {
  switch (edge.state) {
    case "noKey": return "Gere a chave e ligue o rfid-edge no leitor com ela.";
    case "waiting": return `Ligue o rfid-edge com a chave que termina em ${edge.keyHint}.`;
    case "lost": return "O edge pode estar lendo e guardando. As leituras chegam, com a hora certa, quando a rede voltar.";
    case "connected": return edge.health?.safeMode
      ? "O edge caiu várias vezes seguidas e deixou o leitor de lado, mas continua ouvindo a central. Mude a configuração ou instale outra versão; sem isso, ele tenta de novo a cada 10 minutos."
      : "O que você salva aqui chega ao leitor em poucos segundos. Se ele não voltar a ler, o edge fica com a configuração anterior.";
  }
}

function configuration(edge: EdgeView, reader: ReaderStatus | undefined, now: string, refresh: () => Promise<void>): Child {
  if (edge.configRejected) {
    return h("div", { class: "edge-note" },
      h("span", { class: "field-error" }, `Não serviu, e o leitor segue com a anterior: ${edge.configError ?? "sem motivo informado"}.`),
      button("Tentar de novo", () => void run(async () => {
        await api.retryConfig(edge.readerId);
        toast("O edge vai tentar no próximo contato.", { type: "ok" });
        await refresh();
      }), { class: "btn btn-ghost btn-sm", "data-key": `retry-${edge.readerId}` }));
  }
  if (edge.configError) {
    return h("span", { class: "field-error" }, `O edge segue com a anterior: ${edge.configError}.`);
  }
  if (edge.health?.safeMode) {
    return "Espera o fim do modo seguro";
  }
  if (edge.configTesting) {
    return "Em teste, até o leitor voltar a ler";
  }
  if (!edge.configApplied) {
    return "A caminho";
  }
  if (edge.state !== "connected" || reader?.state !== "offline") {
    return "Em uso no leitor";
  }
  // Uma potência que o leitor não aceita, por exemplo, só aparece quando ele tenta usar.
  return Date.parse(now) - Date.parse(reader.since) < RECONNECT_SECONDS * 1000
    ? "O leitor está reconectando"
    : h("span", { class: "field-error" }, `Chegou, mas o leitor não está lendo: ${reader.lastError ?? "sem motivo informado"}`);
}

function facts(edge: EdgeView, reader: ReaderStatus | undefined, now: string, refresh: () => Promise<void>): [string, Child][] {
  const skew = reader?.clockSkewSeconds;
  const facts: [string, Child][] = [
    ["Configuração", configuration(edge, reader, now, refresh)],
    ["Guardado no edge", edge.storedSince ? `${bytes(edge.storedBytes)}, desde ${dateTime(edge.storedSince)}` : "Nada, tudo já chegou"],
    ["Rede poupada", edge.records === 0 ? "–" : `${plural(edge.rawReads, "leitura coube", "leituras couberam")} em ${plural(edge.records, "registro", "registros")}`],
  ];

  if (edge.health && edge.health.restarts > 0) {
    facts.push(["Religado sozinho", `${plural(edge.health.restarts, "vez", "vezes")}. Na última, ${edge.health.restartReason ?? "sem motivo informado"}`]);
  }
  if (edge.health?.storageError) {
    facts.push(["Disco do aparelho", h("span", { class: "field-error" }, `Não grava: ${edge.health.storageError}. O leitor continua lendo, mas o que estiver só na memória se perde se faltar energia.`)]);
  }
  if (edge.lostReads > 0) {
    facts.push(["Perdidas", `${plural(edge.lostReads, "leitura", "leituras")}, por falta de espaço no edge`]);
  }
  if (skew !== undefined && Math.abs(skew) > SMALL_SKEW_SECONDS) {
    facts.push(["Relógio do leitor", `${duration(Math.abs(skew))} ${skew > 0 ? "atrasado" : "adiantado"}, corrigido aqui`]);
  }
  if (edge.startedAt) {
    facts.push(["Ligado há", since(edge.startedAt, now)]);
  }
  facts.push(["Versão", [edge.version, edge.runtime].filter(Boolean).join(", ") || "–"]);
  return facts;
}

async function issueKey(edge: EdgeView): Promise<boolean> {
  if (edge.state !== "noKey" && !await confirmDialog("A chave em uso deixa de valer na hora. Até receber a nova, o edge continua lendo e guardando.",
    { title: `Gerar outra chave para ${edge.readerId}?`, okLabel: "Gerar outra chave" })) {
    return false;
  }

  const { key } = await api.issueKey(edge.readerId);
  const local = ["localhost", "127.0.0.1", "[::1]"].includes(location.hostname);
  const command = `Edge__CentralUrl=${location.origin} Edge__Key=${key} ./rfid-edge`;

  await openDialog({
    title: `Chave de ${edge.readerId}`,
    wide: true,
    actions: [{ label: "Já guardei a chave", value: null, primary: true }],
    onOpen: dialog => append(need(".dialog-body", dialog), [
      h("p", {}, "Ela só aparece agora. Se perder, gere outra."),
      copyField("Chave", key),
      copyField("Para ligar o edge", command, local
        ? "Troque localhost pelo endereço desta central visto do leitor."
        : location.protocol === "http:" ? "Sem HTTPS, a chave passa aberta pela rede. Use só em rede de confiança." : undefined),
    ]),
  });
  return true;
}

/** Fora de HTTPS o navegador não deixa copiar por botão; o campo se seleciona sozinho. */
function copyField(label: string, value: string, hint?: string): HTMLElement {
  const input = textInput(value, () => { }, { readonly: true, class: "mono", onfocus: () => input.select() });
  const copy = navigator.clipboard !== undefined && button("Copiar", () => void run(async () => {
    await navigator.clipboard.writeText(value);
    toast("Copiado.", { type: "ok" });
  }));
  return field({ label, hint }, h("div", { class: "row" }, input, copy));
}
